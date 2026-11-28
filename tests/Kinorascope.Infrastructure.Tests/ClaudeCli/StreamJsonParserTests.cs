using Kinorascope.Domain.Usage;
using Kinorascope.Infrastructure.ClaudeCli.Protocol;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.ClaudeCli;

public sealed class StreamJsonParserTests
{
    private static readonly DateTime Now = new(2026, 10, 4, 15, 0, 0, DateTimeKind.Utc);

    internal static StreamJsonTranscript ParseSample(string name, QuotaSnapshotSource source = QuotaSnapshotSource.RateLimitEvent)
    {
        var transcript = new StreamJsonTranscript { SnapshotSource = source };
        foreach (var line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Samples", "cli", name)))
        {
            StreamJsonParser.ParseLine(line, transcript, Now);
        }

        return transcript;
    }

    [Fact]
    public void Image_call_with_schema_yields_init_quota_structured_output_and_accounting()
    {
        var transcript = ParseSample("image-schema-sonnet.stream.jsonl");

        transcript.Init.ShouldNotBeNull();
        transcript.Init.Model.ShouldBe("claude-sonnet-5-5");
        transcript.Init.ApiKeySource.ShouldBe("none");
        transcript.Init.Version.ShouldBe("2.1.289");

        var quota = transcript.Quota.ShouldNotBeNull();
        quota.FiveHour!.Utilization.ShouldBe(0.03);
        quota.SevenDay!.Utilization.ShouldBe(0.36);
        quota.FiveHour.ResetsAtUtc.ShouldBe(DateTimeOffset.FromUnixTimeSeconds(1791137400).UtcDateTime);
        quota.IsLimitReached.ShouldBeFalse();
        quota.Source.ShouldBe(QuotaSnapshotSource.RateLimitEvent);

        var result = transcript.Result.ShouldNotBeNull();
        result.IsError.ShouldBeFalse();
        result.Subtype.ShouldBe("success");
        result.Turns.ShouldBe(2);
        result.TotalCostUsd.ShouldBe(0.012788);
        result.Tokens.CacheWriteTokens.ShouldBe(2418);
        result.Tokens.OutputTokens.ShouldBe(210);
        result.StructuredOutput.ShouldNotBeNull();
        result.StructuredOutput.ShouldContain("\"DVDRIP\"");
        transcript.UnparsedLines.ShouldBe(0);
    }

    [Fact]
    public void Main_model_is_the_one_with_most_output_tokens_not_the_helper_call()
    {
        var result = ParseSample("image-schema-sonnet.stream.jsonl").Result!;

        result.ResolvedModel.ShouldBe("claude-sonnet-5-5");
        result.ContextWindow.ShouldBe(1_000_000);
    }

    [Fact]
    public void Ping_call_reports_quota_with_ping_source()
    {
        var transcript = ParseSample("ping-haiku.stream.jsonl", QuotaSnapshotSource.Ping);

        transcript.Init!.ToolCount.ShouldBe(0);
        transcript.Quota!.Source.ShouldBe(QuotaSnapshotSource.Ping);
        transcript.Quota.FiveHour!.Utilization.ShouldBe(0.23);
        transcript.Result!.ResultText.ShouldBe("OK");
        transcript.Result.Tokens.InputTokens.ShouldBe(427);
        transcript.SeenEventTypes.ShouldContain("rate_limit_event");
    }

    [Fact]
    public void Garbage_and_unknown_events_are_tolerated()
    {
        var transcript = new StreamJsonTranscript();

        StreamJsonParser.ParseLine("{not json", transcript, Now);
        StreamJsonParser.ParseLine("plain text warning", transcript, Now);
        StreamJsonParser.ParseLine("""{"type":"brand_new_event","x":1}""", transcript, Now);
        StreamJsonParser.ParseLine("""{"type":"rate_limit_event","rate_limit_info":{}}""", transcript, Now);

        transcript.UnparsedLines.ShouldBe(1);
        transcript.Quota.ShouldBeNull();
        transcript.SeenEventTypes.ShouldContain("brand_new_event");
    }

    [Fact]
    public void Older_single_window_shape_and_rejected_status_are_understood()
    {
        var transcript = new StreamJsonTranscript();

        StreamJsonParser.ParseLine(
            """{"type":"rate_limit_event","rate_limit_info":{"status":"rejected","rateLimitType":"seven_day","utilization":1.0,"resetsAt":1791309600}}""",
            transcript,
            Now);

        var quota = transcript.Quota.ShouldNotBeNull();
        quota.FiveHour.ShouldBeNull();
        quota.SevenDay!.Utilization.ShouldBe(1.0);
        quota.IsLimitReached.ShouldBeTrue();
        quota.RateLimitType.ShouldBe("seven_day");
    }

    [Fact]
    public void Allowed_warning_is_not_a_reached_limit()
    {
        var transcript = new StreamJsonTranscript();

        StreamJsonParser.ParseLine(
            """{"type":"rate_limit_event","rate_limit_info":{"status":"allowed_warning","unifiedWindows":{"five_hour":{"utilization":0.91,"resetsAt":1791137400}}}}""",
            transcript,
            Now);

        transcript.Quota!.IsLimitReached.ShouldBeFalse();
        transcript.Quota.SevenDay.ShouldBeNull();
    }

    [Fact]
    public void Error_result_is_parsed()
    {
        var transcript = new StreamJsonTranscript();

        StreamJsonParser.ParseLine(
            """{"type":"result","subtype":"error_max_structured_output_retries","is_error":true,"num_turns":5,"duration_ms":9000,"api_error_status":null}""",
            transcript,
            Now);

        transcript.Result!.IsError.ShouldBeTrue();
        transcript.Result.Subtype.ShouldBe("error_max_structured_output_retries");
        transcript.Result.ApiErrorStatus.ShouldBeNull();
        transcript.Result.Tokens.ShouldBe(TokenUsage.None);
    }
}
