using Microsoft.Extensions.Logging;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Jobs;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Reports;

/// <summary>An analysis whose frames may be purged, or that belongs to a missing item.</summary>
/// <param name="LibraryId">Library.</param>
/// <param name="ItemId">Item.</param>
/// <param name="AnalysisId">Analysis.</param>
public sealed record AnalysisLocation(LibraryId LibraryId, MediaItemId ItemId, QualityAnalysisId AnalysisId);

/// <summary>Storage use of one library (Settings → Storage).</summary>
/// <param name="LibraryId">Library.</param>
/// <param name="Name">Library name.</param>
/// <param name="FrameBytes">Bytes in the frame store.</param>
/// <param name="SupersededAnalyses">Superseded analyses (re-rolls, changed files) whose frames are still stored.</param>
/// <param name="MissingItems">Catalogue items whose files are missing.</param>
public sealed record StorageLine(LibraryId LibraryId, string Name, long FrameBytes, int SupersededAnalyses, int MissingItems);

/// <summary>Result of a purge.</summary>
/// <param name="Analyses">Analyses whose frames were deleted (incl. folders no record pointed to).</param>
/// <param name="Items">Catalogue items removed.</param>
/// <param name="BytesFreed">Freed bytes in the frame store.</param>
public sealed record PurgeReport(int Analyses, int Items, long BytesFreed);

/// <summary>Loads the storage use per library (the storage tool).</summary>
/// <param name="catalog">Catalogue read model.</param>
/// <param name="reports">Report read model.</param>
/// <param name="frames">The frame store.</param>
public sealed class GetStorageUsageHandler(ICatalogReadModel catalog, IReportReadModel reports, IFrameStore frames)
{
    /// <summary>Loads the lines.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>One line per library.</returns>
    public async Task<IReadOnlyList<StorageLine>> HandleAsync(CancellationToken cancellationToken)
    {
        var libraries = await catalog.GetLibrarySummariesAsync(cancellationToken).ConfigureAwait(false);
        var superseded = (await reports.GetSupersededAnalysesAsync(cancellationToken).ConfigureAwait(false))
            .Where(a => frames.HasAnalysisFrames(a.LibraryId, a.ItemId, a.AnalysisId))
            .ToLookup(a => a.LibraryId);
        return libraries
            .Select(l => new StorageLine(l.Id, l.Name, frames.GetLibraryUsageBytes(l.Id), superseded[l.Id].Count(), l.MissingCount))
            .ToList();
    }
}

/// <summary>
/// Deletes the frame files of superseded analyses (re-rolled or invalidated by a changed file) and frame folders that no
/// analysis record points to. The analysis records stay in the database as history. Runs only
/// on the user's confirmed request, while the job pipeline is held (a capture in progress has a folder before its record is
/// saved): a job running in this process is suspended and resumes afterwards. Data folder only (Rule #1).
/// </summary>
/// <param name="reports">Report read model.</param>
/// <param name="catalog">Catalogue read model (libraries).</param>
/// <param name="frames">The frame store.</param>
/// <param name="gate">The job pipeline gate.</param>
/// <param name="logger">Logger.</param>
public sealed class PurgeSupersededFramesHandler(
    IReportReadModel reports, ICatalogReadModel catalog, IFrameStore frames, IJobPipelineGate gate, ILogger<PurgeSupersededFramesHandler> logger)
{
    /// <summary>Purges.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The report.</returns>
    /// <exception cref="InvalidOperationException">Another process runs the job pipeline.</exception>
    public async Task<PurgeReport> HandleAsync(CancellationToken cancellationToken)
    {
        using var hold = await gate.SuspendAndHoldExclusiveAsync(cancellationToken).ConfigureAwait(false)
                         ?? throw new InvalidOperationException(StorageMessages.JobRunning);
        var libraries = (await catalog.GetLibrarySummariesAsync(cancellationToken).ConfigureAwait(false)).Select(l => l.Id).ToList();
        var before = libraries.Sum(frames.GetLibraryUsageBytes);

        var superseded = (await reports.GetSupersededAnalysesAsync(cancellationToken).ConfigureAwait(false))
            .Where(a => frames.HasAnalysisFrames(a.LibraryId, a.ItemId, a.AnalysisId))
            .ToList();
        foreach (var analysis in superseded)
        {
            cancellationToken.ThrowIfCancellationRequested();
            frames.DeleteAnalysis(analysis.LibraryId, analysis.ItemId, analysis.AnalysisId);
        }

        // Folders of captures that were interrupted before their analysis was saved.
        var known = await reports.GetAnalysisIdsAsync(cancellationToken).ConfigureAwait(false);
        var orphans = 0;
        foreach (var libraryId in libraries)
        {
            foreach (var (itemId, analysisId) in frames.ListAnalysisFolders(libraryId).Where(f => !known.Contains(f.AnalysisId)))
            {
                frames.DeleteAnalysis(libraryId, itemId, analysisId);
                orphans++;
            }
        }

        var freed = Math.Max(0, before - libraries.Sum(frames.GetLibraryUsageBytes));
        logger.LogInformation("Purged the frames of {Count} superseded analyses and {Orphans} orphaned folders ({Bytes} bytes)", superseded.Count, orphans, freed);
        return new PurgeReport(superseded.Count + orphans, 0, freed);
    }
}

