using System.Globalization;
using System.Text.Json;
using Kinorascope.Domain.Usage;

namespace Kinorascope.Infrastructure.ClaudeCli.Protocol;

/// <summary>The <c>system/init</c> event.</summary>
/// <param name="Model">Resolved model id.</param>
/// <param name="ApiKeySource">Credential source (<c>none</c> = subscription login).</param>
/// <param name="ToolCount">Number of available tools (should be 0).</param>
/// <param name="Version">CLI version.</param>
public sealed record InitEvent(string? Model, string? ApiKeySource, int ToolCount, string? Version);

/// <summary>The <c>result</c> event.</summary>
/// <param name="Subtype">Result subtype (<c>success</c>, <c>error_max_structured_output_retries</c>, …).</param>
/// <param name="IsError">Whether the run failed.</param>
/// <param name="ResultText">Final text (JSON text with <c>--json-schema</c>, or the error text).</param>
/// <param name="StructuredOutput">Raw structured output, when present.</param>
/// <param name="Tokens">Token usage.</param>
/// <param name="ContextWindow">Context window of the model with the most output tokens.</param>
/// <param name="ResolvedModel">Model id reported in <c>modelUsage</c>.</param>
/// <param name="TotalCostUsd">List-price equivalent.</param>
/// <param name="DurationMs">Duration.</param>
/// <param name="Turns">Number of turns.</param>
/// <param name="ApiErrorStatus">HTTP status of an API error, when reported.</param>
public sealed record ResultEvent(
    string? Subtype,
    bool IsError,
    string? ResultText,
    string? StructuredOutput,
    TokenUsage Tokens,
    long? ContextWindow,
    string? ResolvedModel,
    double? TotalCostUsd,
    long DurationMs,
    int Turns,
    int? ApiErrorStatus)
{
    /// <summary>Gets the context window of every model in <c>modelUsage</c> (the answering model's and the CLI's helpers').</summary>
    public IReadOnlyDictionary<string, long> ContextWindows { get; init; } = new Dictionary<string, long>();
}

/// <summary>Everything collected from one CLI run.</summary>
public sealed class StreamJsonTranscript
{
    /// <summary>Gets or sets the init event.</summary>
    public InitEvent? Init { get; set; }

    /// <summary>Gets or sets the latest quota snapshot (from <c>rate_limit_event</c>).</summary>
    public QuotaSnapshot? Quota { get; set; }

    /// <summary>Gets or sets the result event.</summary>
    public ResultEvent? Result { get; set; }

    /// <summary>Gets or sets the model reported by assistant messages.</summary>
    public string? AssistantModel { get; set; }

    /// <summary>Gets the number of lines that could not be parsed (tolerated, logged).</summary>
    public int UnparsedLines { get; set; }

    /// <summary>Gets or sets the source recorded on quota snapshots (analysis call or ping).</summary>
    public QuotaSnapshotSource SnapshotSource { get; set; } = QuotaSnapshotSource.RateLimitEvent;

