using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Usage;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Usage;
using Kinorascope.Infrastructure.AnthropicApi;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.AnthropicApi;

/// <summary>
/// The Anthropic API provider against a stand-in that answers in the API's documented format (no network, no cost): what is sent — the key,
/// the model, the cached rubric, the frames, the text, the schema without numeric bounds, the effort — and how the answer, the tokens, the
/// cost and every failure are read. A real call (paid) is the user's to make.
/// </summary>
public sealed class AnthropicApiTests
{
    private const string Key = "sk-ant-test-0000";
    private const string Verdict = "{\"score\":3.5,\"sourceType\":\"CAM\",\"confidence\":0.8,\"flags\":[\"AudienceSilhouettes\"],\"reason\":\"heads in the frame\"}";

    private static readonly string Frame = Path.Combine(AppContext.BaseDirectory, "Samples", "images", "frame-720x288.jpg");

    private readonly StubSettings _settings = new();
    private readonly CannedHandler _api = new();
    private readonly AnthropicApiClients _clients;

    public AnthropicApiTests()
    {
        _settings.Current.Claude.FramesConsentUtc = new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc);
        _settings.Current.AnthropicApi.KeyProtected = Key;
        _clients = new AnthropicApiClients(_settings, new PlainProtector()) { HttpClientFactory = () => new HttpClient(_api), MaxRetries = 0 };
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sends_the_cached_rubric_the_frames_and_the_schema_and_reads_the_verdict_its_tokens_and_its_cost()
    {
        _api.Answer(HttpStatusCode.OK, Message(Verdict, "end_turn", input: 1500, cacheRead: 700, cacheWrite: 0, output: 250));

        var outcome = await Assessor().AssessAsync(Request("sonnet", images: 2), Ct);

        outcome.IsSuccess.ShouldBeTrue(outcome.ErrorMessage);
        outcome.Verdict!.SourceType.ShouldBe(SourceType.Cam);
        outcome.Verdict.Score.ShouldBe(3.5);
        outcome.Verdict.ModelId.ShouldBe("claude-sonnet-5-5");
        var report = outcome.Report!;
        report.Provider.ShouldBe(ServiceId.AnthropicApi);
        report.Tokens.ShouldBe(new TokenUsage(1500, 700, 0, 250, 0));
        report.ListCostUsd!.Value.ShouldBe(((1500 * 2.00) + (700 * 0.10) + (250 * 10.00)) / 1_000_000, 1e-12);
        report.Trace!.Transport.ShouldBe("AnthropicApi");
        report.Trace.Images.Count.ShouldBe(2);

        var sent = _api.Requests.ShouldHaveSingleItem();
        sent.Method.ShouldBe("POST");
        sent.Path.ShouldBe("/v1/messages");
        sent.Headers["authorization"].ShouldBe("Bearer " + Key, "API version 2026-10-21 sends the key as a bearer; the API takes either header");
        sent.Headers.ShouldNotContainKey("x-api-key");
        sent.Headers.ShouldContainKey("anthropic-version");
        using var body = JsonDocument.Parse(sent.Body);
        var root = body.RootElement;
        root.GetProperty("model").GetString().ShouldBe("claude-sonnet-5-5");
        root.GetProperty("max_tokens").GetInt32().ShouldBe(ApiModels.MaxOutputTokens);
        var system = root.GetProperty("system")[0];
        system.GetProperty("text").GetString()!.ShouldContain("Return ONLY the structured output");
        system.GetProperty("cache_control").GetProperty("type").GetString().ShouldBe("ephemeral");
        var content = root.GetProperty("messages")[0].GetProperty("content");
        content.GetArrayLength().ShouldBe(3);
        content[0].GetProperty("type").GetString().ShouldBe("image");
        content[0].GetProperty("source").GetProperty("type").GetString().ShouldBe("base64");
        content[0].GetProperty("source").GetProperty("media_type").GetString().ShouldBe("image/jpeg");
        Convert.FromBase64String(content[0].GetProperty("source").GetProperty("data").GetString()!).ShouldBe(File.ReadAllBytes(Frame));
        content[2].GetProperty("type").GetString().ShouldBe("text");
        content[2].GetProperty("text").GetString()!.ShouldContain("Rate the quality of this copy");
        var output = root.GetProperty("output_config");
        output.GetProperty("effort").GetString().ShouldBe("low");
        output.GetProperty("format").GetProperty("type").GetString().ShouldBe("json_schema");
        var schema = output.GetProperty("format").GetProperty("schema").GetRawText();
        schema.ShouldContain("\"sourceType\"");
        schema.ShouldNotContain("minimum");
        schema.ShouldNotContain("maximum");
    }

