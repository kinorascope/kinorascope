using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Domain.Usage;
using Kinorascope.Infrastructure.ClaudeCli.Execution;
using Kinorascope.Infrastructure.ClaudeCli.Protocol;
using Kinorascope.Infrastructure.Processes;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.ClaudeCli;

public sealed class ClaudeCliRunnerTests
{
    private static readonly DateTime NowUtc = new(2026, 10, 4, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime NowLocal = new(2026, 10, 4, 14, 0, 0, DateTimeKind.Local);

    private static ProcessResult Process(int exitCode, string stderr = "", bool timedOut = false, string stdout = "") =>
        new(exitCode, stdout, stderr, timedOut, TimeSpan.FromSeconds(5));

    private static StreamJsonTranscript Transcript(string? resultLine = null, string? rateLimitLine = null)
    {
        var transcript = new StreamJsonTranscript();
        if (rateLimitLine is not null)
        {
            StreamJsonParser.ParseLine(rateLimitLine, transcript, NowUtc);
        }

        if (resultLine is not null)
        {
            StreamJsonParser.ParseLine(resultLine, transcript, NowUtc);
        }

        return transcript;
    }

    [Fact]
    public async Task No_call_goes_to_claude_before_the_user_agreed()
    {
        // The CLI path points to a file that would fail if started: the call must be refused before anything runs.
        var settings = Substitute.For<global::Kinorascope.Application.Settings.ISettingsStore>();
        var current = new global::Kinorascope.Application.Settings.AppSettings();
        current.Claude.CliPathOverride = Path.Combine(Path.GetTempPath(), "mm-no-consent", "claude.exe");
        settings.Current.Returns(current);
        var runner = new ClaudeCliRunner(
            new global::Kinorascope.Infrastructure.ClaudeCli.Discovery.ClaudeExecutableLocator(settings, NullLogger<global::Kinorascope.Infrastructure.ClaudeCli.Discovery.ClaudeExecutableLocator>.Instance),
            new ExternalProcessRunner(NullLogger<ExternalProcessRunner>.Instance),
            new global::Kinorascope.Infrastructure.Configuration.DataFolderLayout(Path.Combine(Path.GetTempPath(), "mm-no-consent-data")),
            new global::Kinorascope.Infrastructure.FileSystem.GuardedFileSystem(new global::Kinorascope.Infrastructure.FileSystem.ReadOnlyLibraryGuard(NullLogger<global::Kinorascope.Infrastructure.FileSystem.ReadOnlyLibraryGuard>.Instance)),
            new global::Kinorascope.Infrastructure.SystemClock(),
            NullLogger<ClaudeCliRunner>.Instance,
            settings);
        var call = new ClaudeCliCall("sonnet", "low", "system", null, "ping", null, string.Empty, [], TimeSpan.FromSeconds(5), QuotaSnapshotSource.Ping);

        var result = await runner.RunAsync(call, TestContext.Current.CancellationToken);

        result.Failure.ShouldBe(AiFailureKind.ProviderUnavailable);
        result.ErrorMessage.ShouldBe(ClaudeCliRunner.NoConsentMessage);
        result.Process.ShouldBeNull();
        Directory.Exists(Path.Combine(Path.GetTempPath(), "mm-no-consent-data", "cli-cwd")).ShouldBeFalse();
    }

    [Fact]
    public void Successful_sample_is_not_a_failure()
    {
        var transcript = StreamJsonParserTests.ParseSample("image-schema-sonnet.stream.jsonl");

        ClaudeCliRunner.Classify(transcript, Process(0), NowUtc, NowLocal).Failure.ShouldBeNull();
    }

    [Fact]
    public void Timeout_wins()
    {
        ClaudeCliRunner.Classify(new StreamJsonTranscript(), Process(-1, timedOut: true), NowUtc, NowLocal).Failure
            .ShouldBe(AiFailureKind.Timeout);
    }

    [Fact]
    public void Limit_text_in_the_result_is_a_quota_failure_with_the_reset_time()
    {
        var transcript = Transcript("""{"type":"result","subtype":"success","is_error":true,"result":"You've hit your session limit · resets 3:45pm"}""");

        var (failure, message, retryAfter) = ClaudeCliRunner.Classify(transcript, Process(1), NowUtc, NowLocal);

        failure.ShouldBe(AiFailureKind.QuotaLimitReached);
        message.ShouldNotBeNull().ShouldContain("session limit");
        retryAfter.ShouldBe(new DateTime(2026, 10, 4, 15, 45, 0, DateTimeKind.Local).ToUniversalTime());
    }

    [Fact]
    public void Rejected_rate_limit_event_with_a_failed_call_is_a_quota_failure_until_the_window_reset()
    {
        var transcript = Transcript(
            """{"type":"result","is_error":true,"result":"API Error: 429"}""",
            """{"type":"rate_limit_event","rate_limit_info":{"status":"rejected","unifiedWindows":{"five_hour":{"utilization":1.0,"resetsAt":1791137400},"seven_day":{"utilization":0.5,"resetsAt":1791309600}}}}""");

        var (failure, _, retryAfter) = ClaudeCliRunner.Classify(transcript, Process(1), NowUtc, NowLocal);

        failure.ShouldBe(AiFailureKind.QuotaLimitReached);
        retryAfter.ShouldBe(DateTimeOffset.FromUnixTimeSeconds(1791137400).UtcDateTime);
    }

    [Fact]
    public void Schema_retries_exhausted_is_invalid_output()
    {
        var transcript = Transcript("""{"type":"result","subtype":"error_max_structured_output_retries","is_error":true}""");

        ClaudeCliRunner.Classify(transcript, Process(1), NowUtc, NowLocal).Failure.ShouldBe(AiFailureKind.InvalidOutput);
    }

    [Fact]
    public void Missing_login_is_provider_unavailable()
    {
        ClaudeCliRunner.Classify(new StreamJsonTranscript(), Process(1, "Invalid API key · Please run /login"), NowUtc, NowLocal).Failure
            .ShouldBe(AiFailureKind.ProviderUnavailable);
    }

    [Fact]
    public void Unknown_crash_is_a_provider_error_with_stderr()
    {
        var (failure, message, _) = ClaudeCliRunner.Classify(new StreamJsonTranscript(), Process(3, "error: unknown option '--foo'"), NowUtc, NowLocal);

        failure.ShouldBe(AiFailureKind.ProviderError);
        message.ShouldBe("error: unknown option '--foo'");
    }

    [Fact]
    public void Arguments_isolate_the_cli_and_use_stdin_for_images()
    {
        var call = new ClaudeCliCall("sonnet", "low", "rubric", "{\"type\":\"object\"}", null, "{\"type\":\"user\"}", string.Empty, [],
            TimeSpan.FromMinutes(3), QuotaSnapshotSource.RateLimitEvent);

        var arguments = ClaudeCliRunner.BuildArguments(call);

        arguments[0].ShouldBe("-p");
        arguments.ShouldContain("--strict-mcp-config");
        arguments.ShouldContain("--no-session-persistence");
        arguments.ShouldContain("--disable-slash-commands");
        arguments.ShouldNotContain("--bare");
        arguments.ShouldNotContain("--allowedTools");
        arguments[arguments.IndexOf("--tools") + 1].ShouldBe(string.Empty);
        arguments[arguments.IndexOf("--input-format") + 1].ShouldBe("stream-json");
        arguments[arguments.IndexOf("--setting-sources") + 1].ShouldBe("local");
        arguments[arguments.IndexOf("--json-schema") + 1].ShouldBe("{\"type\":\"object\"}");
        arguments[arguments.IndexOf("--effort") + 1].ShouldBe("low");
    }

    [Fact]
    public void Text_call_passes_the_prompt_as_argument_and_read_tool_fallback_adds_directories()
    {
        var call = new ClaudeCliCall("haiku", null, "sys", null, "Reply with OK.", null, "Read", [@"I:\Data\frames"],
            TimeSpan.FromMinutes(1), QuotaSnapshotSource.Ping);

        var arguments = ClaudeCliRunner.BuildArguments(call);

        arguments[1].ShouldBe("Reply with OK.");
        arguments.ShouldNotContain("--input-format");
        arguments.ShouldNotContain("--effort");
        arguments.ShouldNotContain("--json-schema");
        arguments[arguments.IndexOf("--allowedTools") + 1].ShouldBe("Read");
        arguments[arguments.IndexOf("--add-dir") + 1].ShouldBe(@"I:\Data\frames");
    }

    [Fact]
    public void Report_uses_the_resolved_model_and_the_quota_of_the_call()
    {
        var transcript = StreamJsonParserTests.ParseSample("image-schema-sonnet.stream.jsonl");
        var run = new ClaudeCliRunResult(NowUtc, "sonnet", "claude.exe", transcript, Process(0), null, null, null);

        var report = run.ToReport().ShouldNotBeNull();

        report.Model.ShouldBe("claude-sonnet-5-5");
        report.Turns.ShouldBe(2);
        report.Quota.ShouldNotBeNull();
        report.ListCostUsd.ShouldBe(0.012788);
    }

    [Fact]
    public void The_answering_model_is_the_assistant_messages_one_even_when_a_helper_wrote_more_tokens()
    {
        // A sonnet verdict whose run also used the CLI's haiku helper for more output tokens than the short answer.
        string[] lines =
        [
            """{"type":"assistant","message":{"model":"claude-sonnet-5-5","content":[{"type":"text","text":"{}"}]}}""",
            """{"type":"result","subtype":"success","is_error":false,"duration_ms":9000,"num_turns":1,"result":"{}","usage":{"input_tokens":2,"output_tokens":360},"modelUsage":{"claude-haiku-5-5":{"outputTokens":524,"contextWindow":200000},"claude-sonnet-5-5":{"outputTokens":360,"contextWindow":1000000}}}""",
        ];
        var transcript = new StreamJsonTranscript();
        foreach (var line in lines)
        {
            StreamJsonParser.ParseLine(line, transcript, NowUtc);
        }

        var report = new ClaudeCliRunResult(NowUtc, "sonnet", "claude.exe", transcript, Process(0), null, null, null).ToReport().ShouldNotBeNull();

        transcript.Result!.ResolvedModel.ShouldBe("claude-haiku-5-5", "the most output tokens");
        report.Model.ShouldBe("claude-sonnet-5-5");
        report.ContextWindow.ShouldBe(1_000_000);
    }

    [Fact]
    public async Task Nesting_markers_and_api_keys_are_removed_from_the_child_environment()
    {
        Environment.SetEnvironmentVariable("CLAUDECODE", "1");
        Environment.SetEnvironmentVariable("CLAUDE_CODE_MM_TEST", "1");
        Environment.SetEnvironmentVariable("MM_KEEP_ME", "1");
        try
        {
            var runner = new ExternalProcessRunner(NullLogger<ExternalProcessRunner>.Instance);
            var result = await runner.RunAsync(
                new ProcessRequest("cmd.exe", ["/c", "set"], null, TimeSpan.FromSeconds(20), null, ClaudeCliRunner.RemovedEnvironmentVariables),
                null,
                TestContext.Current.CancellationToken);

            result.Succeeded.ShouldBeTrue();
            result.StandardOutput.ShouldContain("MM_KEEP_ME=1");
            result.StandardOutput.ShouldNotContain("CLAUDECODE=");
            result.StandardOutput.ShouldNotContain("CLAUDE_CODE_");
            result.StandardOutput.ShouldNotContain("ANTHROPIC_API_KEY=");
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLAUDE_CODE_MM_TEST", null);
            Environment.SetEnvironmentVariable("MM_KEEP_ME", null);
        }
    }
}
