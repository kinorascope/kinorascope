using System.Globalization;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Jobs;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Jobs;

namespace Kinorascope.Application.Catalog;

/// <summary>Synchronises every enabled library with the disk and queues what changed for analysis.</summary>
/// <param name="AnalyseChanges">Queue new and changed items for analysis.</param>
/// <param name="WithAi">Include the AI stage (false when the Claude CLI is not available).</param>
/// <param name="StartJob">Start a newly created job here (false for the probe console, which exits after the sync).</param>
public sealed record SyncLibrariesCommand(bool AnalyseChanges = true, bool WithAi = true, bool StartJob = true);

/// <summary>Progress of a sync: the library being scanned and its scan progress.</summary>
/// <param name="LibraryName">Library name.</param>
/// <param name="Scan">Scan progress of that library.</param>
public sealed record SyncProgress(string LibraryName, ScanProgress Scan);

/// <summary>What the sync did with the new and changed items.</summary>
public enum SyncJobAction
{
    /// <summary>Nothing to analyse.</summary>
    None = 0,

    /// <summary>A new job was created and started.</summary>
    Created = 1,

    /// <summary>The items were added to the open job.</summary>
    AddedToOpenJob = 2,

    /// <summary>The items could not be queued (see the message).</summary>
    NotQueued = 3,

    /// <summary>The caller did not ask for an analysis.</summary>
    NotRequested = 4,
}

/// <summary>Result of one library in a sync.</summary>
/// <param name="LibraryId">Library.</param>
/// <param name="Name">Library name.</param>
/// <param name="Scan">The scan report, or <see langword="null"/> when the library could not be scanned.</param>
/// <param name="Error">Why the library could not be scanned (e.g. the drive is not connected).</param>
/// <param name="MissingTotal">Items of the library that are hidden as missing after the sync (newly and earlier).</param>
public sealed record LibrarySyncLine(LibraryId LibraryId, string Name, ScanReport? Scan, string? Error, int MissingTotal)
{
    /// <summary>
    /// Gets a value indicating whether this sync found an unusually large share of the library missing — more likely a drive or
    /// folder problem than deleted films, so the user should check before removing anything.
    /// </summary>
    public bool LooksLikeDriveProblem => Scan is { } scan && SyncPolicy.IsSuspiciousMissingShare(scan.MissingItems, scan.PresentBefore);
}

/// <summary>Summary of a sync.</summary>
/// <param name="Libraries">One line per enabled library.</param>
/// <param name="JobAction">What happened with the new and changed items.</param>
/// <param name="JobName">The job that analyses them.</param>
/// <param name="QueuedItems">Items queued for analysis (after series sampling).</param>
/// <param name="JobMessage">Why nothing was queued, or a note about the open job.</param>
public sealed record SyncReport(
    IReadOnlyList<LibrarySyncLine> Libraries,
    SyncJobAction JobAction,
    string? JobName,
    int QueuedItems,
    string? JobMessage)
{
    /// <summary>Gets the number of new items.</summary>
    public int NewItems => Libraries.Sum(l => l.Scan?.NewItems ?? 0);

    /// <summary>Gets a value indicating whether every library was read and nothing changed since the last sync.</summary>
    public bool NoChanges => Libraries.Count > 0 && Libraries.All(l => l.Error is null && l.Scan is { NoChanges: true });

    /// <summary>Gets the number of items whose files changed.</summary>
    public int ChangedItems => Libraries.Sum(l => l.Scan?.ChangedItems ?? 0);

    /// <summary>Gets the number of items this sync did not find any more.</summary>
    public int NewlyMissing => Libraries.Sum(l => l.Scan?.MissingItems ?? 0);

    /// <summary>Gets the number of items hidden as missing after the sync; they are removed only when the user confirms.</summary>
    public int MissingTotal => Libraries.Sum(l => l.MissingTotal);

    /// <summary>Gets the number of items in folders that could not be read (kept as they were).</summary>
    public int UnreadableItems => Libraries.Sum(l => l.Scan?.UnreadableItems ?? 0);

    /// <summary>Gets the films that were never analysed and are queued with the changes.</summary>
    public int Unanalysed => Libraries.Sum(l => l.Scan?.UnanalysedItemIds.Count ?? 0);

    /// <summary>Gets the replaced items whose earlier decision was cleared.</summary>
    public int ClearedDecisions => Libraries.Sum(l => l.Scan?.ClearedDecisionIds.Count ?? 0);

    /// <summary>Gets a value indicating whether a library looks like a drive problem.</summary>
    public bool HasDriveWarning => Libraries.Any(l => l.LooksLikeDriveProblem);

    /// <summary>Gets the films and episodes found replaced by files of another size.</summary>
    public int Replacements => Libraries.Sum(l => l.Scan?.Replacements ?? 0);

    /// <summary>Gets the space the replacements saved.</summary>
    public long SavedBytes => Libraries.Sum(l => l.Scan?.SavedBytes ?? 0);

    /// <summary>Gets the files left unread because FFprobe was not found (read by the next sync once it is there).</summary>
    public int NotProbed => Libraries.Sum(l => l.Scan?.NotProbed ?? 0);
}

