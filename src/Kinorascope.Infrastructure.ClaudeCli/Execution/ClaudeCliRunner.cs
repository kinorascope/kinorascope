using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Usage;
using Kinorascope.Domain.Usage;
using Kinorascope.Infrastructure.ClaudeCli.Discovery;
using Kinorascope.Infrastructure.ClaudeCli.Protocol;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Processes;

namespace Kinorascope.Infrastructure.ClaudeCli.Execution;

/// <summary>One headless CLI call.</summary>
/// <param name="Model">Model alias or id.</param>
/// <param name="Effort">Effort level, or <see langword="null"/> for the CLI default.</param>
/// <param name="SystemPrompt">System prompt (replaces the default Claude Code prompt).</param>
/// <param name="JsonSchema">Output schema (single-line JSON), or <see langword="null"/> for free text.</param>
/// <param name="PromptText">Prompt passed as the <c>-p</c> argument (text-only calls), or <see langword="null"/>.</param>
/// <param name="StandardInputMessage">One <c>stream-json</c> user message sent on stdin (image calls), or <see langword="null"/>.</param>
/// <param name="Tools">Built-in tools to allow (<c>""</c> = none, <c>"Read"</c> for the file-path fallback).</param>
/// <param name="AdditionalDirectories">Directories the <c>Read</c> tool may access.</param>
/// <param name="Timeout">Hard timeout.</param>
/// <param name="SnapshotSource">Source recorded on the quota snapshot.</param>
public sealed record ClaudeCliCall(
    string Model,
    string? Effort,
    string SystemPrompt,
    string? JsonSchema,
    string? PromptText,
    string? StandardInputMessage,
    string Tools,
    IReadOnlyList<string> AdditionalDirectories,
    TimeSpan Timeout,
    QuotaSnapshotSource SnapshotSource);

/// <summary>Outcome of one CLI call: the parsed transcript and, when it failed, a typed failure.</summary>
/// <param name="StartedAtUtc">Start time.</param>
/// <param name="RequestedModel">Requested model alias.</param>
/// <param name="ExecutablePath">CLI path, or <see langword="null"/> when not found.</param>
/// <param name="Transcript">Parsed output.</param>
/// <param name="Process">Process result, when the CLI ran.</param>
/// <param name="Failure">Failure kind, or <see langword="null"/> on success.</param>
/// <param name="ErrorMessage">Failure text.</param>
/// <param name="RetryAfterUtc">Reset time for quota failures.</param>
public sealed record ClaudeCliRunResult(
    DateTime StartedAtUtc,
    string RequestedModel,
    string? ExecutablePath,
    StreamJsonTranscript Transcript,
    ProcessResult? Process,
    AiFailureKind? Failure,
    string? ErrorMessage,
    DateTime? RetryAfterUtc)
{
    /// <summary>Gets a value indicating whether the call succeeded.</summary>
    public bool IsSuccess => Failure is null;

    /// <summary>Builds the call accounting; <see langword="null"/> when the CLI never produced output.</summary>
    /// <returns>The report.</returns>
    public AiCallReport? ToReport()
    {
        var result = Transcript.Result;
        if (result is null && Transcript.Quota is null)
        {
            return null;
        }

        // The model that wrote the answer is the assistant messages' one: the CLI's own helper calls (haiku) appear in modelUsage
        // too and wrote more tokens than a short verdict now and then — two of four sonnet verdicts were stored as haiku's.
        var answered = Transcript.AssistantModel;
        var model = answered ?? result?.ResolvedModel ?? Transcript.Init?.Model ?? RequestedModel;
        var contextWindow = answered is not null && result?.ContextWindows.TryGetValue(answered, out var window) == true ? window : result?.ContextWindow;
        return new AiCallReport(
            StartedAtUtc,
            model,
            result?.Tokens ?? TokenUsage.None,
            contextWindow,
            result?.TotalCostUsd,
            result?.DurationMs ?? (long)(Process?.Duration.TotalMilliseconds ?? 0),
            result?.Turns ?? 0,
            Transcript.Quota);
    }
}

