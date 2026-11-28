using System.Globalization;
using System.Text;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Usage;

namespace Kinorascope.Application.Analysis.Dataset;

/// <summary>One line of <c>items.jsonl</c>: everything recorded about one media item (schema <see cref="CurrentSchema"/>).</summary>
/// <param name="Schema">Record schema version.</param>
/// <param name="ItemId">Media item id.</param>
/// <param name="Library">Library name.</param>
/// <param name="LibraryKind">Library kind.</param>
/// <param name="Kind">Movie or episode.</param>
/// <param name="DisplayTitle">Display title.</param>
/// <param name="Title">Parsed title (or show title).</param>
/// <param name="Year">Year.</param>
/// <param name="Episode">Episode info for series.</param>
/// <param name="Collection">Collection folder name.</param>
/// <param name="RelativeFolder">Folder relative to the library root.</param>
/// <param name="Technical">Denormalised technical facts and score.</param>
/// <param name="Files">Files with their full FFprobe-derived technical profile.</param>
/// <param name="Analysis">The current analysis (the one the item's score comes from), if any.</param>
/// <param name="History">All other analyses of the item (superseded re-rolls, failed captures), newest first.</param>
/// <param name="AiCalls">All AI calls for the item, oldest first, each linked to its analysis when known.</param>
/// <param name="Priority">AI queue priority with the current policy.</param>
/// <param name="SeekStatus">
/// Keyframe-index health from the captures: <c>Broken</c> (a hybrid seek or a decode artefact occurred), <c>Ok</c> (checked fast
/// seeks only), <c>Unchecked</c> (frames captured before the check existed), or <see langword="null"/> without captures.
/// </param>
/// <param name="UserVerdict">The user's verdict (ground truth), if any.</param>
public sealed record DatasetItemRecord(
    string Schema,
    Guid ItemId,
    string Library,
    LibraryKind LibraryKind,
    MediaItemKind Kind,
    string DisplayTitle,
    string Title,
    int? Year,
    EpisodeInfo? Episode,
    string? Collection,
    string RelativeFolder,
    DatasetTechnical Technical,
    IReadOnlyList<DatasetFile> Files,
    DatasetAnalysis? Analysis,
    IReadOnlyList<DatasetAnalysis> History,
    IReadOnlyList<DatasetAiCall> AiCalls,
    DatasetPriority Priority,
    string? SeekStatus,
    UserVerdict? UserVerdict)
{
    /// <summary>The current schema version of the dataset records (v2: analysis history, rejections, verdicts per analysis).</summary>
    public const string CurrentSchema = "kinorascope-dataset-v2";
}

/// <summary>Technical facts of the item.</summary>
/// <param name="PolicyVersion">Technical scoring policy version.</param>
/// <param name="Score">Technical score.</param>
/// <param name="ResolutionClass">Resolution class.</param>
/// <param name="FormatLabel">Format label (e.g. "2160p HDR10").</param>
/// <param name="Codec">Video codec.</param>
/// <param name="Width">Width.</param>
/// <param name="Height">Height.</param>
/// <param name="BitrateKbps">Overall bitrate in kbps.</param>
/// <param name="BitsPerPixel">Bits per pixel per frame.</param>
/// <param name="DurationSeconds">Total duration.</param>
/// <param name="HdrFormat">HDR format.</param>
/// <param name="TotalSizeBytes">Total size of all parts.</param>
/// <param name="PartCount">Number of parts.</param>
public sealed record DatasetTechnical(
    string PolicyVersion, double? Score, ResolutionClass? ResolutionClass, string? FormatLabel, string? Codec, int? Width, int? Height,
    long? BitrateKbps, double? BitsPerPixel, double? DurationSeconds, HdrFormat? HdrFormat, long TotalSizeBytes, int PartCount);

