using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Catalog.Scanning;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Catalog;

/// <summary>Scans a library: enumerate, interpret, synchronise, probe.</summary>
/// <param name="LibraryId">The library to scan.</param>
/// <param name="RetryFailedProbes">Probe files again whose previous probe failed.</param>
public sealed record ScanLibraryCommand(LibraryId LibraryId, bool RetryFailedProbes = false);

/// <summary>The probe failure that says nothing about the file: FFprobe itself was not found.</summary>
public static class ProbeErrors
{
    /// <summary>The error code of a probe without FFprobe.</summary>
    public const string ToolMissing = "Media.FfprobeMissing";

    /// <summary>
    /// The message of that error — also how earlier versions stored it on every file they scanned without FFprobe; such files
    /// are probed again at the next scan.
    /// </summary>
    public const string ToolMissingMessage = "ffprobe.exe was not found (PATH or Settings → Media tools).";
}

/// <summary>Phase of a running scan.</summary>
public enum ScanPhase
{
    /// <summary>Listing the folder.</summary>
    Enumerating = 0,

    /// <summary>Matching the listing with the catalogue.</summary>
    Matching = 1,

    /// <summary>Probing new or changed files.</summary>
    Probing = 2,

    /// <summary>Finished.</summary>
    Completed = 3,
}

/// <summary>Progress of a scan.</summary>
/// <param name="Phase">Current phase.</param>
/// <param name="Processed">Processed units (files listed or files probed).</param>
/// <param name="Total">Total units of the phase (0 when unknown).</param>
/// <param name="CurrentItem">Item being processed.</param>
public sealed record ScanProgress(ScanPhase Phase, int Processed, int Total, string? CurrentItem);

/// <summary>Summary of a finished scan.</summary>
/// <param name="ItemsFound">Items in the library.</param>
/// <param name="NewItems">Newly discovered items.</param>
/// <param name="ChangedItems">Items whose files changed.</param>
/// <param name="MissingItems">Items no longer found.</param>
/// <param name="ProbedFiles">Files probed successfully.</param>
/// <param name="ProbeFailures">Files that failed to probe.</param>
/// <param name="SkippedExtrasVideos">Videos skipped in excluded folders (e.g. Featurettes).</param>
/// <param name="InaccessiblePaths">Paths that could not be read.</param>
/// <param name="Duration">Wall-clock duration.</param>
public sealed record ScanReport(
    int ItemsFound,
    int NewItems,
    int ChangedItems,
    int MissingItems,
    int ProbedFiles,
    int ProbeFailures,
    int SkippedExtrasVideos,
    int InaccessiblePaths,
    TimeSpan Duration)
{
    /// <summary>Gets the newly discovered items.</summary>
    public IReadOnlyList<MediaItemId> NewItemIds { get; init; } = [];

    /// <summary>Gets the items whose video files changed; their analyses are superseded and they are analysed anew.</summary>
    public IReadOnlyList<MediaItemId> ChangedItemIds { get; init; } = [];

    /// <summary>Gets the items not found because their folder could not be read; they keep their state.</summary>
    public int UnreadableItems { get; init; }

    /// <summary>
    /// Gets the changed items whose user decision (made for the previous file) was cleared — the user replaced the film, so
    /// the new file starts without a decision. The old decision is in the log.
    /// </summary>
    public IReadOnlyList<MediaItemId> ClearedDecisionIds { get; init; } = [];

    /// <summary>
    /// Gets the present, readable films that were never analysed although they are not new or changed — e.g. found by an
    /// older build that did not queue them. A sync queues them too.
    /// </summary>
    public IReadOnlyList<MediaItemId> UnanalysedItemIds { get; init; } = [];

    /// <summary>Gets the number of items that were present before the scan.</summary>
    public int PresentBefore { get; init; }

    /// <summary>Gets the films and episodes this scan found replaced by files of another size.</summary>
    public int Replacements { get; init; }

    /// <summary>Gets the space those replacements saved (negative when the new files are larger).</summary>
    public long SavedBytes { get; init; }

    /// <summary>Gets a value indicating whether the scan added a size record (none when nothing changed since the previous one).</summary>
    public bool SizeRecorded { get; init; } = true;

    /// <summary>
    /// Gets the files left unread because FFprobe was not found — they are not marked as failed, so the next scan reads them once
    /// FFprobe is there.
    /// </summary>
    public int NotProbed { get; init; }

    /// <summary>Gets a value indicating whether the scan found nothing new, changed, replaced, gone or unreadable (films waiting for an analysis are no change).</summary>
    public bool NoChanges => NewItems == 0 && ChangedItems == 0 && MissingItems == 0 && Replacements == 0 && UnreadableItems == 0;
}

