using System.Globalization;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Application.Transcoding;

/// <summary>Preview of an encode for the settings view: plan, command lines, output path and estimate.</summary>
/// <param name="Source">The probed source.</param>
/// <param name="Plan">The plan.</param>
/// <param name="OutputPath">Where the encode would be written.</param>
/// <param name="Commands">The command lines (shown and copyable).</param>
/// <param name="Estimate">Size and time estimate.</param>
public sealed record TranscodePreview(TranscodeSource Source, TranscodePlan Plan, string OutputPath, IReadOnlyList<string> Commands, TranscodeEstimate Estimate);

/// <summary>Preview a source with settings.</summary>
/// <param name="Source">The source.</param>
/// <param name="Settings">Settings, or <see langword="null"/> for the defaults.</param>
/// <param name="Measurement">A test-segment measurement of these settings, if any.</param>
public sealed record PreviewTranscodeQuery(TranscodeSourceRef Source, TranscodeSettings? Settings, SegmentMeasurement? Measurement = null);

/// <summary>Builds the preview of an encode (nothing runs).</summary>
/// <param name="preparation">Shared preparation.</param>
/// <param name="transcoder">Encoder (command lines).</param>
/// <param name="settings">Settings (time budget).</param>
/// <param name="dataFolder">Data folder.</param>
public sealed class PreviewTranscodeHandler(TranscodePreparation preparation, ITranscoder transcoder, ISettingsStore settings, IDataFolder dataFolder)
{
    /// <summary>Builds the preview.</summary>
    /// <param name="query">The query.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The preview, or why the encode cannot run.</returns>
    public async Task<Result<TranscodePreview>> HandleAsync(PreviewTranscodeQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var prepared = await preparation.PrepareAsync(query.Source, query.Settings, cancellationToken).ConfigureAwait(false);
        if (prepared.IsFailure)
        {
            return Result.Failure<TranscodePreview>(prepared.Error!);
        }

        var targets = TranscodeTargetsFactory.Create(dataFolder, prepared.Value.OutputPath, "preview");
        var budget = settings.Current.Encode?.TimeBudget ?? SpeedPolicy.DefaultBudget;
        return Result.Success(new TranscodePreview(
            prepared.Value.Source,
            prepared.Value.Plan,
            prepared.Value.OutputPath,
            transcoder.Describe(prepared.Value.Plan, targets),
            EstimatePolicy.Estimate(prepared.Value.Plan, budget, query.Measurement)));
    }
}