/// <summary>One file of the item.</summary>
/// <param name="RelativePath">Path relative to the library root.</param>
/// <param name="PartNumber">Part number.</param>
/// <param name="SizeBytes">Size.</param>
/// <param name="ProbeError">Probe error, if any.</param>
/// <param name="Profile">Full technical profile.</param>
public sealed record DatasetFile(string RelativePath, int PartNumber, long SizeBytes, string? ProbeError, TechnicalProfile? Profile);

/// <summary>One quality analysis (frame roll) with everything measured and judged in it.</summary>
/// <param name="AnalysisId">Analysis id.</param>
/// <param name="IsCurrent">Whether the item's score comes from this analysis.</param>
/// <param name="FrameRoll">Frame roll (0 = first placement).</param>
/// <param name="Status">Status.</param>
/// <param name="CreatedAtUtc">Created.</param>
/// <param name="FailureReason">Why the analysis failed, if it did.</param>
/// <param name="MetricsScore">Metrics score (also for analyses recorded before the evaluation existed).</param>
/// <param name="Metrics">Metrics evaluation (aggregates, partial scores, policy version), when recorded.</param>
/// <param name="ScoreBreakdown">How the final score came about, when recorded.</param>
/// <param name="FinalScore">Final score.</param>
/// <param name="Tier">Tier.</param>
/// <param name="IsProvisional">Provisional (no AI) flag.</param>
/// <param name="IsCamSuspect">CAM suspect flag.</param>
/// <param name="Frames">Frames with their metrics.</param>
/// <param name="Rejections">Capture attempts that were not used.</param>
/// <param name="Verdicts">AI verdicts of this analysis, oldest first.</param>
public sealed record DatasetAnalysis(
    Guid AnalysisId, bool IsCurrent, int FrameRoll, AnalysisStatus Status, DateTime CreatedAtUtc, string? FailureReason, double? MetricsScore,
    MetricsEvaluation? Metrics, ScoreBreakdown? ScoreBreakdown, double? FinalScore, QualityTier? Tier, bool IsProvisional, bool IsCamSuspect,
    IReadOnlyList<DatasetFrame> Frames, IReadOnlyList<FrameRejection> Rejections, IReadOnlyList<DatasetVerdict> Verdicts);

/// <summary>One captured frame.</summary>
/// <param name="Kind">Sampled frame or native crop.</param>
/// <param name="Index">Index within its kind.</param>
/// <param name="PartNumber">Part the frame comes from.</param>
/// <param name="TimestampSeconds">Position in the part.</param>
/// <param name="Width">Stored image width.</param>
/// <param name="Height">Stored image height.</param>
/// <param name="Tonemap">Tonemapping used.</param>
/// <param name="SeekMode">How FFmpeg reached the position (Hybrid = broken keyframe index; Unknown = captured before the check).</param>
/// <param name="Metrics">FFmpeg metrics.</param>
/// <param name="ImagePath">Image path relative to the frame store.</param>
/// <param name="AiImagePath">Downscaled AI copy, if one was made.</param>
public sealed record DatasetFrame(
    FrameKind Kind, int Index, int PartNumber, double TimestampSeconds, int Width, int Height, TonemapMethod Tonemap, FrameSeekMode SeekMode,
    FrameMetrics Metrics, string ImagePath, string? AiImagePath);

/// <summary>One AI verdict.</summary>
/// <param name="Model">Model id.</param>
/// <param name="PromptVersion">Rubric/schema version.</param>
/// <param name="IsSecondOpinion">Second opinion flag.</param>
/// <param name="IsEffective">Whether this verdict is the one its analysis uses for scoring.</param>
/// <param name="Score">AI score.</param>
/// <param name="SourceType">Source type.</param>
/// <param name="Confidence">Confidence.</param>
/// <param name="Flags">Flag names.</param>
/// <param name="Reason">Reason.</param>
/// <param name="FrameNotes">Per-frame notes.</param>
/// <param name="AssessedAtUtc">When.</param>
/// <param name="UsageRecordId">The AI call that produced the verdict.</param>
public sealed record DatasetVerdict(
    string Model, string PromptVersion, bool IsSecondOpinion, bool IsEffective, double Score, SourceType SourceType, double Confidence,
    IReadOnlyList<string> Flags, string Reason, IReadOnlyList<FrameNote> FrameNotes, DateTime AssessedAtUtc, Guid? UsageRecordId);