/// <summary>
/// Handles <see cref="ScanLibraryCommand"/>. Reads the library only; writes go to the database. Every scan ends with a size record
/// of the library and records the films and episodes it found replaced.
/// </summary>
public sealed class ScanLibraryHandler(
    ILibraryRepository libraries,
    IMediaItemRepository items,
    IQualityAnalysisRepository analyses,
    IMediaFileScanner scanner,
    IMediaProbe probe,
    IDiskConcurrencyLimiter diskLimiter,
    ILibraryHistoryRepository history,
    IDriveSpaceReader drives,
    VerifiedEncodesReader verifiedEncodes,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<ScanLibraryHandler> logger)
{
    private const int ProbeBatchSize = 32;

    /// <summary>Runs the scan.</summary>
    /// <param name="command">The command.</param>
    /// <param name="progress">Progress receiver.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The report, or why the scan could not run.</returns>
    public async Task<Result<ScanReport>> HandleAsync(ScanLibraryCommand command, IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var library = await libraries.GetAsync(command.LibraryId, cancellationToken).ConfigureAwait(false);
        if (library is null)
        {
            return Result.Failure<ScanReport>(new Error("Library.NotFound", $"Library {command.LibraryId} does not exist."));
        }

        if (!scanner.FolderExists(library.RootPath))
        {
            return Result.Failure<ScanReport>(new Error("Library.FolderNotFound", $"Folder '{library.RootPath}' is not available."));
        }

        var stopwatch = Stopwatch.StartNew();
        logger.LogInformation("Scan of {LibraryName} started ({RootPath})", library.Name, library.RootPath);

        progress?.Report(new ScanProgress(ScanPhase.Enumerating, 0, 0, null));
        var listing = await scanner.ScanAsync(
            library.RootPath,
            library.ScanOptions,
            progress is null ? null : new Progress<int>(count => progress.Report(new ScanProgress(ScanPhase.Enumerating, count, 0, null))),
            cancellationToken).ConfigureAwait(false);

        progress?.Report(new ScanProgress(ScanPhase.Matching, 0, 0, null));
        var candidates = LibraryLayoutInterpreter.Interpret(listing, library.Kind, library.ScanOptions);
        var existing = await items.GetByLibraryAsync(library.Id, cancellationToken).ConfigureAwait(false);
        var byKey = existing.ToDictionary(i => i.ItemKey, StringComparer.OrdinalIgnoreCase);
        var presentBefore = existing.Count(i => i.Presence == ItemPresence.Present);
        var now = clock.UtcNow;

        var newItems = new List<MediaItem>();
        var changedItems = new List<MediaItem>();
        var replacements = new List<LibraryFileChange>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            seen.Add(candidate.ItemKey);
            if (byKey.TryGetValue(candidate.ItemKey, out var item))
            {
                var before = ItemFiles.Of(item);
                if (item.ApplyScan(candidate, now).HasChanges)
                {
                    changedItems.Add(item);
                    if (ReplacementPolicy.Compare(library.Id, before, ItemFiles.Of(item), now) is { } replacement)
                    {
                        replacements.Add(replacement);
                    }
                }
            }
            else
            {
                newItems.Add(MediaItem.Discover(library.Id, candidate, now));
            }
        }

        if (command.RetryFailedProbes)
        {
            var reset = existing.Count(i => i.ResetProbeFailures());
            logger.LogInformation("{Count} items with failed probes will be probed again", reset);
        }
        else
        {
            // A file "failed" only because FFprobe was missing (stored so by earlier versions) says nothing about the file.
            var reset = existing.Count(i => i.ResetProbeFailures(error => error == ProbeErrors.ToolMissingMessage));
            if (reset > 0)
            {
                logger.LogInformation("{Count} items scanned earlier without FFprobe will be probed again", reset);
            }
        }

        var missing = 0;
        var unreadable = 0;
        var wentMissing = new List<ItemFiles>();
        foreach (var item in existing.Where(i => !seen.Contains(i.ItemKey) && i.Presence == ItemPresence.Present))
        {
            // A folder that could not be read (I/O error, permissions) proves nothing: its items keep their state.
            if (IsInUnreadableFolder(library, item, listing.InaccessiblePaths))
            {
                unreadable++;
                continue;
            }

            wentMissing.Add(ItemFiles.Of(item));
            item.MarkMissing(now);
            missing++;
        }

        // A film or episode gone with exactly one new one of the same title in its place: replaced under another key.
        replacements.AddRange(ReplacementPolicy.Pair(library.Id, wentMissing, newItems.Select(ItemFiles.Of), now));

        // A replaced film starts without the user's decision: it was made for the previous file.
        var clearedDecisions = new List<MediaItemId>();
        foreach (var item in changedItems.Where(i => i.UserVerdict is not null))
        {
            logger.LogInformation("Replaced file of {Title} ({Folder}): the user's earlier decision {Verdict} ({Note}, {At}) is cleared",
                item.Title.Title, item.RelativeFolder, item.UserVerdict!.Kind, item.UserVerdict.Note ?? "no note", item.UserVerdict.DecidedAtUtc);
            item.ClearUserVerdict(now);
            clearedDecisions.Add(item.Id);
        }

        items.AddRange(newItems);
        await InvalidateAnalysesAsync(changedItems, now, cancellationToken).ConfigureAwait(false);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var allItems = existing.Concat(newItems).ToList();
        var (probed, failed, notProbed) = await ProbeAsync(library, allItems, progress, cancellationToken).ConfigureAwait(false);

        library.MarkScanned(clock.UtcNow);
        var previous = await history.GetLatestSnapshotAsync(library.Id, cancellationToken).ConfigureAwait(false);
        var sizeRecorded = RecordHistory(library, allItems, replacements, previous);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var report = new ScanReport(
            candidates.Count,
            newItems.Count,
            changedItems.Count,
            missing,
            probed,
            failed,
            listing.SkippedFolders.Sum(f => f.VideoFileCount),
            listing.InaccessiblePaths.Count,
            stopwatch.Elapsed)
        {
            NewItemIds = newItems.Select(i => i.Id).ToList(),
            ChangedItemIds = changedItems.Select(i => i.Id).ToList(),
            UnreadableItems = unreadable,
            ClearedDecisionIds = clearedDecisions,
            UnanalysedItemIds = existing
                .Where(i => i.Presence == ItemPresence.Present && i.Kind == MediaItemKind.Movie && i.Quality is null && !i.HasProbeError &&
                            !changedItems.Contains(i))
                .Select(i => i.Id)
                .ToList(),
            PresentBefore = presentBefore,
            Replacements = replacements.Count,
            SavedBytes = ReplacementPolicy.Saved(replacements),
            SizeRecorded = sizeRecorded,
            NotProbed = notProbed,
        };
        progress?.Report(new ScanProgress(ScanPhase.Completed, report.ItemsFound, report.ItemsFound, null));
        logger.LogInformation(
            "Scan of {LibraryName} finished in {Duration}: {ItemsFound} items ({NewItems} new, {ChangedItems} changed, {MissingItems} missing, {Unreadable} in unreadable folders), {ProbedFiles} probed, {ProbeFailures} probe failures, {SkippedExtras} extras skipped",
            library.Name, stopwatch.Elapsed, report.ItemsFound, report.NewItems, report.ChangedItems, report.MissingItems, unreadable,
            report.ProbedFiles, report.ProbeFailures, report.SkippedExtrasVideos);
        foreach (var path in listing.InaccessiblePaths)
        {
            logger.LogWarning("Inaccessible path during scan of {LibraryName}: {Path}", library.Name, path);
        }

        return Result.Success(report);
    }

    /// <summary>
    /// Adds the replaced films (with the new files' codec, probed by now) and the library's size record — unless nothing
    /// changed since the library's previous record.
    /// </summary>
    /// <returns>Whether a size record was added.</returns>
    private bool RecordHistory(Library library, List<MediaItem> allItems, List<LibraryFileChange> replacements, LibrarySizeSnapshot? previous)
    {
        var byId = allItems.ToDictionary(item => item.Id);
        foreach (var replacement in replacements)
        {
            if (replacement.NewItemId is { } id && byId.TryGetValue(id, out var item))
            {
                replacement.RecordNewCodec(ItemFiles.Of(item).VideoCodec);
            }

            history.Add(replacement);
            logger.LogInformation("Replaced in {Library}: {Title} — {OldPaths} ({OldBytes:N0} bytes, {OldCodec}) → {NewPaths} ({NewBytes:N0} bytes, {NewCodec}), {Saved:N0} bytes saved",
                library.Name, replacement.Title, string.Join(" + ", replacement.OldPaths), replacement.OldBytes, replacement.OldCodec ?? "-",
                string.Join(" + ", replacement.NewPaths), replacement.NewBytes, replacement.NewCodec ?? "-", replacement.SavedBytes);
        }

        var drive = drives.Read(library.RootPath);
        var snapshot = LibrarySizeSnapshot.Record(library.Id, clock.UtcNow, SizeRecordSource.Scan, allItems, drive);
        if (snapshot.IsUnchangedSince(previous))
        {
            logger.LogInformation("Size of {Library} unchanged since {Previous:u} ({Items} items, {Bytes:N0} bytes; drive {Drive}: {Free:N0} bytes free) — no new record",
                library.Name, previous!.TakenAtUtc, snapshot.PresentItems, snapshot.Bytes, drive?.Root ?? "-", drive?.FreeBytes);
            return false;
        }

        history.Add(snapshot);
        logger.LogInformation("Size of {Library}: {Items} items, {Files} files, {Bytes:N0} bytes; drive {Drive}: {Free:N0} of {Total:N0} bytes free",
            library.Name, snapshot.PresentItems, snapshot.Files, snapshot.Bytes, drive?.Root ?? "-", drive?.FreeBytes, drive?.TotalBytes);
        return true;
    }

    private static bool IsInUnreadableFolder(Library library, MediaItem item, IReadOnlyList<string> unreadablePaths)
    {
        if (unreadablePaths.Count == 0)
        {
            return false;
        }

        var folder = library.ToAbsolutePath(item.RelativeFolder);
        return unreadablePaths.Any(path => LibraryPathRules.IsSameOrInside(folder, path));
    }

    private async Task InvalidateAnalysesAsync(List<MediaItem> changedItems, DateTime now, CancellationToken cancellationToken)
    {
        foreach (var item in changedItems)
        {
            // Every analysis of the old file is stale — superseding only the newest would make an older one "current" again.
            // The records stay as history; their frames are deleted only when the user purges them (Settings → Storage).
            foreach (var analysis in await analyses.GetHistoryAsync(item.Id, cancellationToken).ConfigureAwait(false))
            {
                if (analysis.Status != AnalysisStatus.Superseded)
                {
                    analysis.Supersede(now);
                }
            }

            item.ClearQualitySummary(now);
            if (item.UserVerdict is { } decision)
            {
                logger.LogInformation("Files of {ItemKey} changed: its analyses are superseded; the user's decision {Decision} of {DecidedAt:u} is kept",
                    item.ItemKey, decision.Kind, decision.DecidedAtUtc);
            }
            else
            {
                logger.LogDebug("Files of {ItemKey} changed; its analyses are superseded", item.ItemKey);
            }
        }
    }

    /// <summary>Probes the files that need it; stops when FFprobe is missing and leaves the rest unread (not failed).</summary>
    private async Task<(int Probed, int Failed, int NotProbed)> ProbeAsync(
        Library library, List<MediaItem> allItems, IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        var work = allItems
            .Where(i => i.Presence == ItemPresence.Present)
            .SelectMany(i => i.Files.Where(f => f.NeedsProbe).Select(f => (Item: i, File: f)))
            .ToList();

        var probed = 0;
        var failed = 0;
        var processed = 0;
        var toolMissing = false;
        var verified = work.Count == 0 ? VerifiedEncodes.None : await verifiedEncodes.ReadAsync(cancellationToken).ConfigureAwait(false);
        foreach (var batch in work.Chunk(ProbeBatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var results = await Task.WhenAll(batch.Select(async entry =>
            {
                var path = library.ToAbsolutePath(entry.File.RelativePath);
                using var lease = await diskLimiter.AcquireAsync(path, cancellationToken).ConfigureAwait(false);
                return (entry.Item, entry.File, Result: await probe.ProbeAsync(path, cancellationToken).ConfigureAwait(false));
            })).ConfigureAwait(false);

            var now = clock.UtcNow;
            foreach (var (item, file, result) in results)
            {
                if (result.IsSuccess)
                {
                    item.RecordProbe(file.Id, result.Value, now);
                    probed++;
                }
                else if (result.Error!.Code == ProbeErrors.ToolMissing)
                {
                    toolMissing = true;
                }
                else
                {
                    item.RecordProbeFailure(file.Id, result.Error!.Message, now);
                    failed++;
                    logger.LogWarning("Probe failed for {Path}: {Error}", file.RelativePath, result.Error.Message);
                }
            }

            foreach (var item in results.Select(r => r.Item).Distinct())
            {
                item.RefreshTechnicalFacts(TechnicalScoringPolicy.Default, verified, now);
            }

            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            processed += batch.Length;
            progress?.Report(new ScanProgress(ScanPhase.Probing, processed, work.Count, batch[^1].Item.Title.DisplayTitle));
            if (toolMissing)
            {
                break;
            }
        }

        var notProbed = work.Count - probed - failed;
        if (toolMissing)
        {
            logger.LogWarning("FFprobe was not found: {Count} files of {Library} were not read; the next scan reads them", notProbed, library.Name);
        }

        return (probed, failed, toolMissing ? notProbed : 0);
    }
}
