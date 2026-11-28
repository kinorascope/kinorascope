using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Jobs;

namespace Kinorascope.Application.Jobs;

/// <summary>One job of the job history (Analysis page).</summary>
/// <param name="Id">Job id.</param>
/// <param name="Name">Job name.</param>
/// <param name="Status">Status.</param>
/// <param name="Stages">Stages.</param>
/// <param name="CreatedAtUtc">Creation time.</param>
/// <param name="FinishedAtUtc">Completion or cancellation time.</param>
/// <param name="Total">Queue length.</param>
/// <param name="Done">Done entries.</param>
/// <param name="Failed">Failed entries.</param>
/// <param name="Skipped">Skipped entries.</param>
/// <param name="StatusReason">Reason of a pause or failure.</param>
public sealed record JobHistoryLine(
    AnalysisJobId Id,
    string Name,
    JobStatus Status,
    JobStages Stages,
    DateTime CreatedAtUtc,
    DateTime? FinishedAtUtc,
    int Total,
    int Done,
    int Failed,
    int Skipped,
    string? StatusReason);

/// <summary>One queue entry with its item title (failed items list, job details).</summary>
/// <param name="ItemId">The item.</param>
/// <param name="Title">Display title (episode code for series).</param>
/// <param name="State">Entry state.</param>
/// <param name="Outcome">Outcome or error text.</param>
/// <param name="Attempts">Attempts so far.</param>
/// <param name="UpdatedAtUtc">Last change.</param>
public sealed record JobEntryLine(MediaItemId ItemId, string Title, QueueEntryState State, string? Outcome, int Attempts, DateTime? UpdatedAtUtc);

/// <summary>Read-only queries over analysis jobs (no aggregate loading).</summary>
public interface IJobReadModel
{
    /// <summary>Returns the most recent jobs with their entry counts, newest first.</summary>
    /// <param name="count">Maximum number.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The history.</returns>
    Task<IReadOnlyList<JobHistoryLine>> GetHistoryAsync(int count, CancellationToken cancellationToken);

    /// <summary>Returns entries of a job in a state, most recently changed first.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="state">The state.</param>
    /// <param name="count">Maximum number.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The entries.</returns>
    Task<IReadOnlyList<JobEntryLine>> GetEntriesAsync(AnalysisJobId jobId, QueueEntryState state, int count, CancellationToken cancellationToken);

    /// <summary>Returns the stored state of the newest open job (counts computed in SQL, not running here), if any.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The snapshot, or <see langword="null"/>.</returns>
    Task<JobSnapshot?> GetOpenSnapshotAsync(CancellationToken cancellationToken);

    /// <summary>Returns the stored state of a job.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The snapshot, or <see langword="null"/>.</returns>
    Task<JobSnapshot?> GetSnapshotAsync(AnalysisJobId jobId, CancellationToken cancellationToken);

    /// <summary>Returns the stored state of the newest job (open or finished), if any.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The snapshot, or <see langword="null"/>.</returns>
    Task<JobSnapshot?> GetLatestSnapshotAsync(CancellationToken cancellationToken);
}

/// <summary>State of the Analysis page: the current job (running, open or just finished) and the history.</summary>
/// <param name="Current">The current job, or <see langword="null"/>.</param>
/// <param name="History">Recent jobs.</param>
/// <param name="Failures">Failed entries of the current job (newest first).</param>
public sealed record JobOverview(JobSnapshot? Current, IReadOnlyList<JobHistoryLine> History, IReadOnlyList<JobEntryLine> Failures);

/// <summary>
/// Loads the Analysis page state: the live snapshot while this process runs the job, otherwise the stored state of
/// the open job — or of the newest finished job, so that its failed items stay retryable after a restart. Counts
/// come from SQL; the job aggregate is never loaded for the page.
/// </summary>
/// <param name="readModel">Job read model.</param>
/// <param name="runner">The job runner (live snapshot).</param>
public sealed class GetJobOverviewHandler(IJobReadModel readModel, JobRunner runner)
{
    /// <summary>Jobs shown in the history.</summary>
    public const int HistorySize = 20;

    /// <summary>Failed entries shown for the current job.</summary>
    public const int FailureListSize = 100;

    /// <summary>Loads the overview.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The overview.</returns>
    public async Task<JobOverview> HandleAsync(CancellationToken cancellationToken)
    {
        var current = runner.IsRunning ? runner.Snapshot : null;
        current ??= await readModel.GetOpenSnapshotAsync(cancellationToken).ConfigureAwait(false)
                    ?? await readModel.GetLatestSnapshotAsync(cancellationToken).ConfigureAwait(false);

        var history = await readModel.GetHistoryAsync(HistorySize, cancellationToken).ConfigureAwait(false);
        var failures = current is null || current.Failed == 0
            ? []
            : await readModel.GetEntriesAsync(current.JobId, QueueEntryState.Failed, FailureListSize, cancellationToken).ConfigureAwait(false);
        return new JobOverview(current, history, failures);
    }

    /// <summary>Display name of an item in job lists: the episode code for series, otherwise the title with the year.</summary>
    /// <param name="title">Title.</param>
    /// <param name="episode">Episode info, if any.</param>
    /// <returns>The display name.</returns>
    public static string DisplayName(TitleInfo title, EpisodeInfo? episode)
    {
        ArgumentNullException.ThrowIfNull(title);
        return episode is { SeasonNumber: not null } e ? $"{e.ShowTitle} {e.Code}" : title.DisplayTitle;
    }
}

/// <summary>
/// Cross-process lock of the job runner: the desktop app and the probe console share one database, and only one process
/// may run the job pipeline at a time.
/// </summary>
public interface IJobRunnerLock
{
    /// <summary>Tries to take the lock.</summary>
    /// <returns>The lock handle (dispose to release), or <see langword="null"/> when another process holds it.</returns>
    IDisposable? TryAcquire();
}

/// <summary>
/// Lets a catalogue-wide write (rescore, purge, library sync) run only while no job pipeline runs — here or in another
/// process — and keeps the pipeline from starting meanwhile. Implemented by <see cref="JobRunner"/>.
/// </summary>
public interface IJobPipelineGate
{
    /// <summary>Takes the pipeline for an exclusive operation.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The hold (dispose to release), or <see langword="null"/> when a job pipeline runs.</returns>
    Task<IDisposable?> TryHoldExclusiveAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Takes the pipeline for an operation that should not wait for a running job (library sync): a pipeline running in this
    /// process is stopped first — its job keeps its status, in-flight items return to the queue and the housekeeping tick
    /// resumes it after the hold.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The hold (dispose to release), or <see langword="null"/> when another process runs the pipeline.</returns>
    Task<IDisposable?> SuspendAndHoldExclusiveAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Pauses the job pipeline of this process while a re-encode runs: a running pipeline is stopped (its job keeps its status
    /// and the housekeeping tick resumes it after the hold), no job starts meanwhile. Takes no process lock, so a library sync or
    /// rescore still works during an encode.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The hold (dispose to release).</returns>
    Task<IDisposable> SuspendForTranscodeAsync(CancellationToken cancellationToken);
}

/// <summary>Starts a stored job in the background. Implemented by <see cref="JobRunner"/>.</summary>
public interface IJobStarter
{
    /// <summary>Starts (or resumes) a job.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="false"/> when a job already runs here or another process runs jobs.</returns>
    Task<bool> StartAsync(AnalysisJobId jobId, CancellationToken cancellationToken);
}