/// <summary>One AI call.</summary>
/// <param name="CallId">Usage record id.</param>
/// <param name="AnalysisId">The analysis whose frames were sent (from the trace, or from the verdict the call produced).</param>
/// <param name="StartedAtUtc">Start time.</param>
/// <param name="Purpose">Purpose.</param>
/// <param name="Model">Resolved model id.</param>
/// <param name="PromptVersion">Prompt version.</param>
/// <param name="Succeeded">Success flag.</param>
/// <param name="ErrorMessage">Error, if any.</param>
/// <param name="Tokens">Token usage.</param>
/// <param name="ContextWindow">Context window size.</param>
/// <param name="ListCostUsd">List-price equivalent.</param>
/// <param name="DurationMs">Duration.</param>
/// <param name="Turns">Model turns.</param>
/// <param name="FiveHourUtilization">5-hour utilisation at the start.</param>
/// <param name="FiveHourResetsAtUtc">Reset of that 5-hour window (identifies the window).</param>
/// <param name="SevenDayUtilization">Weekly utilisation at the start.</param>
/// <param name="SevenDayResetsAtUtc">Reset of that weekly window.</param>
/// <param name="Trace">What was sent and received (null for calls recorded by an early version).</param>
public sealed record DatasetAiCall(
    Guid CallId, Guid? AnalysisId, DateTime StartedAtUtc, AiCallPurpose Purpose, string Model, string? PromptVersion, bool Succeeded,
    string? ErrorMessage, TokenUsage Tokens, long? ContextWindow, double? ListCostUsd, long DurationMs, int Turns, double? FiveHourUtilization,
    DateTime? FiveHourResetsAtUtc, double? SevenDayUtilization, DateTime? SevenDayResetsAtUtc, AiCallTrace? Trace);

/// <summary>AI queue priority of the item.</summary>
/// <param name="PolicyVersion">Priority policy version.</param>
/// <param name="Suspicion">Suspicion points.</param>
/// <param name="Signals">Signal names.</param>
public sealed record DatasetPriority(string PolicyVersion, double Suspicion, IReadOnlyList<string> Signals);

/// <summary>Builds dataset records and CSV rows from <see cref="DatasetSourceItem"/>s. Pure.</summary>
public static class DatasetRecordBuilder
{
    /// <summary>Column names of <c>items.csv</c>.</summary>
    public static readonly IReadOnlyList<string> ItemColumns =
    [
        "item_id", "library", "kind", "title", "year", "season", "episode", "resolution_class", "format_label", "codec", "width", "height",
        "bitrate_kbps", "bits_per_pixel", "duration_min", "hdr_format", "size_mb", "technical_score", "metrics_score",
        "blockiness_mean", "blur_mean", "luma_minimum_mean", "luma_minimum_lowest", "dynamic_range_mean", "saturation_mean",
        "ai_score", "ai_source_type", "ai_confidence", "ai_model", "ai_flags", "verdicts", "final_score", "tier", "is_provisional",
        "is_cam_suspect", "priority_suspicion", "priority_signals", "user_verdict", "ai_calls", "ai_context_tokens", "ai_output_tokens",
        "ai_list_cost_usd", "seek_status", "hybrid_seek_frames", "rejections", "decode_artefact_rejections", "earlier_analyses",
    ];