/// <summary>Where an encode writes: the partial output next to the final one, a work folder and a log in the data folder.</summary>
public static class TranscodeTargetsFactory
{
    /// <summary>Creates the targets of an encode.</summary>
    /// <param name="dataFolder">Data folder.</param>
    /// <param name="outputPath">Final output path.</param>
    /// <param name="key">Unique key (entry id).</param>
    /// <param name="existingLogPath">The entry's log of an earlier attempt — a continued encode appends to it.</param>
    /// <returns>The targets.</returns>
    public static TranscodeTargets Create(IDataFolder dataFolder, string outputPath, string key, string? existingLogPath = null)
    {
        ArgumentNullException.ThrowIfNull(dataFolder);
        return new TranscodeTargets(
            outputPath,
            OutputNamingPolicy.PartialPath(outputPath),
            WorkFolder(dataFolder, key),
            existingLogPath ?? Path.Combine(dataFolder.LogsRoot, "encodes", $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{key}.log"));
    }

    /// <summary>Gets the work folder of an entry (temporary files and the kept parts).</summary>
    /// <param name="dataFolder">Data folder.</param>
    /// <param name="key">Entry key.</param>
    /// <returns>The folder.</returns>
    public static string WorkFolder(IDataFolder dataFolder, string key)
    {
        ArgumentNullException.ThrowIfNull(dataFolder);
        return Path.Combine(dataFolder.TempRoot, "encode", key);
    }
}

/// <summary>The queue and the recent history.</summary>
/// <param name="Open">Waiting, running and paused entries in queue order.</param>
/// <param name="Recent">Finished entries, newest first.</param>
/// <param name="Kept">What is kept of interrupted encodes in parts (waiting and failed entries), by entry.</param>
public sealed record TranscodeQueueView(IReadOnlyList<TranscodeEntry> Open, IReadOnlyList<TranscodeEntry> Recent, IReadOnlyDictionary<TranscodeEntryId, TranscodeResumeState> Kept);

/// <summary>Reads the queue and the recent history.</summary>
/// <param name="entries">Queue repository.</param>
/// <param name="transcoder">Encoder (kept parts).</param>
/// <param name="dataFolder">Data folder.</param>
public sealed class GetTranscodeQueueHandler(ITranscodeEntryRepository entries, ITranscoder transcoder, IDataFolder dataFolder)
{
    /// <summary>Number of finished entries shown under the queue.</summary>
    public const int RecentCount = 50;

    /// <summary>Reads the queue.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The queue.</returns>
    public async Task<TranscodeQueueView> HandleAsync(CancellationToken cancellationToken)
    {
        var open = await entries.GetOpenAsync(cancellationToken).ConfigureAwait(false);
        var recent = await entries.GetFinishedAsync(null, RecentCount, cancellationToken).ConfigureAwait(false);
        var kept = new Dictionary<TranscodeEntryId, TranscodeResumeState>();
        foreach (var entry in open.Concat(recent.Where(entry => entry.State == TranscodeState.Failed)))
        {
            if (transcoder.GetResumeState(TranscodeTargetsFactory.WorkFolder(dataFolder, entry.Id.ToString())) is { } state)
            {
                kept[entry.Id] = state;
            }
        }

        return new TranscodeQueueView(open, recent, kept);
    }
}

/// <summary>Reads the encode history of one catalogue item (shown in the item detail).</summary>
/// <param name="entries">Queue repository.</param>
public sealed class GetTranscodeHistoryHandler(ITranscodeEntryRepository entries)
{
    /// <summary>Reads the history.</summary>
    /// <param name="itemId">The item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Finished entries, newest first.</returns>
    public Task<IReadOnlyList<TranscodeEntry>> HandleAsync(MediaItemId itemId, CancellationToken cancellationToken) =>
        entries.GetFinishedAsync(itemId, 100, cancellationToken);
}

/// <summary>A catalogue file worth re-encoding.</summary>
/// <param name="ItemId">The item.</param>
/// <param name="Title">Display title.</param>
/// <param name="LibraryName">Library.</param>
/// <param name="Path">Absolute path.</param>
/// <param name="SizeBytes">File size.</param>
/// <param name="FormatLabel">Video badge (e.g. <c>1080p</c>, <c>2160p HDR10</c>).</param>
/// <param name="VideoCodec">Video codec.</param>
/// <param name="AudioSummary">Audio codecs.</param>
/// <param name="Estimate">Expected outcome.</param>
/// <param name="EncodedBefore">Whether the history already has a finished encode of this item.</param>
/// <param name="Year">The film's year (a show's for an episode), for sorting.</param>
/// <param name="Resolution">Resolution class of the file.</param>
/// <param name="Hdr">Dynamic range of the file.</param>
/// <param name="InQueue">Whether the item waits or runs in the encode queue.</param>
/// <param name="Show">The show of an episode (its title as displayed), or <see langword="null"/> for a film.</param>
/// <param name="Season">The season of an episode, when recognised.</param>
public sealed record TranscodeCandidate(
    MediaItemId ItemId,
    string Title,
    string LibraryName,
    string Path,
    long SizeBytes,
    string FormatLabel,
    string VideoCodec,
    string AudioSummary,
    CandidateEstimate Estimate,
    bool EncodedBefore,
    int? Year = null,
    ResolutionClass Resolution = ResolutionClass.Fhd1080,
    HdrFormat Hdr = HdrFormat.Sdr,
    bool InQueue = false,
    string? Show = null,
    int? Season = null);

/// <summary>
/// One row of the candidate list: a film (or a lone episode), or the listed episodes of one season of a show together — a season is
/// queued or left out as one row instead of a dozen rows of 0.2 GB each.
/// </summary>
/// <param name="Key">The row's identity (library, show and season; a file's path otherwise) — keeps its tick through a refill.</param>
/// <param name="Title">The film's or episode's title; for a season the show and the season (<c>Show S03</c>) — the title order.</param>
/// <param name="Files">The files of the row, episodes in their order.</param>
public sealed record CandidateGroup(string Key, string Title, IReadOnlyList<TranscodeCandidate> Files)
{
    /// <summary>Gets whether the row holds the episodes of a season (two or more).</summary>
    public bool IsSeason => Files.Count > 1;

    /// <summary>Gets the show of a season or an episode.</summary>
    public string? Show => Files[0].Show;

    /// <summary>Gets the season.</summary>
    public int? Season => Files[0].Season;

    /// <summary>Gets the files' size together.</summary>
    public long SizeBytes => Files.Sum(file => file.SizeBytes);

    /// <summary>Gets the expected size of the encodes together.</summary>
    public long ExpectedBytes => Files.Sum(file => file.Estimate.ExpectedBytes);

    /// <summary>Gets the expected saving together.</summary>
    public long SavingBytes => Files.Sum(file => file.Estimate.ExpectedSavingBytes);

    /// <summary>Gets the expected saving as a share of the size (%).</summary>
    public double SavingPercent => SizeBytes > 0 ? 100.0 * SavingBytes / SizeBytes : 0;

    /// <summary>Gets the year (a show's for episodes), for the order.</summary>
    public int? Year => Files[0].Year;
}

/// <summary>
/// Filters and orders the candidate list: the resolutions listed (SD and below count as SD), HDR / Dolby Vision files,
/// already efficient files (HEVC / AV1 / VP9); then by size, expected saving, title or year, ties by title. Pure.
/// </summary>
public static class CandidateList
{
    /// <summary>Applies the user's choice.</summary>
    /// <param name="candidates">Every candidate.</param>
    /// <param name="settings">The choice.</param>
    /// <param name="requiredSavingPercent">Settings → Encode → <em>Required saving</em>: a smaller expected saving is left out unless
    /// <see cref="CandidateListSettings.IncludeSmallSaving"/>.</param>
    /// <returns>The listed candidates in order.</returns>
    public static IReadOnlyList<TranscodeCandidate> Apply(IEnumerable<TranscodeCandidate> candidates, CandidateListSettings settings, double requiredSavingPercent = 0)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(settings);
        var resolutions = settings.Resolutions.Select(Group).ToHashSet();
        var listed = candidates.Where(candidate =>
            resolutions.Contains(Group(candidate.Resolution)) &&
            (settings.IncludeHdr || candidate.Hdr == HdrFormat.Sdr) &&
            (settings.IncludeEfficient || candidate.Estimate.Kind != CandidateKind.AlreadyEfficient) &&
            (settings.IncludeSmallSaving || !SavesTooLittle(candidate, requiredSavingPercent)));
        var ordered = settings.Sort switch
        {
            CandidateSort.Saving => Order(listed, candidate => candidate.Estimate.ExpectedSavingBytes, settings.Descending),
            CandidateSort.Title => Order(listed, candidate => candidate.Title, settings.Descending, StringComparer.CurrentCultureIgnoreCase),
            CandidateSort.Year => Order(listed, candidate => candidate.Year ?? (settings.Descending ? int.MinValue : int.MaxValue), settings.Descending),
            _ => Order(listed, candidate => candidate.SizeBytes, settings.Descending),
        };
        return [.. ordered.ThenBy(candidate => candidate.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(candidate => candidate.Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Puts the listed episodes of one season of a show into one row (two or more; a lone episode stays a row of its own) and orders
    /// the rows as the choice says, by the rows' totals: size, expected saving, title (a season by its show and number) or year.
    /// </summary>
    /// <param name="listed">The listed candidates (<see cref="Apply"/>).</param>
    /// <param name="settings">The choice.</param>
    /// <returns>The rows in order.</returns>
    public static IReadOnlyList<CandidateGroup> Group(IEnumerable<TranscodeCandidate> listed, CandidateListSettings settings)
    {
        ArgumentNullException.ThrowIfNull(listed);
        ArgumentNullException.ThrowIfNull(settings);
        var rows = listed
            .GroupBy(candidate => candidate.Show is { } show && candidate.Season is { } season
                ? string.Create(CultureInfo.InvariantCulture, $"season|{candidate.LibraryName}|{show}|{season}")
                : $"file|{candidate.Path}", StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var files = group.OrderBy(file => file.Title, StringComparer.OrdinalIgnoreCase).ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToList();
                var title = files.Count > 1 ? string.Create(CultureInfo.InvariantCulture, $"{files[0].Show} S{files[0].Season:00}") : files[0].Title;
                return new CandidateGroup(files.Count > 1 ? group.Key : $"file|{files[0].Path}", title, files);
            })
            .ToList();
        var ordered = settings.Sort switch
        {
            CandidateSort.Saving => OrderRows(rows, row => row.SavingBytes, settings.Descending),
            CandidateSort.Title => OrderRows(rows, row => row.Title, settings.Descending, StringComparer.CurrentCultureIgnoreCase),
            CandidateSort.Year => OrderRows(rows, row => row.Year ?? (settings.Descending ? int.MinValue : int.MaxValue), settings.Descending),
            _ => OrderRows(rows, row => row.SizeBytes, settings.Descending),
        };
        return [.. ordered.ThenBy(row => row.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(row => row.Key, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Whether a candidate's expected saving is below the required saving.</summary>
    /// <param name="candidate">The candidate.</param>
    /// <param name="requiredSavingPercent">Settings → Encode → <em>Required saving</em> (%).</param>
    /// <returns><see langword="true"/> when it saves less.</returns>
    public static bool SavesTooLittle(TranscodeCandidate candidate, double requiredSavingPercent)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        return candidate.Estimate.SavingPercent(candidate.SizeBytes) < requiredSavingPercent;
    }

    /// <summary>SD and below are one choice.</summary>
    /// <param name="resolution">The resolution.</param>
    /// <returns>The group.</returns>
    public static ResolutionClass Group(ResolutionClass resolution) => resolution == ResolutionClass.SubSd ? ResolutionClass.Sd : resolution;

    private static IOrderedEnumerable<TranscodeCandidate> Order<TKey>(IEnumerable<TranscodeCandidate> candidates, Func<TranscodeCandidate, TKey> key, bool descending, IComparer<TKey>? comparer = null) =>
        descending ? candidates.OrderByDescending(key, comparer) : candidates.OrderBy(key, comparer);

    private static IOrderedEnumerable<CandidateGroup> OrderRows<TKey>(IEnumerable<CandidateGroup> rows, Func<CandidateGroup, TKey> key, bool descending, IComparer<TKey>? comparer = null) =>
        descending ? rows.OrderByDescending(key, comparer) : rows.OrderBy(key, comparer);
}

/// <summary>
/// Lists catalogue files with the expected saving; hidden kinds (already HEVC / AV1, SD) only on request. A file left out of encoding (exactly
/// that file — <see cref="EncodeExclusion.AppliesTo"/>) is never listed.
/// </summary>
/// <param name="libraries">Libraries.</param>
/// <param name="items">Items.</param>
/// <param name="entries">Queue repository (history).</param>
/// <param name="exclusions">The films left out of encoding.</param>
public sealed class GetTranscodeCandidatesHandler(ILibraryRepository libraries, IMediaItemRepository items, ITranscodeEntryRepository entries, IEncodeExclusionRepository exclusions)
{
    /// <summary>Lists the candidates, largest expected saving first.</summary>
    /// <param name="includeHidden">Include already efficient and SD files.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The candidates.</returns>
    public async Task<IReadOnlyList<TranscodeCandidate>> HandleAsync(bool includeHidden, CancellationToken cancellationToken)
    {
        var history = (await entries.GetFinishedAsync(null, 100_000, cancellationToken).ConfigureAwait(false))
            .Where(entry => entry.State is TranscodeState.Completed or TranscodeState.CompletedWithWarnings && entry.MediaItemId is not null)
            .Select(entry => entry.MediaItemId!.Value)
            .ToHashSet();
        var queued = (await entries.GetOpenAsync(cancellationToken).ConfigureAwait(false))
            .Where(entry => entry.MediaItemId is not null).Select(entry => entry.MediaItemId!.Value).ToHashSet();
        var excluded = (await exclusions.GetAllAsync(cancellationToken).ConfigureAwait(false)).ToLookup(exclusion => exclusion.Path, StringComparer.OrdinalIgnoreCase);
        var result = new List<TranscodeCandidate>();
        foreach (var library in await libraries.GetAllAsync(cancellationToken).ConfigureAwait(false))
        {
            foreach (var item in await items.GetByLibraryAsync(library.Id, cancellationToken).ConfigureAwait(false))
            {
                if (item.Presence != ItemPresence.Present)
                {
                    continue;
                }

                foreach (var file in item.Files)
                {
                    if (file.TechnicalProfile is not { } profile)
                    {
                        continue;
                    }

                    var estimate = CandidatePolicy.Evaluate(profile, file.SizeBytes);
                    if (!includeHidden && estimate.Kind != CandidateKind.Candidate)
                    {
                        continue;
                    }

                    var path = library.ToAbsolutePath(file.RelativePath);
                    if (excluded[path].Any(exclusion => exclusion.AppliesTo(path, file.SizeBytes)))
                    {
                        continue;
                    }

                    var title = item.Episode is { } episode ? $"{item.Title.DisplayTitle} {episode.Code}" : item.Title.DisplayTitle;
                    result.Add(new TranscodeCandidate(item.Id, title, library.Name, path, file.SizeBytes,
                        profile.FormatLabel, profile.Video.Codec, string.Join(", ", profile.AudioStreams.Select(a => $"{a.Codec} {a.Channels}ch")),
                        estimate, history.Contains(item.Id), item.Episode?.ShowYear ?? item.Title.Year, profile.ResolutionClass, profile.Video.HdrFormat,
                        queued.Contains(item.Id), item.Episode is null ? null : item.Title.DisplayTitle, item.Episode?.SeasonNumber));
                }
            }
        }

        return [.. result.OrderByDescending(candidate => candidate.Estimate.ExpectedSavingBytes)];
    }
}

/// <summary>Encode a test segment of a source with settings.</summary>
/// <param name="Source">The source.</param>
/// <param name="Settings">The settings to try.</param>
/// <param name="Start">Segment start.</param>
/// <param name="Length">Segment length.</param>
/// <param name="Number">Try number.</param>
/// <param name="Key">Folder key (the queue entry id), so the cut is shared by the tries of one entry.</param>
public sealed record RunTestSegmentCommand(TranscodeSourceRef Source, TranscodeSettings Settings, TimeSpan Start, TimeSpan Length, int Number, string Key);

/// <summary>A finished try with the projection onto the whole film.</summary>
/// <param name="Try">The try.</param>
/// <param name="Estimate">The estimate of the whole film from this measurement.</param>
public sealed record TestSegmentResult(SegmentTry Try, TranscodeEstimate Estimate);

/// <summary>Encodes a test segment and projects its size and speed onto the whole film.</summary>
/// <param name="preparation">Shared preparation.</param>
/// <param name="segments">Segment encoder.</param>
/// <param name="settings">Settings (time budget).</param>
/// <param name="dataFolder">Data folder.</param>
public sealed class RunTestSegmentHandler(TranscodePreparation preparation, ISegmentEncoder segments, ISettingsStore settings, IDataFolder dataFolder)
{
    /// <summary>Gets the folder of an entry's test segments.</summary>
    /// <param name="dataFolder">Data folder.</param>
    /// <param name="key">Entry key.</param>
    /// <returns>The folder.</returns>
    public static string SegmentFolder(IDataFolder dataFolder, string key)
    {
        ArgumentNullException.ThrowIfNull(dataFolder);
        return Path.Combine(dataFolder.TempRoot, "segments", key);
    }

    /// <summary>Runs the try.</summary>
    /// <param name="command">The try.</param>
    /// <param name="progress">Progress receiver.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result, or why it failed.</returns>
    public async Task<Result<TestSegmentResult>> HandleAsync(RunTestSegmentCommand command, IProgress<TranscodeProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var prepared = await preparation.PrepareAsync(command.Source, command.Settings, cancellationToken).ConfigureAwait(false);
        if (prepared.IsFailure)
        {
            return Result.Failure<TestSegmentResult>(prepared.Error!);
        }

        var plan = prepared.Value.Plan;
        var segment = await segments.EncodeAsync(plan, new SegmentRequest(command.Start, command.Length, SegmentFolder(dataFolder, command.Key)), command.Number, progress, cancellationToken)
            .ConfigureAwait(false);
        if (segment.IsFailure)
        {
            return Result.Failure<TestSegmentResult>(segment.Error!);
        }

        var budget = settings.Current.Encode?.TimeBudget ?? SpeedPolicy.DefaultBudget;
        return Result.Success(new TestSegmentResult(segment.Value, EstimatePolicy.Estimate(plan, budget, segment.Value.Measurement)));
    }
}

/// <summary>Extracts the same frame of a try's original and encoded segment for the compare view.</summary>
/// <param name="segments">Segment encoder.</param>
public sealed class GetCompareFramesHandler(ISegmentEncoder segments)
{
    /// <summary>Extracts the frame.</summary>
    /// <param name="segmentTry">The try.</param>
    /// <param name="frameIndex">0-based frame in the segment.</param>
    /// <param name="withDifference">Also build the difference image.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The images, or why not.</returns>
    public Task<Result<CompareFrames>> HandleAsync(SegmentTry segmentTry, int frameIndex, bool withDifference, CancellationToken cancellationToken) =>
        segments.ExtractFramesAsync(segmentTry, frameIndex, withDifference, cancellationToken);
}

/// <summary>
/// Opens a finished encode for comparison with its original: both files must still exist; both
/// are probed (frame rate, start times, HDR) so that the same frame can be taken from each. Nothing is written except the frames.
/// </summary>
/// <param name="entries">Queue entries and history.</param>
/// <param name="probe">Source probe (reads both files).</param>
/// <param name="dataFolder">Data folder.</param>
public sealed class OpenFilmCompareHandler(ITranscodeEntryRepository entries, ITranscodeSourceProbe probe, IDataFolder dataFolder)
{
    /// <summary>Gets the folder of an entry's compare frames.</summary>
    /// <param name="dataFolder">Data folder.</param>
    /// <param name="key">Entry key.</param>
    /// <returns>The folder.</returns>
    public static string CompareFolder(IDataFolder dataFolder, string key)
    {
        ArgumentNullException.ThrowIfNull(dataFolder);
        return Path.Combine(dataFolder.TempRoot, "compare", key);
    }

    /// <summary>Opens the compare.</summary>
    /// <param name="id">The finished entry.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The compare, or why it cannot be opened.</returns>
    public async Task<Result<FilmCompare>> HandleAsync(TranscodeEntryId id, CancellationToken cancellationToken)
    {
        var entry = await entries.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            return Fail("Transcode.NotFound", "The entry no longer exists.");
        }

        if (entry.State is not (TranscodeState.Completed or TranscodeState.CompletedWithWarnings))
        {
            return Fail("Transcode.NotFinished", "Only a finished encode can be compared with its original.");
        }

        if (!File.Exists(entry.SourcePath))
        {
            return Fail("Transcode.SourceMissing", $"The original is no longer there: {entry.SourcePath}");
        }

        if (!File.Exists(entry.OutputPath))
        {
            return Fail("Transcode.OutputMissing", $"The encode is no longer there: {entry.OutputPath}");
        }

        var reference = await probe.ProbeAsync(entry.SourcePath, cancellationToken).ConfigureAwait(false);
        if (reference.IsFailure)
        {
            return Result.Failure<FilmCompare>(reference.Error!);
        }

        var encoded = await probe.ProbeAsync(entry.OutputPath, cancellationToken).ConfigureAwait(false);
        if (encoded.IsFailure)
        {
            return Result.Failure<FilmCompare>(encoded.Error!);
        }

        var source = reference.Value;
        var frameRate = source.Timing is { FramesPerSecond: > 0 } timing ? timing.FramesPerSecond : source.Video.FrameRate;
        var frames = PartPolicy.EstimateFrames(source) ?? PartPolicy.EstimateFrames(encoded.Value) ?? (long)Math.Round(source.Duration.TotalSeconds * frameRate);
        return Result.Success(new FilmCompare(entry.Title, entry.SourcePath, entry.OutputPath, source.Timing, encoded.Value.Timing, frameRate,
            Math.Max(1, frames), source.Video.IsHdr, encoded.Value.Video.IsHdr, CompareFolder(dataFolder, id.ToString())));
    }

    private static Result<FilmCompare> Fail(string code, string message) => Result.Failure<FilmCompare>(new Error(code, message));
}

/// <summary>Extracts the same frame of a finished encode and its original for the compare view.</summary>
/// <param name="segments">Frame extractor.</param>
public sealed class GetFilmCompareFramesHandler(ISegmentEncoder segments)
{
    /// <summary>Extracts the frame.</summary>
    /// <param name="film">The opened compare.</param>
    /// <param name="frameIndex">0-based frame of the film.</param>
    /// <param name="withDifference">Also build the difference image.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The images, or why not.</returns>
    public Task<Result<CompareFrames>> HandleAsync(FilmCompare film, long frameIndex, bool withDifference, CancellationToken cancellationToken) =>
        segments.ExtractFilmFramesAsync(film, frameIndex, withDifference, cancellationToken);
}

/// <summary>Run <em>Analyse &amp; suggest</em> for a source.</summary>
/// <param name="Source">The source.</param>
/// <param name="Settings">The current settings (encoder, preset, audio …); only the quality value is searched.</param>
/// <param name="Thorough">6 samples of 20 s instead of 4 of 10 s.</param>
/// <param name="VmafTarget">VMAF target (default 95).</param>
/// <param name="Key">Folder key (the queue entry id).</param>
/// <param name="CompareSpeeds">After the search, also measure the found CRF at the next faster and slower preset (x265 and AV1).</param>
/// <param name="Tuning">What the finished encodes taught (the aim per encoder, the learned balanced threshold), or <see langword="null"/>.</param>
/// <param name="Start">
/// Where the search starts — a GoPro clip at the median of the answers of its trip (the first step is then
/// <see cref="GoProPolicy.FirstStepFromTrip"/>), or <see langword="null"/> for the settings' quality.
/// </param>
public sealed record AnalyseAndSuggestCommand(
    TranscodeSourceRef Source,
    TranscodeSettings Settings,
    bool Thorough,
    double VmafTarget,
    string Key,
    bool CompareSpeeds = false,
    SuggestionTuning? Tuning = null,
    SuggestPoint? Start = null);

/// <summary>Progress of <em>Analyse &amp; suggest</em>.</summary>
/// <param name="Crf">CRF being measured.</param>
/// <param name="Preset">Preset being measured.</param>
/// <param name="Probe">Number of the current probe (1-based).</param>
/// <param name="ProbesLikely">Probes the analysis likely needs in total (search + speed comparisons).</param>
/// <param name="ProbesAtMost">Probes it needs at most.</param>
/// <param name="Sample">Current sample (1-based).</param>
/// <param name="Samples">Samples per probe.</param>
/// <param name="HighestPassing">Highest CRF that reached the target so far.</param>
/// <param name="LowestFailing">Lowest CRF that missed the target so far.</param>
/// <param name="Elapsed">Time since the start.</param>
/// <param name="Remaining">Likely remaining time, once one sample was measured.</param>
/// <param name="RemainingAtMost">Remaining time in the worst case.</param>
/// <param name="Finished">The probe that just finished, if any.</param>
/// <param name="IsSpeedComparison">Whether the speed comparisons run (the search is done).</param>
/// <param name="Encoder">The encoder being measured.</param>
/// <param name="SamplesRunning">Samples running now (several at once — <see cref="Sample"/> is the first of them).</param>
public sealed record SuggestProgress(
    double Crf,
    X265Preset Preset,
    int Probe,
    int ProbesLikely,
    int ProbesAtMost,
    int Sample,
    int Samples,
    double? HighestPassing,
    double? LowestFailing,
    TimeSpan Elapsed,
    TimeSpan? Remaining,
    TimeSpan? RemainingAtMost,
    SuggestProbe? Finished,
    bool IsSpeedComparison,
    VideoEncoder Encoder = VideoEncoder.X265,
    int SamplesRunning = 1)
{
    /// <summary>Gets the last sample running now.</summary>
    public int LastSample => Math.Min(Samples, Sample + Math.Max(1, SamplesRunning) - 1);
}

/// <summary>
/// <em>Analyse &amp; suggest</em> — the measuring part: samples spread over the film are encoded with the current
/// settings at the CRFs the bisection asks for, until the highest CRF that still reaches the VMAF target is found — within the size
/// limit (the source less the saving the user asks for, Settings → Encode): the file only grows as the CRF falls, so no CRF below
/// one that makes the film too big is tried, and when the target is out of reach the best quality that still fits is suggested.
/// With several encoders (Settings → Encode → <em>Encoders to try</em>) each one's search runs on
/// the same samples in its own CRF range and the smaller file at the target wins. Nothing is applied: the user decides.
/// The samples of one CRF run at once by the rule of the parts of an encode (Settings → Encode <i>Parts of a film at once</i>; the
/// app decides on the share of the processor the first sample used alone), one after the other while a film is being encoded; every
/// measured sample is kept with the film, so a stopped analysis continues where it stopped.
/// The rules of the suggestion: a CRF reaches the target only when its mean reaches the target plus the
/// encoder's aim from the verified encodes and its weakest sample the floor (<see cref="SuggestRules"/>); each encoder's smallest file at
/// the target then moves to a better CRF while the quality pays for the size, up to the ceiling in the film (<see cref="BalancePolicy"/>,
/// at most two more probes each), and the encoder whose balanced point gives the film the most quality for its size is suggested.
/// The user may stop it and keep what it measured: no further probe is measured — the one running stops — and the
/// suggestion is made by the same rules from the probes measured until then (<see cref="TranscodeSuggestion.Stopped"/>).
/// </summary>
/// <param name="preparation">Shared preparation.</param>
/// <param name="segments">Segment encoder.</param>
/// <param name="samples">The measured samples of each film.</param>
/// <param name="settings">Settings (time budget, parts at once).</param>
/// <param name="dataFolder">Data folder.</param>
/// <param name="coordinator">Whether a film is being encoded meanwhile.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class AnalyseAndSuggestHandler(
    TranscodePreparation preparation,
    ISegmentEncoder segments,
    ISuggestSampleStore samples,
    ISettingsStore settings,
    IDataFolder dataFolder,
    TranscodeWorkCoordinator coordinator,
    IClock clock,
    ILogger<AnalyseAndSuggestHandler> logger)
{
    /// <summary>The refusal of a probe once the user stopped the analysis and kept what it measured.</summary>
    private static readonly Error StoppedByOwner = new("Transcode.SuggestStopped", "The analysis was stopped.");

    /// <summary>Runs the analysis.</summary>
    /// <param name="command">What to analyse.</param>
    /// <param name="progress">Progress for the user (after every sample).</param>
    /// <param name="cancellationToken">Cancellation token (nothing is kept).</param>
    /// <param name="finish">
    /// Stops the analysis and keeps what it measured: the probe running stops, no other is measured, and the suggestion is made from the
    /// probes measured until then — <see cref="OperationCanceledException"/> when none was.
    /// </param>
    /// <returns>The suggestion, or why there is none.</returns>
    public async Task<Result<TranscodeSuggestion>> HandleAsync(AnalyseAndSuggestCommand command, IProgress<SuggestProgress>? progress, CancellationToken cancellationToken,
        CancellationToken finish = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var started = clock.UtcNow;
        var baseSettings = command.Settings with
        {
            RateControl = command.Settings.RateControl == RateControlMode.CappedCrf ? RateControlMode.CappedCrf : RateControlMode.Crf,
            TargetSizeBytes = null,
            VideoBitrateKbps = null,
            CopyVideo = false,
        };
        var prepared = await preparation.PrepareAsync(command.Source, baseSettings, cancellationToken).ConfigureAwait(false);
        if (prepared.IsFailure)
        {
            return Result.Failure<TranscodeSuggestion>(prepared.Error!);
        }

        var source = prepared.Value.Source;

        // A GoPro clip: its own encoders, CRF ranges and saving; a short clip is measured whole — the film is the sample.
        var encode = settings.Current.Encode;
        var goPro = source.Kind == EncodeSourceKind.GoPro ? encode?.GoPro ?? new GoProEncodeSettings() : null;
        var sampleCount = command.Thorough ? 6 : 4;
        var sampleLength = TimeSpan.FromSeconds(command.Thorough ? 20 : 10);
        var whole = goPro is not null && GoProPolicy.MeasuresWhole(source.Duration, sampleLength * sampleCount);
        var length = whole ? source.Duration : sampleLength;
        IReadOnlyList<TimeSpan> starts = whole ? [TimeSpan.Zero] : CrfSearchPolicy.SampleStarts(source.Duration, sampleCount, length);
        var target = command.VmafTarget is > 50 and <= 100 ? command.VmafTarget : QualityPolicy.DefaultVmafTarget;
        var budget = encode?.TimeBudget ?? SpeedPolicy.DefaultBudget;
        var encoders = SuggestionPolicy.EncodersToTry(baseSettings.Encoder, goPro?.SuggestEncoders ?? encode?.SuggestEncoders ?? SuggestEncoders.Both);
        var comparisons = command.CompareSpeeds && !encoders.Contains(VideoEncoder.QuickSync) ? NeighbourPresets(baseSettings.Preset) : [];
        var folder = Path.Combine(RunTestSegmentHandler.SegmentFolder(dataFolder, command.Key), "suggest");
        var limit = SuggestionPolicy.SizeLimit(source.SizeBytes, goPro?.RequiredSavingPercent ?? encode?.RequiredSavingPercent ?? SuggestionPolicy.DefaultRequiredSavingPercent);
        var kept = await samples.LoadAsync(folder, cancellationToken).ConfigureAwait(false);
        var context = new SearchContext(segments, samples, coordinator, clock, logger, () => encode?.PartsAtOnce ?? 0, prepared.Value.Plan.Source.Video.Height,
            source.Path, folder, kept);
        var rules = (command.Tuning ?? SuggestionTuning.None).RulesFor(target, encode, whole);
        if (goPro is not null)
        {
            logger.LogInformation("Analyse & suggest of {Source}: a GoPro clip — {Measure}, GoPro CRF ranges, starts at {Start}",
                source.Path, whole ? $"measured whole ({source.Duration.TotalSeconds:0.0} s, no aim)" : "samples spread over the clip",
                command.Start is { } hint
                    ? $"{QualityPolicy.EncoderName(hint.Encoder)} CRF {hint.Crf:0.#} (the median of the trip's answers), first step {GoProPolicy.FirstStepFromTrip:0}"
                    : "the GoPro settings' CRF");
        }
        var search = new Search(context, rules, starts, length, target, budget, limit, comparisons.Count, rules.Choice == SuggestChoice.Smallest ? 1 : encoders.Count, started,
            progress, finish);
        logger.LogInformation("Analyse & suggest of {Source}: {Samples} samples of {Length:0} s per CRF, {AtOnce}; {Kept} sample(s) measured earlier are kept",
            source.Path, starts.Count, length.TotalSeconds, (settings.Current.Encode?.PartsAtOnce ?? 0) switch
            {
                0 => "samples at once decided on the share of the processor the first one uses",
                1 => "one sample after the other",
                var chosen => $"{Math.Min(chosen, PartPolicy.MostPartsAtOnceSetting)} samples at once",
            }, kept.Count);
        logger.LogInformation("Analyse & suggest of {Source}: target {Target:0.#}, aims {Aims}, weakest sample {Floor}, {Balance}, suggests {Choice}",
            source.Path, target, rules.Aims is { Count: > 0 } aims ? string.Join(", ", aims.Select(aim => $"{QualityPolicy.EncoderName(aim.Encoder)} {target + aim.Offset:0.0#} ({aim.Encodes} verified encodes)")) : "at the target",
            rules.HasFloor ? $"≥ {rules.Floor:0.#}" : "not checked",
            rules.Balances ? $"balanced at ≥ {rules.PerDoubling:0.0#} VMAF per doubling of the file{(rules.LearnedFrom > 0 ? $" (learned from {rules.LearnedFrom} choices)" : string.Empty)} up to {rules.Ceiling:0.#}" : "no balancing",
            rules.Choice);

        await search.ReadReferencesAsync(prepared.Value.Plan, cancellationToken).ConfigureAwait(false);
        var results = new List<SuggestProbe>();
        var searches = new List<EncoderSearch>();

        // Set once a probe was refused because the user stopped the analysis: what was measured until then makes the suggestion.
        var stopped = false;
        for (var i = 0; i < encoders.Count && !stopped; i++)
        {
            var encoder = encoders[i];
            var encoderSettings = baseSettings with { Encoder = encoder, Quality = QualityPolicy.Convert(baseSettings.Quality, baseSettings.Encoder, encoder) };
            var plan = encoder == baseSettings.Encoder ? Result.Success(prepared.Value.Plan) : await preparation.ReplanAsync(source, encoderSettings, cancellationToken).ConfigureAwait(false);
            if (plan.IsFailure)
            {
                if (encoders.Count == 1)
                {
                    return Result.Failure<TranscodeSuggestion>(plan.Error!);
                }

                continue;
            }

            // What an earlier encoder found bounds this one: a bigger film can never win, and the search starts at the same quality.
            var range = goPro is null ? CrfSearchPolicy.RangeFor(encoder)
                : command.Start is null ? GoProPolicy.RangeFor(encoder)
                : GoProPolicy.RangeFor(encoder) with { FirstStep = GoProPolicy.FirstStepFromTrip };
            var first = command.Start is { } hint ? (hint.Encoder == encoder ? hint.Crf : QualityPolicy.Convert(hint.Crf, hint.Encoder, encoder)) : encoderSettings.Quality;
            var (start, bound) = SuggestionPolicy.LaterSearch([.. searches.Select(one => one.Best!)], encoder, first, target, limit);
            var mine = new EncoderSearch(encoderSettings, plan.Value, range);
            search.Begin(plan.Value, range, results.Count, encoders.Count - i - 1, bound);
            for (var next = CrfSearchPolicy.Next(Scored(rules, mine.Probes, encoder), target, start, null, range);
                 next is { } crf;
                 next = CrfSearchPolicy.Next(Scored(rules, mine.Probes, encoder), target, start, Lowest(mine.Results, bound, range), range))
            {
                var measured = await search.MeasureAsync(encoderSettings with { Quality = crf }, Scored(rules, mine.Probes, encoder), mine.Results, false, cancellationToken)
                    .ConfigureAwait(false);
                if (measured.IsFailure)
                {
                    if (measured.Error != StoppedByOwner)
                    {
                        return Result.Failure<TranscodeSuggestion>(measured.Error!);
                    }

                    stopped = true;
                    break;
                }

                mine.Probes.Add(measured.Value.Probe);
                mine.Results.Add(measured.Value);
            }

            if (mine.Results.Count == 0)
            {
                // Stopped before this encoder measured anything: it is not part of the suggestion.
                continue;
            }

            var chosen = CrfSearchPolicy.Choose(SizedScored(rules, mine.Results), target, limit)!.Probe;
            mine.Best = mine.Results.First(result => !result.IsSpeedComparison && Math.Abs(result.Probe.Crf - chosen.Crf) < 0.01);
            results.AddRange(mine.Results);
            searches.Add(mine);
        }

        if (searches.Count == 0)
        {
            // Stopped before the first probe was measured: there is nothing to suggest from.
            throw new OperationCanceledException(finish);
        }

        // The smaller file at the target: the suggestion when the user wants the smallest file, and where balancing starts;
        // a film where AV1 does not win stays x265.
        var atTarget = SuggestionPolicy.ChooseEncoder([.. searches.Select(one => one.Best!)], target, limit)!;
        var won = searches.First(one => one.Best == atTarget);

        // Each encoder from its smallest file at the target to where the quality still pays for its size, and the encoders are
        // compared there; when the user
        // wants the smallest file, only the winner's balanced point (the other point of the card).
        var balancedPoints = new List<SuggestProbe>();
        if (rules.Balances && atTarget.ReachesTarget && (limit <= 0 || atTarget.ExpectedBytes <= limit))
        {
            List<EncoderSearch> balancing = rules.Choice == SuggestChoice.Smallest
                ? [won]
                : [.. searches.Where(one => one.Best!.ReachesTarget && (limit <= 0 || one.Best!.ExpectedBytes <= limit)).OrderBy(one => one != won)];
            for (var i = 0; i < balancing.Count; i++)
            {
                var balanced = await BalanceAsync(balancing[i], balancing.Count - i - 1).ConfigureAwait(false);
                if (balanced.IsFailure)
                {
                    return Result.Failure<TranscodeSuggestion>(balanced.Error!);
                }

                balancedPoints.Add(balanced.Value);
            }

            if (rules.Choice == SuggestChoice.Balanced && balancedPoints.Count > 1)
            {
                var winner = BalancePolicy.Choose(balancedPoints, rules)!;
                var reference = balancedPoints.Min(point => point.ExpectedBytes);
                logger.LogInformation("Analyse & suggest of {Source}: compared at the balanced points ({PerDoubling:0.0#} VMAF per doubling of the file) — {Points}; {Winner} wins",
                    source.Path, rules.PerDoubling, string.Join(", ", balancedPoints.Select(point =>
                        $"{QualityPolicy.EncoderName(point.Encoder)} CRF {point.Probe.Crf:0.#} film ≈ {rules.FilmVmaf(point.Probe, point.Encoder):0.00}, {point.ExpectedBytes / 1e9:0.00} GB → {BalancePolicy.Value(point, rules, reference):0.00}")),
                    QualityPolicy.EncoderName(winner.Encoder));
                won = balancing.First(one => one.Balanced == winner);
            }
        }

        var smallest = won.Best!;
        var suggestedResult = rules.Choice == SuggestChoice.Smallest ? smallest : won.Balanced ?? smallest;
        var best = suggestedResult.Probe;
        search.Begin(won.Plan, won.Range, results.Count - won.Results.Count, 0, limit);
        foreach (var preset in comparisons)
        {
            if (stopped)
            {
                break;
            }

            var measured = await search.MeasureAsync(won.Settings with { Quality = best.Crf, Preset = preset }, won.Probes, won.Results, true, cancellationToken).ConfigureAwait(false);
            if (measured.IsFailure)
            {
                if (measured.Error != StoppedByOwner)
                {
                    return Result.Failure<TranscodeSuggestion>(measured.Error!);
                }

                stopped = true;
                break;
            }

            won.Results.Add(measured.Value);
            results.Add(measured.Value);
        }

        var suggested = won.Settings with { Quality = best.Crf, Goal = TranscodeGoal.QualityTarget };
        var measurement = new SegmentMeasurement(best.Fps, best.BytesPerSecond, suggested.Preset);
        var estimate = EstimatePolicy.Estimate(won.Plan with { Settings = suggested }, budget, measurement);
        var suggestion = new TranscodeSuggestion(suggested, best, won.Probes, estimate, measurement, suggestedResult.ReachesTarget, clock.UtcNow - started, results,
            source.SizeBytes, target, command.Thorough, clock.UtcNow, limit, prepared.Value.Plan.Source.Video.Height, [.. searches.Select(one => one.Settings.Encoder)], rules,
            smallest.Probe, rules.Balances ? (won.Balanced ?? smallest).Probe : null,
            BalancedPoints: balancedPoints.Count > 1 ? [.. balancedPoints.Select(point => new SuggestPoint(point.Encoder, point.Probe.Crf))] : null,
            WholeSource: whole, Stopped: stopped);
        if (stopped)
        {
            logger.LogInformation("Analyse & suggest of {Source}: stopped by the user after {Probes} probe(s) — the suggestion is made from them ({Searched} searched of {Encoders})",
                source.Path, results.Count, string.Join(", ", searches.Select(one => QualityPolicy.EncoderName(one.Settings.Encoder))),
                string.Join(", ", encoders.Select(QualityPolicy.EncoderName)));
        }

        // A GoPro clip whose re-encode does not reach the target within the required saving: its video is copied into the MKV unchanged, which
        // keeps the telemetry, the date and the camera like the others of the trip — only when the
        // size ended the search; a search that ran out of probes proves nothing (night and water clips were once copied
        // at 5–36 % of their size, five of them 0.1–0.3 VMAF short).
        if (goPro is not null && !suggestion.IsRecommended)
        {
            if (stopped)
            {
                // An encoder not searched, or a search cut short, proves nothing about the size.
                logger.LogInformation("Analyse & suggest of {Source}: stopped before VMAF {Target:0.#} was reached — not copied, left to the user", source.Path, target);
            }
            else if (searches.All(one => CrfSearchPolicy.SizeEndsSearch(SizedScored(rules, one.Results), target, limit, one.Range)))
            {
                logger.LogInformation("Analyse & suggest of {Source}: re-encoding does not reach VMAF {Target:0.#} with {Saving:0} % saved (best {Encoder} CRF {Crf}: VMAF {Vmaf:0.0}, {Change:+0;-0} %) — the video is copied into the MKV",
                    source.Path, target, suggestion.MinimumSavingPercent, QualityPolicy.EncoderName(suggested.Encoder), best.Crf, best.Vmaf, suggestion.SizeChangePercent);
                suggestion = suggestion with { CopyVideo = true };
            }
            else
            {
                logger.LogInformation("Analyse & suggest of {Source}: the search ended before VMAF {Target:0.#} though a lower CRF would still save {Saving:0} % (best {Encoder} CRF {Crf}: VMAF {Vmaf:0.0}, {Change:+0;-0} %) — not copied, left to the user",
                    source.Path, target, suggestion.MinimumSavingPercent, QualityPolicy.EncoderName(suggested.Encoder), best.Crf, best.Vmaf, suggestion.SizeChangePercent);
            }
        }

        return Result.Success(suggestion);

        // One encoder from its smallest file at the target to its balanced point: a step not measured yet is measured (at most two).
        async Task<Result<SuggestProbe>> BalanceAsync(EncoderSearch one, int pending)
        {
            var encoder = one.Settings.Encoder;
            var balanced = one.Best!;
            search.Begin(one.Plan, one.Range, results.Count - one.Results.Count, 0, limit);
            search.BeginBalance(pending);
            var added = 0;
            while (true)
            {
                var step = BalancePolicy.Next(Sized(one.Results), new SizedProbe(balanced.Probe, balanced.ExpectedBytes), rules, encoder, one.Range, limit);
                if (step.MoveTo is { } move)
                {
                    balanced = one.Results.First(result => !result.IsSpeedComparison && Math.Abs(result.Probe.Crf - move.Probe.Crf) < 0.01);
                    continue;
                }

                if (step.Measure is not { } crf || added >= BalancePolicy.MaximumProbes)
                {
                    break;
                }

                added++;
                var measured = await search.MeasureAsync(one.Settings with { Quality = crf }, Scored(rules, one.Probes, encoder), one.Results, false, cancellationToken).ConfigureAwait(false);
                if (measured.IsFailure)
                {
                    if (measured.Error != StoppedByOwner)
                    {
                        return Result.Failure<SuggestProbe>(measured.Error!);
                    }

                    // Stopped: the balanced point stays at the best one measured.
                    stopped = true;
                    added--;
                    break;
                }

                one.Probes.Add(measured.Value.Probe);
                one.Results.Add(measured.Value);
                results.Add(measured.Value);
            }

            logger.LogInformation("Analyse & suggest of {Source}: balanced {Encoder} CRF {Balanced} (VMAF {Vmaf:0.0}, {Bytes:0.00} GB), the smallest at the target CRF {Smallest} (VMAF {SmallestVmaf:0.0}, {SmallestBytes:0.00} GB); {Added} more probe(s)",
                source.Path, QualityPolicy.EncoderName(encoder), balanced.Probe.Crf, balanced.Probe.Vmaf, balanced.ExpectedBytes / 1e9, one.Best!.Probe.Crf, one.Best.Probe.Vmaf,
                one.Best.ExpectedBytes / 1e9, added);
            one.Balanced = balanced;
            return Result.Success(balanced);
        }
    }

    /// <summary>Returns the probes with their score by the rules in place of the mean (what the search aims with).</summary>
    /// <param name="rules">The rules.</param>
    /// <param name="probes">The probes.</param>
    /// <param name="encoder">Their encoder.</param>
    /// <returns>The scored probes.</returns>
    private static List<CrfProbe> Scored(SuggestRules rules, IEnumerable<CrfProbe> probes, VideoEncoder encoder) => [.. probes.Select(probe => rules.Scored(probe, encoder))];

    /// <summary>Returns the search points scored by the rules, with their projected film size.</summary>
    /// <param name="rules">The rules.</param>
    /// <param name="results">The measured points.</param>
    /// <returns>The scored points (no speed comparisons).</returns>
    private static List<SizedProbe> SizedScored(SuggestRules rules, IEnumerable<SuggestProbe> results) =>
        [.. results.Where(result => !result.IsSpeedComparison).Select(result => new SizedProbe(rules.Scored(result.Probe, result.Encoder), result.ExpectedBytes))];

    /// <summary>Returns the search probes with their projected film size.</summary>
    /// <param name="results">The measured points.</param>
    /// <returns>The sized probes of the search (no speed comparisons).</returns>
    private static List<SizedProbe> Sized(IEnumerable<SuggestProbe> results) =>
        [.. results.Where(result => !result.IsSpeedComparison).Select(result => new SizedProbe(result.Probe, result.ExpectedBytes))];

    /// <summary>Returns the lowest CRF worth trying under the size limit.</summary>
    /// <param name="results">The measured points of one encoder.</param>
    /// <param name="limit">The size limit.</param>
    /// <param name="range">The encoder's CRF range.</param>
    /// <returns>The CRF, or <see langword="null"/>.</returns>
    private static double? Lowest(IEnumerable<SuggestProbe> results, long limit, CrfRange range) => CrfSearchPolicy.LowestCrfWithin(Sized(results), limit, range);

    /// <summary>Returns the presets next to a preset (one faster, one slower) for the speed comparison.</summary>
    /// <param name="preset">The current preset.</param>
    /// <returns>The neighbours, faster first.</returns>
    internal static IReadOnlyList<X265Preset> NeighbourPresets(X265Preset preset)
    {
        var all = Enum.GetValues<X265Preset>().OrderBy(value => (int)value).ToList();
        var index = all.IndexOf(preset);
        return [.. new[] { index - 1, index + 1 }.Where(i => i >= 0 && i < all.Count).Select(i => all[i])];
    }

    /// <summary>One encoder's search: its settings, plan, range and what it measured.</summary>
    private sealed class EncoderSearch(TranscodeSettings settings, TranscodePlan plan, CrfRange range)
    {
        public TranscodeSettings Settings { get; } = settings;

        public TranscodePlan Plan { get; } = plan;

        public CrfRange Range { get; } = range;

        public List<CrfProbe> Probes { get; } = [];

        public List<SuggestProbe> Results { get; } = [];

        /// <summary>Gets or sets the smallest file at the target (or the best within the size limit).</summary>
        public SuggestProbe? Best { get; set; }

        /// <summary>Gets or sets the balanced point, when the encoder was balanced.</summary>
        public SuggestProbe? Balanced { get; set; }
    }

    /// <summary>What every probe of one analysis shares: the tools, the film and its measured samples.</summary>
    /// <param name="Segments">Segment encoder.</param>
    /// <param name="Store">The measured samples of each film.</param>
    /// <param name="Coordinator">Whether a film is being encoded meanwhile.</param>
    /// <param name="Clock">Clock.</param>
    /// <param name="Logger">Logger.</param>
    /// <param name="PartsAtOnceSetting">Settings → Encode <i>Parts of a film at once</i> (read when samples start: 0 = the app decides).</param>
    /// <param name="Height">Picture height of the source (the gain of samples at once).</param>
    /// <param name="SourcePath">The source (for the log).</param>
    /// <param name="Folder">The film's analysis folder.</param>
    /// <param name="Measured">The samples measured earlier, by key.</param>
    private sealed record SearchContext(
        ISegmentEncoder Segments,
        ISuggestSampleStore Store,
        TranscodeWorkCoordinator Coordinator,
        IClock Clock,
        ILogger Logger,
        Func<int> PartsAtOnceSetting,
        int Height,
        string SourcePath,
        string Folder,
        IReadOnlyDictionary<string, MeasuredSample> Measured);

    /// <summary>A sample being measured: which one, when it started and when it ended.</summary>
    private sealed class RunningSample(int index, DateTime started, bool besideEncode)
    {
        public int Index { get; } = index;

        public DateTime Started { get; } = started;

        public bool BesideEncode { get; } = besideEncode;

        public DateTime? Ended { get; set; }
    }

    /// <summary>
    /// One run of the analysis: measures probes and reports the progress with the time estimate. Once <paramref name="finish"/> is
    /// signalled (the user stopped the analysis and keeps what it measured) every probe is refused with <see cref="StoppedByOwner"/> — the
    /// one running stops; its samples already measured stay in the store.
    /// </summary>
    private sealed class Search(
        SearchContext context,
        SuggestRules rules,
        IReadOnlyList<TimeSpan> starts,
        TimeSpan length,
        double target,
        double budget,
        long limit,
        int comparisons,
        int balancers,
        DateTime started,
        IProgress<SuggestProgress>? progress,
        CancellationToken finish)
    {
        private readonly Dictionary<string, MeasuredSample> _measured = new(context.Measured, StringComparer.Ordinal);
        private readonly Dictionary<VideoEncoder, double> _shares = [];
        private int _number = 100;
        private int _samplesMeasured;
        private double _wallSeconds;
        private double _encodeSeconds;
        private TranscodePlan? _plan;
        private CrfRange _range = CrfSearchPolicy.X265Range;
        private int _earlier;
        private int _pending;
        private long _bound = limit;
        private bool _balancing;
        private int _balanceMeasured;
        private int _balancesPending;
        private long[]? _references;
        private long _sourceVideoBytes;
        private TimeSpan _duration;

        /// <summary>
        /// Reads the bytes of the original's video in every sample (the copy-cuts the probes encode, cut now when they are not there yet —
        /// also for samples measured earlier): each probe then projects the film's size from the share of them it keeps
        /// (<see cref="FileSizePolicy.FilmBytesPerSecond"/>). When a cut fails or the original's video is unknown, every probe of this
        /// analysis uses the samples' own bytes per second.
        /// </summary>
        /// <param name="plan">The film's plan.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>A task.</returns>
        public async Task ReadReferencesAsync(TranscodePlan plan, CancellationToken cancellationToken)
        {
            _sourceVideoBytes = FileSizePolicy.SourceVideoBytes(plan.Source);
            _duration = plan.Source.Duration;
            var references = new long[starts.Count];
            for (var i = 0; i < starts.Count; i++)
            {
                var read = await context.Segments.ReferenceBytesAsync(plan, new SegmentRequest(starts[i], length, context.Folder), cancellationToken).ConfigureAwait(false);
                if (read.IsFailure || read.Value <= 0 || _sourceVideoBytes <= 0 || _duration <= TimeSpan.Zero)
                {
                    context.Logger.LogWarning("Analyse & suggest of {Source}: the film's size is projected from the samples' own bytes per second — {Reason}",
                        context.SourcePath, read.IsFailure ? read.Error!.Message : "the original's video is unknown");
                    return;
                }

                references[i] = read.Value;
            }

            _references = references;
            var density = references.Sum() / (starts.Count * length.TotalSeconds) / (_sourceVideoBytes / _duration.TotalSeconds);
            context.Logger.LogInformation(
                "Analyse & suggest of {Source}: the samples hold {Reference:0.0} MB of the original's video ({Video:0.00} GB in the film) — about {Density:0.00}× the film's average rate; each probe's film size is the share of them it keeps × the original's video",
                context.SourcePath, references.Sum() / 1e6, _sourceVideoBytes / 1e9, density);
        }

        /// <summary>Starts one encoder's search (or the speed comparisons of the winner).</summary>
        /// <param name="plan">The encoder's plan.</param>
        /// <param name="range">Its CRF range.</param>
        /// <param name="earlier">Points measured by the encoders before it.</param>
        /// <param name="pending">Encoders still to search after it.</param>
        /// <param name="bound">The film size its search stays under (the size limit, or an earlier encoder's answer).</param>
        public void Begin(TranscodePlan plan, CrfRange range, int earlier, int pending, long bound)
        {
            _plan = plan;
            _range = range;
            _earlier = earlier;
            _pending = pending;
            _bound = bound;
            _balancing = false;
        }

        /// <summary>Starts the balancing of an encoder: its probes are counted apart from the search's.</summary>
        /// <param name="pending">Encoders still to balance after it.</param>
        public void BeginBalance(int pending)
        {
            _balancing = true;
            _balanceMeasured = 0;
            _balancesPending = pending;
        }

        /// <summary>
        /// Measures one probe on every sample: the samples measured earlier with the same command are used again, the others run as
        /// many at once as <see cref="SamplesAtOnce"/> allows (a new one starts as soon as one ends). <paramref name="probes"/> are the
        /// encoder's probes so far scored by the rules (the progress shows what reaches the target by them).
        /// </summary>
        public async Task<Result<SuggestProbe>> MeasureAsync(
            TranscodeSettings probeSettings,
            IReadOnlyList<CrfProbe> probes,
            IReadOnlyList<SuggestProbe> results,
            bool isComparison,
            CancellationToken cancellationToken)
        {
            if (finish.IsCancellationRequested)
            {
                return Result.Failure<SuggestProbe>(StoppedByOwner);
            }

            var probePlan = (_plan ?? throw new InvalidOperationException("The search was not begun.")) with { Settings = probeSettings };
            var requests = starts.Select(start => new SegmentRequest(start, length, context.Folder)).ToList();
            var keys = requests.Select(request => context.Segments.SampleKey(probePlan, request)).ToList();
            var outcomes = keys.Select(key => _measured.GetValueOrDefault(key)).ToArray();
            var kept = outcomes.Count(outcome => outcome is not null);
            if (kept > 0)
            {
                context.Logger.LogInformation("Analyse & suggest of {Source}: {Kept} of {Samples} samples of {Encoder} CRF {Crf} were measured earlier — used again",
                    context.SourcePath, kept, starts.Count, QualityPolicy.EncoderName(probeSettings.Encoder), probeSettings.Quality);
            }

            var waiting = new Queue<int>(Enumerable.Range(0, starts.Count).Where(i => outcomes[i] is null));
            var running = new Dictionary<Task<Result<SegmentTry>>, RunningSample>();
            var all = new List<RunningSample>();
            var mark = context.Clock.UtcNow;
            Error? failure = null;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, finish);
            try
            {
                while (true)
                {
                    var launched = false;
                    while (failure is null && waiting.Count > 0 && running.Count < SamplesAtOnce(probeSettings.Encoder))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        finish.ThrowIfCancellationRequested();
                        var index = waiting.Dequeue();
                        var sample = new RunningSample(index, context.Clock.UtcNow, context.Coordinator.IsEncoding);
                        if (running.Count == 0 && all.All(other => other.Ended is not null))
                        {
                            mark = sample.Started;
                        }

                        all.Add(sample);
                        running.Add(context.Segments.EncodeAsync(probePlan, requests[index], ++_number, null, stop.Token), sample);
                        launched = true;
                    }

                    if (running.Count == 0)
                    {
                        break;
                    }

                    if (launched)
                    {
                        Report(probeSettings, probes, results, isComparison, outcomes.Count(outcome => outcome is not null), running.Count, null);
                    }

                    var ended = await Task.WhenAny(running.Keys).ConfigureAwait(false);
                    var finished = running[ended];
                    running.Remove(ended);
                    var endedAt = context.Clock.UtcNow;
                    finished.Ended = endedAt;
                    Result<SegmentTry> result;
                    try
                    {
                        result = await ended.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (failure is not null && !cancellationToken.IsCancellationRequested)
                    {
                        continue; // stopped because another sample failed
                    }

                    if (result.IsFailure)
                    {
                        failure ??= result.Error;
                        await stop.CancelAsync().ConfigureAwait(false);
                        continue;
                    }

                    if (failure is not null)
                    {
                        continue;
                    }

                    var segment = result.Value;
                    var atOnce = AtOnce(finished, all);
                    var aloneSeconds = PartPolicy.AloneSeconds(segment.EncodeTime.TotalSeconds, context.Height, atOnce);
                    LearnShare(probeSettings.Encoder, finished, segment, atOnce);
                    var measured = new MeasuredSample(keys[finished.Index], segment.VmafMean, segment.EncodedBytes, segment.Length.TotalSeconds, segment.FrameCount, aloneSeconds,
                        context.Clock.UtcNow);
                    outcomes[finished.Index] = measured;

                    // Time per sample at the search preset, for the estimate of the rest (comparisons are scaled by their speed): the clock
                    // time since the previous sample ended, so samples at once count as quick as they really are.
                    if (!isComparison)
                    {
                        _samplesMeasured++;
                        _wallSeconds += Math.Max(0, (endedAt - mark).TotalSeconds);
                        _encodeSeconds += segment.EncodeTime.TotalSeconds / atOnce;
                        mark = endedAt;
                    }

                    // Kept at once, so that a stop loses only the samples still running (a sample without VMAF is measured again).
                    if (segment.VmafMean is not null)
                    {
                        _measured[measured.Key] = measured;
                        await context.Store.SaveAsync(context.Folder, [.. _measured.Values], CancellationToken.None).ConfigureAwait(false);
                    }

                    if (running.Count > 0 || waiting.Count > 0)
                    {
                        Report(probeSettings, probes, results, isComparison, outcomes.Count(outcome => outcome is not null), Math.Max(1, running.Count), null);
                    }
                }
            }
            catch (OperationCanceledException) when (finish.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                // The user stopped the analysis and keeps what it measured: this probe is not finished.
                return Result.Failure<SuggestProbe>(StoppedByOwner);
            }
            finally
            {
                if (running.Count > 0)
                {
                    await stop.CancelAsync().ConfigureAwait(false);
                    try
                    {
                        await Task.WhenAll(running.Keys).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        // The samples still running were stopped with the analysis; their unfinished files are the encoder's own.
                    }
                }
            }

            if (failure is not null)
            {
                // A sample stopped by the user's stop may end as a failure instead of a cancellation.
                return Result.Failure<SuggestProbe>(finish.IsCancellationRequested && !cancellationToken.IsCancellationRequested ? StoppedByOwner : failure);
            }

            var done = outcomes.OfType<MeasuredSample>().ToList();
            var scores = done.Where(sample => sample.Vmaf is not null).Select(sample => sample.Vmaf!.Value).ToList();
            if (scores.Count == 0)
            {
                return Result.Failure<SuggestProbe>(new Error("Transcode.NoVmaf", "VMAF could not be measured on the samples."));
            }

            var bytes = done.Sum(sample => sample.EncodedBytes);
            var seconds = done.Sum(sample => sample.Seconds);
            var frames = done.Sum(sample => sample.Frames);
            var encodeSeconds = done.Sum(sample => sample.EncodeSeconds);
            var referenceBytes = _references is { } references ? Enumerable.Range(0, outcomes.Length).Where(i => outcomes[i] is not null).Sum(i => references[i]) : 0;
            var bytesPerSecond = FileSizePolicy.FilmBytesPerSecond(bytes, seconds, referenceBytes, _sourceVideoBytes, _duration);
            var probe = new CrfProbe(probeSettings.Quality, scores.Average(), scores.Min(), bytesPerSecond, encodeSeconds > 0 ? frames / encodeSeconds : 0);
            var estimate = EstimatePolicy.Estimate(probePlan, budget, new SegmentMeasurement(probe.Fps, probe.BytesPerSecond, probeSettings.Preset));
            var suggestProbe = new SuggestProbe(probe, probeSettings.Preset, isComparison, estimate.ExpectedBytes, estimate.ExpectedTime, rules.Reaches(probe, probeSettings.Encoder),
                probeSettings.Encoder);
            if (_balancing && !isComparison)
            {
                _balanceMeasured++;
            }

            Report(probeSettings, isComparison ? probes : [.. probes, rules.Scored(probe, probeSettings.Encoder)], [.. results, suggestProbe], isComparison, starts.Count, 1, suggestProbe);
            return Result.Success(suggestProbe);
        }

        /// <summary>
        /// Returns how many samples may run at once now: one while a film is being encoded (it has the processor), the user's setting,
        /// or — when the app decides — the rule of the parts of an encode on the share the encoder's first sample used alone.
        /// </summary>
        private int SamplesAtOnce(VideoEncoder encoder)
        {
            if (context.Coordinator.IsEncoding)
            {
                return 1;
            }

            var setting = context.PartsAtOnceSetting();
            if (setting > 0)
            {
                return Math.Min(setting, PartPolicy.MostPartsAtOnceSetting);
            }

            return _shares.TryGetValue(encoder, out var share) ? PartPolicy.PartsAtOnce(share) : 1;
        }

        /// <summary>Keeps the share of the processor an encoder's sample used when it ran alone (no other sample, no encode beside it).</summary>
        private void LearnShare(VideoEncoder encoder, RunningSample sample, SegmentTry segment, double atOnce)
        {
            if (_shares.ContainsKey(encoder) || atOnce > 1.05 || sample.BesideEncode || context.Coordinator.IsEncoding || segment.ProcessorShare is not > 0 ||
                context.PartsAtOnceSetting() != 0)
            {
                return;
            }

            var share = segment.ProcessorShare.Value;
            _shares[encoder] = share;
            var samplesAtOnce = PartPolicy.PartsAtOnce(share);
            context.Logger.LogInformation("Analyse & suggest of {Source}: one {Encoder} sample keeps {Share:0} % of the processor busy — {AtOnce}",
                context.SourcePath, QualityPolicy.EncoderName(encoder), 100 * share, samplesAtOnce > 1 ? $"{samplesAtOnce} samples at once from now on" : "one after the other");
        }

        /// <summary>Returns how many samples ran at once on average while a sample ran (itself included).</summary>
        private static double AtOnce(RunningSample sample, IEnumerable<RunningSample> all)
        {
            var end = sample.Ended ?? sample.Started;
            var seconds = (end - sample.Started).TotalSeconds;
            if (seconds <= 0)
            {
                return 1;
            }

            var together = all.Sum(other =>
            {
                var from = other.Started > sample.Started ? other.Started : sample.Started;
                var to = other.Ended is { } ended && ended < end ? ended : end;
                return Math.Max(0, (to - from).TotalSeconds);
            });
            return Math.Max(1, together / seconds);
        }

        private void Report(TranscodeSettings probeSettings, IReadOnlyList<CrfProbe> probes, IReadOnlyList<SuggestProbe> results, bool isComparison, int samplesDone, int samplesRunning,
            SuggestProbe? finished)
        {
            if (progress is null)
            {
                return;
            }

            var lowest = Lowest(results, _bound, _range);
            var searchDone = isComparison || (finished is not null && CrfSearchPolicy.Next(probes, target, probes[0].Crf, lowest, _range) is null);
            var (likely, atMost) = searchDone ? (0, 0) : CrfSearchPolicy.RemainingProbes(probes, target, lowest, _range);

            // The encoders still to search: a whole search each.
            var (pendingLikely, _) = CrfSearchPolicy.RemainingProbes([], target);
            likely += _pending * pendingLikely;
            atMost += _pending * CrfSearchPolicy.MaximumProbes;

            // Balancing: likely one more probe per encoder balanced, at most two; while one runs, the one in progress, those left
            // and the encoders still to balance.
            if (_balancing)
            {
                (likely, atMost) = ((finished is null ? 1 : 0) + _balancesPending, BalancePolicy.MaximumProbes - _balanceMeasured + (_balancesPending * BalancePolicy.MaximumProbes));
            }
            else if (rules.Balances && !isComparison)
            {
                likely += balancers;
                atMost += balancers * BalancePolicy.MaximumProbes;
            }
            var comparisonsLeft = comparisons - results.Count(result => result.IsSpeedComparison);
            var inCurrent = finished is null ? 1 : 0;
            var probeNumber = _earlier + results.Count + inCurrent;

            TimeSpan? remaining = null;
            TimeSpan? remainingAtMost = null;
            if (_samplesMeasured > 0)
            {
                var perSample = _wallSeconds / _samplesMeasured;
                var encodePerSample = Math.Min(perSample, _encodeSeconds / _samplesMeasured);

                // A comparison at another preset: the encode part scales with the preset's speed, VMAF does not.
                var perComparisonSample = (perSample - encodePerSample) + (encodePerSample * 2.2);
                var samplesLeftInCurrent = finished is null ? starts.Count - samplesDone : 0;
                var currentSeconds = samplesLeftInCurrent * (isComparison ? perComparisonSample : perSample);
                var comparisonSeconds = (comparisonsLeft - (isComparison && finished is null ? 1 : 0)) * starts.Count * perComparisonSample;
                remaining = TimeSpan.FromSeconds(currentSeconds + (likely * starts.Count * perSample) + comparisonSeconds);
                remainingAtMost = TimeSpan.FromSeconds(currentSeconds + (atMost * starts.Count * perSample) + comparisonSeconds);
            }

            var passing = probes.Where(probe => probe.Vmaf >= target).Select(probe => (double?)probe.Crf).DefaultIfEmpty(null).Max();
            var failing = probes.Where(probe => probe.Vmaf < target).Select(probe => (double?)probe.Crf).DefaultIfEmpty(null).Min();
            progress.Report(new SuggestProgress(
                probeSettings.Quality,
                probeSettings.Preset,
                Math.Max(1, probeNumber),

                // The remaining search probes include the one in progress; the comparisons left include a running comparison.
                Math.Max(probeNumber, _earlier + results.Count + likely + comparisonsLeft),
                Math.Max(probeNumber, _earlier + results.Count + atMost + comparisonsLeft),
                Math.Min(samplesDone + 1, starts.Count),
                starts.Count,
                passing,
                failing,
                context.Clock.UtcNow - started,
                remaining,
                remainingAtMost,
                finished,
                isComparison,
                probeSettings.Encoder,
                Math.Max(1, samplesRunning)));
        }
    }
}