    /// <summary>Gets the event types that were seen (for the compatibility self-test).</summary>
    public HashSet<string> SeenEventTypes { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Tolerant parser of <c>claude -p --output-format stream-json --verbose</c> output. Unknown event
/// types and fields are ignored; <c>rate_limit_event</c> is undocumented,
/// so every field is optional.
/// </summary>
public static class StreamJsonParser
{
    /// <summary>Parses one output line into the transcript.</summary>
    /// <param name="line">The JSON line.</param>
    /// <param name="transcript">The transcript to update.</param>
    /// <param name="nowUtc">Capture time for quota snapshots.</param>
    public static void ParseLine(string line, StreamJsonTranscript transcript, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(transcript);
        if (string.IsNullOrWhiteSpace(line) || line[0] != '{')
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var type = GetString(root, "type") ?? string.Empty;
            transcript.SeenEventTypes.Add(type);
            switch (type)
            {
                case "system" when GetString(root, "subtype") == "init":
                    transcript.Init = new InitEvent(
                        GetString(root, "model"),
                        GetString(root, "apiKeySource"),
                        root.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Array ? tools.GetArrayLength() : 0,
                        GetString(root, "claude_code_version"));
                    break;
                case "rate_limit_event":
                    transcript.Quota = ParseRateLimit(root, nowUtc, transcript.SnapshotSource) ?? transcript.Quota;
                    break;
                case "assistant":
                    if (root.TryGetProperty("message", out var message))
                    {
                        transcript.AssistantModel = GetString(message, "model") ?? transcript.AssistantModel;
                    }

                    break;
                case "result":
                    transcript.Result = ParseResult(root);
                    break;
            }
        }
        catch (JsonException)
        {
            transcript.UnparsedLines++;
        }
    }

    /// <summary>Parses a <c>rate_limit_event</c> into a quota snapshot.</summary>
    /// <param name="root">The event.</param>
    /// <param name="nowUtc">Capture time.</param>
    /// <param name="source">Origin recorded on the snapshot.</param>
    /// <returns>The snapshot, or <see langword="null"/> when no window is present.</returns>
    public static QuotaSnapshot? ParseRateLimit(JsonElement root, DateTime nowUtc, QuotaSnapshotSource source = QuotaSnapshotSource.RateLimitEvent)
    {
        if (!root.TryGetProperty("rate_limit_info", out var info))
        {
            return null;
        }

        QuotaWindow? fiveHour = null;
        QuotaWindow? sevenDay = null;
        if (info.TryGetProperty("unifiedWindows", out var windows) && windows.ValueKind == JsonValueKind.Object)
        {
            fiveHour = ParseWindow(windows, "five_hour");
            sevenDay = ParseWindow(windows, "seven_day");
        }

        // Older shape: a single window described by utilization/resetsAt/rateLimitType at the top level.
        var type = GetString(info, "rateLimitType");
        if (fiveHour is null && sevenDay is null && GetDouble(info, "utilization") is { } utilization)
        {
            var window = new QuotaWindow(utilization, FromEpoch(GetDouble(info, "resetsAt")));
            if (type == "seven_day")
            {
                sevenDay = window;
            }
            else
            {
                fiveHour = window;
            }
        }

        var status = GetString(info, "status");
        if (fiveHour is null && sevenDay is null && status is null)
        {
            return null;
        }

        var limitReached = status is not null && !status.StartsWith("allowed", StringComparison.OrdinalIgnoreCase);
        return QuotaSnapshot.Capture(nowUtc, fiveHour, sevenDay, status, type, source, limitReached);
    }

    private static QuotaWindow? ParseWindow(JsonElement windows, string name)
    {
        if (!windows.TryGetProperty(name, out var window) || GetDouble(window, "utilization") is not { } utilization)
        {
            return null;
        }

        return new QuotaWindow(Math.Max(0, utilization), FromEpoch(GetDouble(window, "resetsAt")));
    }

    private static ResultEvent ParseResult(JsonElement root)
    {
        var tokens = TokenUsage.None;
        if (root.TryGetProperty("usage", out var usage))
        {
            var thinking = usage.TryGetProperty("output_tokens_details", out var details) ? GetLong(details, "thinking_tokens") ?? 0 : 0;
            tokens = new TokenUsage(
                GetLong(usage, "input_tokens") ?? 0,
                GetLong(usage, "cache_read_input_tokens") ?? 0,
                GetLong(usage, "cache_creation_input_tokens") ?? 0,
                GetLong(usage, "output_tokens") ?? 0,
                thinking);
        }

        long? contextWindow = null;
        string? model = null;
        var windows = new Dictionary<string, long>(StringComparer.Ordinal);
        if (root.TryGetProperty("modelUsage", out var modelUsage) && modelUsage.ValueKind == JsonValueKind.Object)
        {
            foreach (var entry in modelUsage.EnumerateObject())
            {
                if (entry.Value.ValueKind == JsonValueKind.Object && GetLong(entry.Value, "contextWindow") is { } window)
                {
                    windows[entry.Name] = window;
                }
            }

            // The main model is the one with the most output tokens (helper calls may appear as well).
            var main = modelUsage.EnumerateObject()
                .OrderByDescending(p => GetLong(p.Value, "outputTokens") ?? 0)
                .FirstOrDefault();
            if (main.Value.ValueKind == JsonValueKind.Object)
            {
                model = main.Name;
                contextWindow = GetLong(main.Value, "contextWindow");
            }
        }

        string? structured = null;
        if (root.TryGetProperty("structured_output", out var output) && output.ValueKind == JsonValueKind.Object)
        {
            structured = output.GetRawText();
        }

        return new ResultEvent(
            GetString(root, "subtype"),
            root.TryGetProperty("is_error", out var isError) && isError.ValueKind == JsonValueKind.True,
            GetString(root, "result"),
            structured,
            tokens,
            contextWindow,
            model,
            GetDouble(root, "total_cost_usd"),
            GetLong(root, "duration_ms") ?? 0,
            (int)(GetLong(root, "num_turns") ?? 0),
            (int?)GetLong(root, "api_error_status"))
        {
            ContextWindows = windows,
        };
    }

    private static DateTime? FromEpoch(double? seconds) =>
        seconds is > 0 ? DateTimeOffset.FromUnixTimeSeconds((long)seconds.Value).UtcDateTime : null;

    private static string? GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static double? GetDouble(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.Number => value.GetDouble(),
                JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
                _ => null,
            }
            : null;

    private static long? GetLong(JsonElement element, string name) =>
        GetDouble(element, name) is { } value ? (long)value : null;
}