    /// <summary>Column names of <c>frames.csv</c>.</summary>
    public static readonly IReadOnlyList<string> FrameColumns =
    [
        "item_id", "title", "analysis_id", "is_current", "kind", "index", "part", "timestamp_s", "width", "height", "tonemap", "seek_mode",
        "luma_minimum", "luma_average", "luma_maximum", "saturation", "blur", "blockiness", "image_path",
    ];

    /// <summary>Column names of <c>rejections.csv</c>.</summary>
    public static readonly IReadOnlyList<string> RejectionColumns =
    [
        "item_id", "title", "analysis_id", "is_current", "kind", "index", "part", "timestamp_s", "reason", "seek_mode", "luma_average",
        "saturation", "blockiness", "error",
    ];

    /// <summary>Column names of <c>ai-calls.csv</c>.</summary>
    public static readonly IReadOnlyList<string> CallColumns =
    [
        "call_id", "item_id", "title", "analysis_id", "started_at_utc", "purpose", "model", "requested_model", "prompt_version", "effort",
        "transport", "title_included", "images", "image_bytes", "image_pixels", "succeeded", "input_tokens", "cache_read_tokens",
        "cache_write_tokens", "output_tokens", "thinking_tokens", "context_window", "list_cost_usd", "duration_ms", "turns",
        "five_hour_utilization", "five_hour_resets_at_utc", "seven_day_utilization", "seven_day_resets_at_utc", "error",
    ];

    /// <summary>Builds the JSON record of an item.</summary>
    /// <param name="source">The source item.</param>
    /// <returns>The record.</returns>
    public static DatasetItemRecord Build(DatasetSourceItem source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var item = source.Item;
        var current = source.Analysis;
        var history = source.History.Where(a => current is null || a.Id != current.Id).OrderByDescending(a => a.CreatedAtUtc).ToList();
        var priority = current?.MetricsEvaluation is { } evaluation
            ? AiPriorityPolicy.Rank(item.TechnicalScore, evaluation)
            : AiPriorityPolicy.Rank(item.TechnicalScore, current?.MetricsScore, null, null);

        // A call belongs to the analysis named in its trace or, for older calls, to the analysis holding the verdict it produced.
        var analysisOfCall = history.Prepend(current).OfType<QualityAnalysis>()
            .SelectMany(a => a.AiVerdicts.Where(v => v.UsageRecordId is not null).Select(v => (Call: v.UsageRecordId!.Value.Value, Analysis: a.Id.Value)))
            .GroupBy(x => x.Call)
            .ToDictionary(g => g.Key, g => g.First().Analysis);

        return new DatasetItemRecord(
            DatasetItemRecord.CurrentSchema,
            item.Id.Value,
            source.LibraryName,
            source.LibraryKind,
            item.Kind,
            DisplayTitle(item),
            item.Title.Title,
            item.Title.Year,
            item.Episode,
            item.Title.CollectionName,
            item.RelativeFolder,
            new DatasetTechnical(
                TechnicalScoringPolicy.Version, item.TechnicalScore?.Value, item.ResolutionClass, item.FormatLabel, item.VideoCodec, item.Width,
                item.Height, item.OverallBitrate / 1000, item.BitsPerPixel, item.DurationSeconds, item.HdrFormat, item.TotalSizeBytes, item.Files.Count),
            item.Files.Select(f => new DatasetFile(f.RelativePath, f.PartNumber, f.SizeBytes, f.ProbeError, f.TechnicalProfile)).ToList(),
            current is null ? null : MapAnalysis(current, isCurrent: true),
            history.Select(a => MapAnalysis(a, isCurrent: false)).ToList(),
            source.Calls.Select(c => MapCall(c, analysisOfCall)).ToList(),
            new DatasetPriority(AiPriorityPolicy.Version, Math.Round(priority.Suspicion, 2), SignalNames(priority.Signals)),
            SeekStatus(current, history),
            item.UserVerdict);
    }