/// <summary>Lists the catalogue items whose files are missing — what the user reviews before removing them.</summary>
/// <param name="reports">Report read model.</param>
public sealed class ListMissingItemsHandler(IReportReadModel reports)
{
    /// <summary>Loads the list.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Every missing item, ordered by library and title.</returns>
    public Task<IReadOnlyList<MissingItemLine>> HandleAsync(CancellationToken cancellationToken) => reports.GetMissingItemsAsync(cancellationToken);
}

/// <summary>Removes exactly the missing items the user saw and confirmed.</summary>
/// <param name="ItemIds">The confirmed items (from <see cref="ListMissingItemsHandler"/>).</param>
public sealed record PurgeMissingItemsCommand(IReadOnlyCollection<MediaItemId> ItemIds);

/// <summary>
/// Removes catalogue items whose files are missing ("not deleted until the user purges"), with their analyses and
/// frames — only the items the user saw in the list and confirmed, never automatically. An item that is no longer
/// missing (a rescan found it again) is skipped. The rows are deleted first (only items still missing), then the frame folders
/// of the items that are really gone. A job running in this process is suspended meanwhile and resumes afterwards. The media
/// libraries are never touched (Rule #1).
/// </summary>
/// <param name="reports">Report read model.</param>
/// <param name="items">Item repository.</param>
/// <param name="frames">The frame store.</param>
/// <param name="gate">The job pipeline gate.</param>
/// <param name="logger">Logger.</param>
/// <param name="bitrateLinks">Which film a graph belongs to (read before the items go — removing an item empties its replacement records).</param>
/// <param name="bitrateKeeper">The bitrate graphs: a film replaced under another name keeps them (moved to the new item), the others go with
/// their items.</param>
public sealed class PurgeMissingItemsHandler(
    IReportReadModel reports, IMediaItemRepository items, IFrameStore frames, IJobPipelineGate gate, ILogger<PurgeMissingItemsHandler> logger,
    Bitrate.BitrateFilmLinksReader? bitrateLinks = null, Bitrate.BitrateGraphKeeper? bitrateKeeper = null)
{
    /// <summary>Purges.</summary>
    /// <param name="command">The confirmed items.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The report.</returns>
    /// <exception cref="InvalidOperationException">Another process runs the job pipeline.</exception>
    public async Task<PurgeReport> HandleAsync(PurgeMissingItemsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var confirmed = command.ItemIds.ToHashSet();
        if (confirmed.Count == 0)
        {
            return new PurgeReport(0, 0, 0);
        }

        using var hold = await gate.SuspendAndHoldExclusiveAsync(cancellationToken).ConfigureAwait(false)
                         ?? throw new InvalidOperationException(StorageMessages.JobRunning);
        var missing = (await reports.GetMissingItemsAsync(cancellationToken).ConfigureAwait(false))
            .Where(m => confirmed.Contains(m.ItemId))
            .ToList();
        if (missing.Count == 0)
        {
            logger.LogInformation("None of the {Confirmed} confirmed items is still missing; nothing removed", confirmed.Count);
            return new PurgeReport(0, 0, 0);
        }

        var analyses = await reports.GetMissingItemAnalysesAsync(cancellationToken).ConfigureAwait(false);
        var libraries = missing.Select(m => m.LibraryId).Distinct().ToList();
        var before = libraries.Sum(frames.GetLibraryUsageBytes);
        var ids = missing.Select(m => m.ItemId).ToList();
        var links = bitrateLinks is null ? null : await bitrateLinks.ReadAsync(cancellationToken).ConfigureAwait(false);
        var removed = await items.DeleteMissingAsync(ids, cancellationToken).ConfigureAwait(false);
        var stillThere = await reports.GetExistingItemIdsAsync(ids, cancellationToken).ConfigureAwait(false);
        var gone = missing.Where(m => !stillThere.Contains(m.ItemId)).ToList();
        foreach (var line in gone)
        {
            frames.DeleteItem(line.LibraryId, line.ItemId);
            logger.LogInformation("Removed missing item {Title} ({Library}, {Folder}) on the user's confirmation", line.DisplayTitle, line.LibraryName, line.AbsoluteFolder);
        }

        var freed = Math.Max(0, before - libraries.Sum(frames.GetLibraryUsageBytes));
        var goneIds = gone.Select(g => g.ItemId).ToHashSet();
        if (bitrateKeeper is not null && links is not null && goneIds.Count > 0)
        {
            await bitrateKeeper.HandleRemovedItemsAsync(goneIds, links, cancellationToken).ConfigureAwait(false);
        }

        var purgedAnalyses = analyses.Count(a => goneIds.Contains(a.ItemId));
        logger.LogInformation("Purged {Items} of {Confirmed} confirmed missing items with {Analyses} analyses ({Bytes} bytes of frames); media files untouched",
            removed, confirmed.Count, purgedAnalyses, freed);
        return new PurgeReport(purgedAnalyses, removed, freed);
    }
}

/// <summary>Messages of the storage tools.</summary>
public static class StorageMessages
{
    /// <summary>Error text when a purge is refused because another process runs the job pipeline.</summary>
    public const string JobRunning = "Another Kinorascope process (e.g. the probe console) runs analysis jobs; stop it before purging.";
}