/// <summary>
/// Runs <c>claude -p</c> isolated from the user's environment: no tools,
/// no MCP servers, no session files, only local settings, an empty working directory in the data folder and without
/// the variables that tell a CLI it runs inside another Claude Code session. Output is parsed line by line as it streams.
/// </summary>
/// <param name="locator">CLI locator.</param>
/// <param name="processRunner">Process runner.</param>
/// <param name="dataFolder">Data folder (CLI working directory).</param>
/// <param name="fileSystem">The only writer (creates the working directory).</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
/// <param name="settings">Settings (the user's consent — no call runs without it).</param>
public sealed class ClaudeCliRunner(
    ClaudeExecutableLocator locator,
    ExternalProcessRunner processRunner,
    IDataFolder dataFolder,
    GuardedFileSystem fileSystem,
    IClock clock,
    ILogger<ClaudeCliRunner> logger,
    ISettingsStore settings)
{
    /// <summary>The failure text of a call refused because the user has not agreed to send frames to Claude.</summary>
    internal const string NoConsentMessage = "Claude is off: the user has not agreed to send frames to Claude (Settings → Claude & quota).";

    /// <summary>
    /// Variables removed from the child environment: the nesting markers of a parent Claude Code session, and API keys
    /// so the call always uses the subscription login (never pay-per-token API billing).
    /// </summary>
    internal static readonly IReadOnlyList<string> RemovedEnvironmentVariables =
        ["CLAUDECODE", "CLAUDE_CODE_*", "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN"];

    /// <summary>Runs the call.</summary>
    /// <param name="call">The call.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result (never throws for CLI failures; cancellation propagates).</returns>
    public async Task<ClaudeCliRunResult> RunAsync(ClaudeCliCall call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        var startedAt = clock.UtcNow;
        var transcript = new StreamJsonTranscript { SnapshotSource = call.SnapshotSource };

        // Every model call — an assessment, a quota ping, the self-test — passes here: none goes to Anthropic before the user agreed.
        if (!ClaudeConsentPolicy.IsGiven(settings.Current.Claude))
        {
            logger.LogDebug("Claude CLI call refused: no consent to send frames to Claude");
            return new ClaudeCliRunResult(startedAt, call.Model, null, transcript, null, AiFailureKind.ProviderUnavailable, NoConsentMessage, null);
        }

        var executable = locator.Locate();
        if (executable is null)
        {
            return new ClaudeCliRunResult(startedAt, call.Model, null, transcript, null, AiFailureKind.ProviderUnavailable,
                "Claude Code CLI (claude.exe) was not found. Install the Claude Code extension or set the CLI path in Settings.", null);
        }

        fileSystem.CreateDirectory(dataFolder.CliWorkingDirectory);
        var request = new ProcessRequest(
            executable,
            BuildArguments(call),
            dataFolder.CliWorkingDirectory,
            call.Timeout,
            call.StandardInputMessage is null ? null : call.StandardInputMessage + "\n",
            RemovedEnvironmentVariables);

        logger.LogDebug("Claude CLI call: model {Model}, effort {Effort}, schema {HasSchema}, stdin {StdinLength} chars",
            call.Model, call.Effort ?? "default", call.JsonSchema is not null, call.StandardInputMessage?.Length ?? 0);
        var process = await processRunner.RunAsync(
            request,
            line =>
            {
                logger.LogTrace("CLI: {Line}", line.Length > 2000 ? line[..2000] + "…" : line);
                StreamJsonParser.ParseLine(line, transcript, clock.UtcNow);
            },
            cancellationToken).ConfigureAwait(false);

        if (transcript.UnparsedLines > 0)
        {
            logger.LogWarning("Claude CLI produced {Count} unparsable output lines", transcript.UnparsedLines);
        }

        if (transcript.Init is { ApiKeySource: { } source } && source != "none")
        {
            logger.LogWarning("Claude CLI used credential source {Source} instead of the subscription login", source);
        }

        var (failure, message, retryAfter) = Classify(transcript, process, clock.UtcNow, DateTime.Now);
        if (failure is not null)
        {
            logger.LogWarning("Claude CLI call failed: {Failure} — {Message} (exit {ExitCode}, {Duration})",
                failure, message, process.ExitCode, process.Duration);
        }

        return new ClaudeCliRunResult(startedAt, call.Model, executable, transcript, process, failure, message, retryAfter);
    }

    /// <summary>Builds the argument list (passed via <c>ArgumentList</c>, never through a shell).</summary>
    /// <param name="call">The call.</param>
    /// <returns>The arguments.</returns>
    internal static List<string> BuildArguments(ClaudeCliCall call)
    {
        var arguments = new List<string> { "-p" };
        if (call.PromptText is not null)
        {
            arguments.Add(call.PromptText);
        }

        if (call.StandardInputMessage is not null)
        {
            arguments.AddRange(["--input-format", "stream-json"]);
        }

        arguments.AddRange(["--output-format", "stream-json", "--verbose", "--model", call.Model]);
        if (!string.IsNullOrWhiteSpace(call.Effort))
        {
            arguments.AddRange(["--effort", call.Effort]);
        }

        arguments.AddRange(["--tools", call.Tools]);
        if (call.Tools.Length > 0)
        {
            arguments.AddRange(["--allowedTools", call.Tools]);
        }

        foreach (var directory in call.AdditionalDirectories)
        {
            arguments.AddRange(["--add-dir", directory]);
        }

        arguments.AddRange(
        [
            "--strict-mcp-config",
            "--no-session-persistence",
            "--setting-sources", "local",
            "--disable-slash-commands",
            "--system-prompt", call.SystemPrompt,
        ]);

        if (call.JsonSchema is not null)
        {
            arguments.AddRange(["--json-schema", call.JsonSchema]);
        }

        return arguments;
    }

    /// <summary>Classifies the outcome of a finished call.</summary>
    /// <param name="transcript">Parsed output.</param>
    /// <param name="process">Process result.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <param name="nowLocal">Current local time (for "resets 3:45pm").</param>
    /// <returns>The failure kind, message and retry time; all <see langword="null"/> on success.</returns>
    internal static (AiFailureKind? Failure, string? Message, DateTime? RetryAfterUtc) Classify(
        StreamJsonTranscript transcript, ProcessResult process, DateTime nowUtc, DateTime nowLocal)
    {
        if (process.TimedOut)
        {
            return (AiFailureKind.Timeout, $"The Claude CLI call exceeded {process.Duration.TotalSeconds:0} s.", null);
        }

        var result = transcript.Result;
        var failed = result is null || result.IsError || process.ExitCode != 0;
        var errorText = FirstNonEmpty(result?.IsError == true ? result.ResultText : null, process.StandardError, NonJsonOutput(process.StandardOutput))
                        ?? $"Claude CLI exited with code {process.ExitCode}.";

        var quotaRejected = transcript.Quota?.IsLimitReached == true;
        if ((failed && LimitErrorTextParser.IsLimitMessage(errorText)) || (failed && quotaRejected))
        {
            var retryAfter = LimitErrorTextParser.ParseResetUtc(errorText, nowLocal) ?? ResetOfExhaustedWindow(transcript.Quota, nowUtc);
            return (AiFailureKind.QuotaLimitReached, Shorten(errorText), retryAfter);
        }

        if (!failed)
        {
            return (null, null, null);
        }

        if (IsAuthenticationProblem(errorText) || result?.ApiErrorStatus is 401 or 403)
        {
            return (AiFailureKind.ProviderUnavailable, Shorten(errorText), null);
        }

        if (result?.Subtype == "error_max_structured_output_retries")
        {
            return (AiFailureKind.InvalidOutput, "The model did not return output matching the schema.", null);
        }

        return (AiFailureKind.ProviderError, Shorten(errorText), null);
    }

    private static DateTime? ResetOfExhaustedWindow(QuotaSnapshot? quota, DateTime nowUtc)
    {
        if (quota is null)
        {
            return null;
        }

        var windows = new[] { quota.FiveHour, quota.SevenDay }.Where(w => w?.ResetsAtUtc > nowUtc).ToList();
        var exhausted = windows.Where(w => w!.Utilization >= 1.0).ToList();
        return (exhausted.Count > 0 ? exhausted : windows).Select(w => w!.ResetsAtUtc).Max();
    }

    private static bool IsAuthenticationProblem(string text) =>
        text.Contains("/login", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("not logged in", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("invalid api key", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("authentication", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("oauth token", StringComparison.OrdinalIgnoreCase);

    private static string? NonJsonOutput(string stdout) =>
        string.Join('\n', stdout.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '{'));

    private static string? FirstNonEmpty(params string?[] values) =>
        values.Select(v => v?.Trim()).FirstOrDefault(v => !string.IsNullOrEmpty(v));

    private static string Shorten(string text) => text.Length > 500 ? text[..500] + "…" : text;
}