    /// <summary>Builds the <c>items.csv</c> row of a record.</summary>
    /// <param name="record">The record.</param>
    /// <returns>The CSV line.</returns>
    public static string ItemRow(DatasetItemRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var t = record.Technical;
        var analysis = record.Analysis;
        var m = analysis?.Metrics;
        var effective = analysis?.Verdicts.FirstOrDefault(v => v.IsEffective);
        var hasCalls = record.AiCalls.Count > 0;
        return Csv.Line(
            record.ItemId, record.Library, record.Kind, record.DisplayTitle, record.Year, record.Episode?.SeasonNumber, record.Episode?.EpisodeNumber,
            t.ResolutionClass, t.FormatLabel, t.Codec, t.Width, t.Height, t.BitrateKbps, t.BitsPerPixel,
            t.DurationSeconds is { } seconds ? seconds / 60.0 : null, t.HdrFormat, t.TotalSizeBytes / 1048576.0, t.Score, analysis?.MetricsScore,
            m?.BlockinessMean, m?.BlurMean, m?.LumaMinimumMean, m?.LumaMinimumLowest, m?.DynamicRangeMean, m?.SaturationMean,
            effective?.Score, effective?.SourceType, effective?.Confidence, effective?.Model, effective is null ? null : string.Join('|', effective.Flags),
            analysis?.Verdicts.Count, analysis?.FinalScore, analysis?.Tier, analysis?.IsProvisional, analysis?.IsCamSuspect,
            record.Priority.Suspicion, string.Join('|', record.Priority.Signals), record.UserVerdict?.Kind, record.AiCalls.Count,
            hasCalls ? record.AiCalls.Sum(c => c.Tokens.ContextTokens) : null,
            hasCalls ? record.AiCalls.Sum(c => c.Tokens.OutputTokens) : null,
            record.AiCalls.Any(c => c.ListCostUsd is not null) ? record.AiCalls.Sum(c => c.ListCostUsd ?? 0) : null,
            record.SeekStatus,
            analysis?.Frames.Count(f => f.Kind == FrameKind.Sampled && f.SeekMode == FrameSeekMode.Hybrid),
            analysis?.Rejections.Count,
            analysis?.Rejections.Count(r => r.Reason == FrameRejectionReason.DecodeArtefact),
            record.History.Count);
    }

    /// <summary>Builds the <c>frames.csv</c> rows of a record (current analysis and history).</summary>
    /// <param name="record">The record.</param>
    /// <returns>The CSV lines.</returns>
    public static IEnumerable<string> FrameRows(DatasetItemRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        foreach (var analysis in AllAnalyses(record))
        {
            foreach (var f in analysis.Frames)
            {
                yield return Csv.Line(
                    record.ItemId, record.DisplayTitle, analysis.AnalysisId, analysis.IsCurrent, f.Kind, f.Index, f.PartNumber, f.TimestampSeconds,
                    f.Width, f.Height, f.Tonemap, f.SeekMode, f.Metrics.LumaMinimum, f.Metrics.LumaAverage, f.Metrics.LumaMaximum,
                    f.Metrics.SaturationAverage, f.Metrics.Blur, f.Metrics.Blockiness, f.ImagePath);
            }
        }
    }

    /// <summary>Builds the <c>rejections.csv</c> rows of a record (current analysis and history).</summary>
    /// <param name="record">The record.</param>
    /// <returns>The CSV lines.</returns>
    public static IEnumerable<string> RejectionRows(DatasetItemRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        foreach (var analysis in AllAnalyses(record))
        {
            foreach (var r in analysis.Rejections)
            {
                yield return Csv.Line(
                    record.ItemId, record.DisplayTitle, analysis.AnalysisId, analysis.IsCurrent, r.Kind, r.Index, r.PartNumber, r.TimestampSeconds,
                    r.Reason, r.SeekMode, r.Metrics?.LumaAverage, r.Metrics?.SaturationAverage, r.Metrics?.Blockiness, r.Error);
            }
        }
    }