/// <summary>Pure rules of the library sync.</summary>
public static class SyncPolicy
{
    /// <summary>Share of a library that, when missing at once, suggests a drive problem.</summary>
    public const double SuspiciousMissingShare = 0.2;

    /// <summary>Minimum number of missing items before the share is considered.</summary>
    public const int SuspiciousMissingMinimum = 10;

    /// <summary>Returns whether a scan found suspiciously many items missing.</summary>
    /// <param name="missing">Items the scan did not find any more.</param>
    /// <param name="presentBefore">Items present before the scan.</param>
    /// <returns><see langword="true"/> when the user should check the drive first.</returns>
    public static bool IsSuspiciousMissingShare(int missing, int presentBefore) =>
        missing >= SuspiciousMissingMinimum && missing > presentBefore * SuspiciousMissingShare;
}

/// <summary>
/// Handles <see cref="SyncLibrariesCommand"/> (the "Sync libraries" button): scans every enabled library (read-only, Rule #1),
/// then queues the new and changed items for analysis — in a new job, or in the open one (one job at a time). Nothing is
/// deleted: items whose files are gone are only hidden as missing, and their removal from the catalogue is a separate,
/// confirmed action of the user. A job running in this process is suspended for the sync and resumes afterwards.
/// </summary>
public sealed class SyncLibrariesHandler(
    ILibraryRepository libraries,
    ScanLibraryHandler scanner,
    PlanJobHandler planner,
    CreateJobHandler creator,
    IAnalysisJobRepository jobs,
    ICatalogReadModel catalog,
    IJobPipelineGate gate,
    IJobStarter starter,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<SyncLibrariesHandler> logger)
{
    /// <summary>Error code when another process runs the job pipeline.</summary>
    public const string RunsElsewhereCode = "Sync.RunsElsewhere";

    /// <summary>Message when the open job cannot take the items because it does not capture frames and assess them.</summary>
    public const string OpenJobStagesMessage = "The open job does not capture and assess items; analyse the new items when it has finished.";

    /// <summary>Returns the name of a job created by a sync.</summary>
    /// <param name="localNow">Local time of the sync.</param>
    /// <returns>The name.</returns>
    public static string JobName(DateTime localNow) =>
        "Library changes — " + localNow.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Runs the sync.</summary>
    /// <param name="command">The command.</param>
    /// <param name="progress">Progress receiver.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The report, or why the sync could not run.</returns>
    public async Task<Result<SyncReport>> HandleAsync(SyncLibrariesCommand command, IProgress<SyncProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        AnalysisJobId? toStart = null;
        SyncReport report;
        using (var hold = await gate.SuspendAndHoldExclusiveAsync(cancellationToken).ConfigureAwait(false))
        {
            if (hold is null)
            {
                return Result.Failure<SyncReport>(new Error(RunsElsewhereCode,
                    "Another Kinorascope process (for example under another Windows user) runs analysis jobs; stop it before syncing the libraries."));
            }

            logger.LogInformation("Library sync started");
            var lines = await ScanAllAsync(progress, cancellationToken).ConfigureAwait(false);
            var changed = lines
                .Where(l => l.Scan is not null)
                .SelectMany(l => l.Scan!.NewItemIds.Concat(l.Scan.ChangedItemIds).Concat(l.Scan.UnanalysedItemIds))
                .Distinct()
                .ToList();

            (SyncJobAction Action, string? Name, int Queued, string? Message, AnalysisJobId? Created) queued = !command.AnalyseChanges
                ? (SyncJobAction.NotRequested, null, 0, null, null)
                : changed.Count == 0
                    ? (SyncJobAction.None, null, 0, null, null)
                    : await QueueAsync(changed, command.WithAi, cancellationToken).ConfigureAwait(false);
            toStart = queued.Created;
            report = new SyncReport(lines, queued.Action, queued.Name, queued.Queued, queued.Message);
        }

        if (toStart is { } jobId && command.StartJob)
        {
            await starter.StartAsync(jobId, cancellationToken).ConfigureAwait(false);
        }

        logger.LogInformation(
            "Library sync finished: {New} new, {Changed} changed, {Unanalysed} never analysed, {Missing} newly missing ({MissingTotal} hidden as missing), {Unreadable} in unreadable folders; analysis: {Action} {Queued} items {JobName}",
            report.NewItems, report.ChangedItems, report.Unanalysed, report.NewlyMissing, report.MissingTotal, report.UnreadableItems, report.JobAction, report.QueuedItems, report.JobName);
        return Result.Success(report);
    }

    private async Task<List<LibrarySyncLine>> ScanAllAsync(IProgress<SyncProgress>? progress, CancellationToken cancellationToken)
    {
        var all = await libraries.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var enabled = all.Where(l => l.IsEnabled)
            .OrderByDescending(l => l.AnalysisPolicy.Priority)
            .ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(l => (l.Id, l.Name))
            .ToList();

        var scans = new List<(LibraryId Id, string Name, ScanReport? Scan, string? Error)>();
        foreach (var (id, name) in enabled)
        {
            // One library at a time; tracking is cleared so a large catalogue is not held in memory three times.
            unitOfWork.ClearTracking();
            var relay = progress is null ? null : new Relay(p => progress.Report(new SyncProgress(name, p)));
            var result = await scanner.HandleAsync(new ScanLibraryCommand(id), relay, cancellationToken).ConfigureAwait(false);
            if (result.IsFailure)
            {
                logger.LogWarning("Library {LibraryName} was not synchronised: {Error}", name, result.Error!.Message);
            }

            scans.Add((id, name, result.IsSuccess ? result.Value : null, result.Error?.Message));
        }

        unitOfWork.ClearTracking();
        var missing = (await catalog.GetLibrarySummariesAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(s => s.Id, s => s.MissingCount);
        return scans.Select(s => new LibrarySyncLine(s.Id, s.Name, s.Scan, s.Error, missing.GetValueOrDefault(s.Id))).ToList();
    }

    private async Task<(SyncJobAction, string?, int, string?, AnalysisJobId?)> QueueAsync(
        IReadOnlyList<MediaItemId> itemIds, bool withAi, CancellationToken cancellationToken)
    {
        unitOfWork.ClearTracking();
        var open = await jobs.GetOpenAsync(cancellationToken).ConfigureAwait(false);
        if (open is null)
        {
            var name = JobName(clock.UtcNow.ToLocalTime());
            var stages = JobStages.Probe | JobStages.Capture | (withAi ? JobStages.Ai : JobStages.None);
            var created = await creator.HandleAsync(
                new JobRequest(name, [], itemIds, stages, JobOptions.Default, ApplySampling: true), cancellationToken).ConfigureAwait(false);
            if (created.IsSuccess)
            {
                return (SyncJobAction.Created, name, created.Value.Plan.Items.Count, null, created.Value.JobId);
            }

            // An empty scope means nothing is analysable yet (e.g. the new files could not be probed).
            return created.Error!.Code == CreateJobHandler.EmptyScopeCode
                ? (SyncJobAction.None, null, 0, created.Error.Message, null)
                : (SyncJobAction.NotQueued, null, 0, created.Error.Message, null);
        }

        if (!open.Stages.HasFlag(JobStages.Capture) || (withAi && !open.Stages.HasFlag(JobStages.Ai)))
        {
            return (SyncJobAction.NotQueued, open.Name, 0, OpenJobStagesMessage, null);
        }

        var plan = await planner.HandleAsync(
            new JobRequest(open.Name, [], itemIds, open.Stages, open.Options, ApplySampling: true), cancellationToken).ConfigureAwait(false);
        unitOfWork.ClearTracking();
        var job = await jobs.GetAsync(open.Id, cancellationToken).ConfigureAwait(false);
        if (job is null || !job.IsOpen)
        {
            return (SyncJobAction.NotQueued, open.Name, 0, "The open job finished during the sync; sync again to analyse the new items.", null);
        }

        var count = job.Enqueue(plan.Items, clock.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("{Count} new or changed items added to the open job {JobName} ({Status})", count, job.Name, job.Status);

        // A job paused by the user stays paused; a running one resumes by itself after the sync.
        var note = job.Status == JobStatus.Paused ? job.StatusReason : null;
        return (SyncJobAction.AddedToOpenJob, job.Name, count, note, null);
    }

    /// <summary>Forwards progress synchronously (no synchronisation context capture on a worker thread).</summary>
    private sealed class Relay(Action<ScanProgress> report) : IProgress<ScanProgress>
    {
        public void Report(ScanProgress value) => report(value);
    }
}