    [Fact]
    public async Task The_families_of_the_settings_become_the_current_models_and_a_full_id_passes()
    {
        ApiModels.Resolve("opus").ShouldBe("claude-opus-5-5");
        ApiModels.Resolve("haiku").ShouldBe("claude-haiku-5-5");
        ApiModels.Resolve("Sonnet").ShouldBe("claude-sonnet-5-5");
        ApiModels.Resolve("claude-opus-5").ShouldBe("claude-opus-5");
        ApiModels.PriceOf("claude-opus-5").ShouldBe(ApiModels.UnknownPrice, "an id the list does not price costs the most");

        _api.Answer(HttpStatusCode.OK, Message(Verdict, "end_turn", 10, 0, 0, 5, model: "claude-opus-5-5"));
        await Assessor().AssessAsync(Request("opus", images: 1), Ct);
        JsonDocument.Parse(_api.Requests.Single().Body).RootElement.GetProperty("model").GetString().ShouldBe("claude-opus-5-5");
    }

    [Fact]
    public async Task Without_a_key_or_the_consent_nothing_is_sent()
    {
        var assessor = Assessor();
        _settings.Current.Claude.FramesConsentUtc = null;
        assessor.IsConfigured.ShouldBeFalse();
        (await assessor.AssessAsync(Request("sonnet", 1), Ct)).Failure.ShouldBe(AiFailureKind.ProviderUnavailable);

        _settings.Current.Claude.FramesConsentUtc = DateTime.UtcNow;
        _settings.Current.AnthropicApi.KeyProtected = null;
        assessor.IsConfigured.ShouldBeFalse();
        (await assessor.AssessAsync(Request("sonnet", 1), Ct)).ErrorMessage.ShouldBe(AnthropicApiVisionAssessor.NoKeyMessage);
        _api.Requests.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "authentication_error", AiFailureKind.ProviderUnavailable)]
    [InlineData(HttpStatusCode.Forbidden, "permission_error", AiFailureKind.ProviderUnavailable)]
    [InlineData((HttpStatusCode)429, "rate_limit_error", AiFailureKind.ProviderError)]
    [InlineData(HttpStatusCode.InternalServerError, "api_error", AiFailureKind.ProviderError)]
    [InlineData((HttpStatusCode)529, "overloaded_error", AiFailureKind.ProviderError)]
    public async Task A_failure_of_the_api_is_told_apart_and_recorded(HttpStatusCode status, string type, AiFailureKind expected)
    {
        _api.Answer(status, $"{{\"type\":\"error\",\"error\":{{\"type\":\"{type}\",\"message\":\"stand-in {type}\"}}}}");

        var outcome = await Assessor().AssessAsync(Request("sonnet", 1), Ct);

        outcome.Failure.ShouldBe(expected);
        outcome.Report!.Provider.ShouldBe(ServiceId.AnthropicApi, "a failed call is recorded too");
        outcome.Report.ListCostUsd.ShouldBe(0);
    }

    [Theory]
    [InlineData("refusal", Verdict)]
    [InlineData("max_tokens", "{\"score\":3")]
    [InlineData("end_turn", "not a verdict")]
    public async Task A_refusal_a_cut_answer_or_no_verdict_is_invalid_output(string stop, string text)
    {
        _api.Answer(HttpStatusCode.OK, Message(text, stop, 100, 0, 0, 20));

        var outcome = await Assessor().AssessAsync(Request("sonnet", 1), Ct);

        outcome.Failure.ShouldBe(AiFailureKind.InvalidOutput);
        outcome.Report!.ListCostUsd!.Value.ShouldBeGreaterThan(0, "the tokens were spent all the same");
    }

    [Fact]
    public async Task The_key_test_lists_the_models_without_a_charge()
    {
        _api.Answer(HttpStatusCode.OK,
            "{\"data\":[{\"type\":\"model\",\"id\":\"claude-sonnet-5-5\",\"display_name\":\"Claude Sonnet 5.5\",\"created_at\":\"2026-10-01T00:00:00Z\"}," +
            "{\"type\":\"model\",\"id\":\"claude-opus-5-5\",\"display_name\":\"Claude Opus 5.5\",\"created_at\":\"2026-10-01T00:00:00Z\"}]," +
            "\"has_more\":false,\"first_id\":\"claude-sonnet-5-5\",\"last_id\":\"claude-opus-5-5\"}");

        var result = await new AnthropicApiKeyTester(_clients, NullLogger<AnthropicApiKeyTester>.Instance).TestAsync("sk-ant-typed", Ct);

        result.IsValid.ShouldBeTrue(result.Message);
        result.Message.ShouldContain("2 models");
        var sent = _api.Requests.ShouldHaveSingleItem();
        sent.Method.ShouldBe("GET");
        sent.Path.ShouldBe("/v1/models");
        sent.Headers["authorization"].ShouldBe("Bearer sk-ant-typed");
    }

    [Fact]
    public async Task A_refused_key_fails_its_test()
    {
        _api.Answer(HttpStatusCode.Unauthorized, "{\"type\":\"error\",\"error\":{\"type\":\"authentication_error\",\"message\":\"invalid x-api-key\"}}");

        var result = await new AnthropicApiKeyTester(_clients, NullLogger<AnthropicApiKeyTester>.Instance).TestAsync(null, Ct);

        result.IsValid.ShouldBeFalse();
        result.Message.ShouldContain("401");
    }

    private static string Message(string text, string stop, long input, long cacheRead, long cacheWrite, long output, string model = "claude-sonnet-5-5") =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["id"] = "msg_standin",
            ["type"] = "message",
            ["role"] = "assistant",
            ["model"] = model,
            ["content"] = new object[] { new Dictionary<string, object> { ["type"] = "text", ["text"] = text } },
            ["stop_reason"] = stop,
            ["stop_sequence"] = null,
            ["usage"] = new Dictionary<string, object>
            {
                ["input_tokens"] = input,
                ["cache_read_input_tokens"] = cacheRead,
                ["cache_creation_input_tokens"] = cacheWrite,
                ["output_tokens"] = output,
            },
        });

    private static VisionAssessmentRequest Request(string model, int images) => new(
        MediaItemId.New(),
        model,
        "low",
        [.. Enumerable.Range(1, images).Select(index => new VisionImage(Frame, FrameKind.Sampled, index, TimeSpan.FromMinutes(10 * index)))],
        new VisionMetadata("Example Film", 2020, LibraryKind.Movies, "avi", "mpeg4", 720, 288, 25, 900, 0.17, 100, HdrFormat.Sdr, false, 1),
        AiCallPurpose.Assessment);

    private AnthropicApiVisionAssessor Assessor() =>
        new(_clients, _settings, new SystemClock(), NullLogger<AnthropicApiVisionAssessor>.Instance);

    private sealed class SystemClock : IClock
    {
        public DateTime UtcNow => DateTime.UtcNow;
    }

    private sealed class StubSettings : ISettingsStore
    {
        public AppSettings Current { get; set; } = new();

        public event EventHandler<AppSettings>? Changed;

        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
        {
            Current = settings;
            Changed?.Invoke(this, settings);
            return Task.CompletedTask;
        }
    }

    private sealed class PlainProtector : ISecretProtector
    {
        public string Protect(string secret) => secret;

        public string? Unprotect(string? protectedValue) => string.IsNullOrWhiteSpace(protectedValue) ? null : protectedValue;
    }

    /// <summary>Answers every request with the next canned answer and records what was sent.</summary>
    private sealed class CannedHandler : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Body)> _answers = new();

        public List<(string Method, string Path, Dictionary<string, string> Headers, string Body)> Requests { get; } = [];

        public void Answer(HttpStatusCode status, string body) => _answers.Enqueue((status, body));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var headers = request.Headers.ToDictionary(header => header.Key.ToLowerInvariant(), header => string.Join(",", header.Value), StringComparer.Ordinal);
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Requests.Add((request.Method.Method, request.RequestUri!.AbsolutePath, headers, body));
            var (status, answer) = _answers.Count > 0 ? _answers.Dequeue() : (HttpStatusCode.InternalServerError, "{}");
            return new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }
}