    /// <summary>Builds the <c>ai-calls.csv</c> rows of a record.</summary>
    /// <param name="record">The record.</param>
    /// <returns>The CSV lines.</returns>
    public static IEnumerable<string> CallRows(DatasetItemRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        foreach (var c in record.AiCalls)
        {
            var trace = c.Trace;
            yield return Csv.Line(
                c.CallId, record.ItemId, record.DisplayTitle, c.AnalysisId, c.StartedAtUtc, c.Purpose, c.Model, trace?.RequestedModel, c.PromptVersion,
                trace?.Effort, trace?.Transport, trace?.TitleIncluded, trace?.Images.Count, trace?.Images.Sum(i => i.Bytes),
                trace?.Images.Sum(i => (long)(i.Width ?? 0) * (i.Height ?? 0)), c.Succeeded, c.Tokens.InputTokens, c.Tokens.CacheReadTokens,
                c.Tokens.CacheWriteTokens, c.Tokens.OutputTokens, c.Tokens.ThinkingTokens, c.ContextWindow, c.ListCostUsd, c.DurationMs, c.Turns,
                c.FiveHourUtilization, c.FiveHourResetsAtUtc, c.SevenDayUtilization, c.SevenDayResetsAtUtc, c.ErrorMessage);
        }
    }

    private static IEnumerable<DatasetAnalysis> AllAnalyses(DatasetItemRecord record) =>
        record.Analysis is null ? record.History : record.History.Prepend(record.Analysis);

    private static DatasetAiCall MapCall(AiUsageRecord call, IReadOnlyDictionary<Guid, Guid> analysisOfCall) =>
        new(
            call.Id.Value,
            call.Trace?.AnalysisId ?? (analysisOfCall.TryGetValue(call.Id.Value, out var analysisId) ? analysisId : null),
            call.StartedAtUtc,
            call.Purpose,
            call.Model,
            call.PromptVersion,
            call.Succeeded,
            call.ErrorMessage,
            call.Tokens,
            call.ContextWindow,
            call.ListCostUsd,
            call.DurationMs,
            call.Turns,
            call.FiveHourAtStart?.Utilization,
            call.FiveHourAtStart?.ResetsAtUtc,
            call.SevenDayAtStart?.Utilization,
            call.SevenDayAtStart?.ResetsAtUtc,
            call.Trace);

    private static DatasetAnalysis MapAnalysis(QualityAnalysis analysis, bool isCurrent)
    {
        var effective = analysis.EffectiveVerdict;
        return new DatasetAnalysis(
            analysis.Id.Value, isCurrent, analysis.FrameRoll, analysis.Status, analysis.CreatedAtUtc, analysis.FailureReason,
            analysis.MetricsScore?.Value, analysis.MetricsEvaluation, analysis.ScoreBreakdown, analysis.FinalScore?.Value, analysis.Tier,
            analysis.IsProvisional, analysis.IsCamSuspect,
            analysis.Frames.OrderBy(f => f.Kind).ThenBy(f => f.Index)
                .Select(f => new DatasetFrame(
                    f.Kind, f.Index, f.PartNumber, f.Timestamp.TotalSeconds, f.Width, f.Height, f.TonemapMethod, f.SeekMode, f.Metrics,
                    f.ImagePath, f.AiImagePath))
                .ToList(),
            analysis.CaptureRejections,
            analysis.AiVerdicts.OrderBy(v => v.AssessedAtUtc)
                .Select(v => new DatasetVerdict(
                    v.ModelId, v.PromptVersion, v.IsSecondOpinion, ReferenceEquals(v, effective), v.Score.Value, v.SourceType, v.Confidence,
                    FlagNames(v.Flags), v.Reason, v.FrameNotes, v.AssessedAtUtc, v.UsageRecordId?.Value))
                .ToList());
    }

