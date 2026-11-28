using System.Text.Json;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Usage;
using Kinorascope.Infrastructure.ClaudeCli.Discovery;
using Kinorascope.Infrastructure.ClaudeCli.Execution;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Processes;

namespace Kinorascope.Infrastructure.ClaudeCli.Usage;

/// <summary>
/// Checks the Claude CLI: located, version, logged in with the subscription and — optionally — a
/// compatibility self-test that verifies the undocumented parts we depend on (<c>rate_limit_event</c>) and
/// structured output in one small call.
/// </summary>
/// <param name="locator">CLI locator.</param>
/// <param name="processRunner">Process runner.</param>
/// <param name="runner">CLI runner (self-test).</param>
/// <param name="dataFolder">Data folder.</param>
/// <param name="fileSystem">The only writer (creates the working directory).</param>
/// <param name="logger">Logger.</param>
public sealed class ClaudeCliHealthCheck(
    ClaudeExecutableLocator locator,
    ExternalProcessRunner processRunner,
    ClaudeCliRunner runner,
    IDataFolder dataFolder,
    GuardedFileSystem fileSystem,
    ILogger<ClaudeCliHealthCheck> logger) : IAiProviderHealthCheck
{
    private const string SelfTestSchema = """{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"],"additionalProperties":false}""";

    /// <inheritdoc />
    public async Task<ProviderHealth> CheckAsync(bool runSelfTest, CancellationToken cancellationToken)
    {
        var messages = new List<string>();
        var executable = locator.Locate();
        if (executable is null)
        {
            messages.Add("Claude Code CLI was not found. Install the Claude Code extension for VS Code or set the CLI path in Settings.");
            return new ProviderHealth(false, null, null, false, null, null, null, messages);
        }

        fileSystem.CreateDirectory(dataFolder.CliWorkingDirectory);
        var versionRun = await RunAsync(executable, ["--version"], cancellationToken).ConfigureAwait(false);
        var version = versionRun.Succeeded ? ParseVersion(versionRun.StandardOutput) : null;
        if (version is null)
        {
            messages.Add($"'claude --version' failed: {versionRun.StandardError.Trim()}");
        }

        var authRun = await RunAsync(executable, ["auth", "status"], cancellationToken).ConfigureAwait(false);
        var (loggedIn, authMethod, subscription) = ParseAuthStatus(authRun.StandardOutput);
        var signedOut = SaysSignedOut(authRun.StandardOutput);
        if (!loggedIn)
        {
            messages.Add("The Claude CLI is not logged in. Run 'claude' in a terminal and log in with your Claude subscription (/login).");
        }
        else if (authMethod is not null && !authMethod.Equals("claude.ai", StringComparison.OrdinalIgnoreCase))
        {
            messages.Add($"The CLI is logged in with '{authMethod}', not with a Claude subscription; calls may be billed.");
        }

        bool? selfTest = null;
        if (runSelfTest && loggedIn)
        {
            var run = await runner.RunAsync(ClaudeCliQuotaProbe.CreatePingCall(SelfTestSchema), cancellationToken).ConfigureAwait(false);
            var hasQuota = run.Transcript.Quota is { FiveHour: not null } || run.Transcript.Quota is { SevenDay: not null };
            var hasStructured = run.Transcript.Result?.StructuredOutput is not null;
            selfTest = run.IsSuccess && hasQuota && hasStructured;
            if (!run.IsSuccess)
            {
                messages.Add($"Self-test call failed: {run.Failure} — {run.ErrorMessage}");
            }
            else
            {
                if (!hasQuota)
                {
                    messages.Add("Self-test: no rate_limit_event with 5-hour/weekly windows — the quota display is unavailable with this CLI version.");
                }

                if (!hasStructured)
                {
                    messages.Add("Self-test: no structured_output in the result — assessments would fail with this CLI version.");
                }
            }

            logger.LogInformation("Claude CLI self-test {Result}; events seen: {Events}", selfTest == true ? "passed" : "FAILED",
                string.Join(", ", run.Transcript.SeenEventTypes));
        }

        var available = version is not null && loggedIn && selfTest != false;
        logger.LogInformation("Claude CLI health: available {Available}, version {Version}, logged in {LoggedIn} ({Method}, {Subscription})",
            available, version, loggedIn, authMethod, subscription);
        return new ProviderHealth(available, executable, version, loggedIn, authMethod, subscription, selfTest, messages, signedOut);
    }

    /// <summary>
    /// Returns whether <c>claude auth status</c> itself said it is not signed in (<c>"loggedIn": false</c>) — not when its output was
    /// missing or unreadable (a failed check must not clear the user's consent).
    /// </summary>
    /// <param name="output">The output.</param>
    /// <returns><see langword="true"/> for an explicit sign-out.</returns>
    internal static bool SaysSignedOut(string output)
    {
        var start = output.IndexOf('{', StringComparison.Ordinal);
        if (start < 0)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(output[start..]);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty("loggedIn", out var loggedIn) && loggedIn.ValueKind == JsonValueKind.False;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Extracts the version from <c>2.1.289 (Claude Code)</c>.</summary>
    /// <param name="output">The output.</param>
    /// <returns>The version text, or <see langword="null"/>.</returns>
    internal static string? ParseVersion(string output)
    {
        var first = output.Trim().Split([' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return first is not null && Version.TryParse(first, out _) ? first : null;
    }

    /// <summary>
    /// Reads only the fields we need from <c>claude auth status</c> JSON (it also contains the account e-mail and
    /// organisation, which are deliberately ignored and never logged).
    /// </summary>
    /// <param name="output">The output.</param>
    /// <returns>Login state, method and subscription type.</returns>
    internal static (bool LoggedIn, string? AuthMethod, string? SubscriptionType) ParseAuthStatus(string output)
    {
        var start = output.IndexOf('{', StringComparison.Ordinal);
        if (start < 0)
        {
            return (false, null, null);
        }

        try
        {
            using var document = JsonDocument.Parse(output[start..]);
            var root = document.RootElement;
            var loggedIn = root.TryGetProperty("loggedIn", out var l) && l.ValueKind == JsonValueKind.True;
            var method = root.TryGetProperty("authMethod", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
            var subscription = root.TryGetProperty("subscriptionType", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            return (loggedIn, method, subscription);
        }
        catch (JsonException)
        {
            return (false, null, null);
        }
    }

    private Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
        processRunner.RunAsync(
            new ProcessRequest(executable, arguments, dataFolder.CliWorkingDirectory, TimeSpan.FromSeconds(30), null, ClaudeCliRunner.RemovedEnvironmentVariables),
            null,
            cancellationToken);
}