    private static string? SeekStatus(QualityAnalysis? current, IReadOnlyList<QualityAnalysis> history)
    {
        var all = history.Prepend(current).OfType<QualityAnalysis>().ToList();
        if (all.All(a => a.Frames.Count == 0 && a.CaptureRejections.Count == 0))
        {
            return null;
        }

        if (all.Any(a => a.Frames.Any(f => f.SeekMode == FrameSeekMode.Hybrid) ||
                         a.CaptureRejections.Any(r => r.Reason == FrameRejectionReason.DecodeArtefact || r.SeekMode == FrameSeekMode.Hybrid)))
        {
            return "Broken";
        }

        return current is not null && current.Frames.Any(f => f.SeekMode == FrameSeekMode.Unknown) ? "Unchecked" : "Ok";
    }

    private static string DisplayTitle(MediaItem item) =>
        item.Kind == MediaItemKind.Episode && item.Episode is { } episode
            ? $"{item.Title.Title} {episode.Code}{(episode.EpisodeTitle is null ? string.Empty : " - " + episode.EpisodeTitle)}"
            : item.Title.DisplayTitle;

    private static List<string> FlagNames(QualityFlags flags) =>
        Enum.GetValues<QualityFlags>().Where(f => f != QualityFlags.None && flags.HasFlag(f)).Select(f => f.ToString()).ToList();

    private static List<string> SignalNames(SuspicionSignals signals) =>
        Enum.GetValues<SuspicionSignals>().Where(s => s != SuspicionSignals.None && signals.HasFlag(s)).Select(s => s.ToString()).ToList();
}

/// <summary>Delimiter and number culture of a CSV file.</summary>
/// <param name="Delimiter">Field separator.</param>
/// <param name="Culture">Culture for numbers (dates are always ISO 8601 UTC).</param>
public sealed record CsvFormat(char Delimiter, CultureInfo Culture)
{
    /// <summary>Gets the machine-readable format: comma, <c>.</c> decimals (dataset export).</summary>
    public static CsvFormat Invariant { get; } = new(',', CultureInfo.InvariantCulture);

    /// <summary>
    /// Creates the format Excel expects on the user's PC: the culture's list separator (e.g. <c>;</c>) and decimal separator
    /// (e.g. <c>,</c>), so that a double-clicked file opens in columns with numbers (user-facing exports).
    /// </summary>
    /// <param name="culture">The culture.</param>
    /// <returns>The format.</returns>
    public static CsvFormat ForCulture(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        var separator = culture.TextInfo.ListSeparator;
        return new CsvFormat(string.IsNullOrEmpty(separator) ? ',' : separator[0], culture);
    }
}

/// <summary>Minimal RFC 4180 CSV formatting (invariant by default: comma separator, <c>.</c> decimals, UTC ISO times).</summary>
public static class Csv
{
    /// <summary>Formats one CSV line in the invariant format.</summary>
    /// <param name="values">The values (null = empty).</param>
    /// <returns>The line.</returns>
    public static string Line(params object?[] values) => Line(CsvFormat.Invariant, values);

    /// <summary>Formats one CSV line.</summary>
    /// <param name="format">Delimiter and number culture.</param>
    /// <param name="values">The values (null = empty).</param>
    /// <returns>The line.</returns>
    public static string Line(CsvFormat format, params object?[] values)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(values);
        var line = new StringBuilder();
        for (var i = 0; i < values.Length; i++)
        {
            if (i > 0)
            {
                line.Append(format.Delimiter);
            }

            line.Append(Field(values[i], format));
        }

        return line.ToString();
    }

    private static string Field(object? value, CsvFormat format)
    {
        var text = value switch
        {
            null => string.Empty,
            bool b => b ? "true" : "false",
            double d => d.ToString("0.####", format.Culture),
            DateTime dt => dt.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, format.Culture),
            _ => value.ToString() ?? string.Empty,
        };

        return text.IndexOfAny([format.Delimiter, '"', '\n', '\r']) >= 0 ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
    }
}
