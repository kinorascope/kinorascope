using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Usage;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Jobs;

namespace Kinorascope.Application.Jobs;

/// <summary>Kind of a live-log line of the job monitor.</summary>
public enum JobLogKind
{
    /// <summary>An item finished normally.</summary>
    Done = 0,

    /// <summary>An item was flagged (CAM/TS suspect, decode problem).</summary>
    Flagged = 1,

    /// <summary>An item failed.</summary>
    Failed = 2,

    /// <summary>A job-level event (started, paused, resumed, completed).</summary>
    Job = 3,
}

/// <summary>One line of the live log.</summary>
/// <param name="AtUtc">Time.</param>
/// <param name="Kind">Kind.</param>
/// <param name="Title">Item or job name.</param>
/// <param name="Message">Outcome text.</param>
public sealed record JobLogEntry(DateTime AtUtc, JobLogKind Kind, string Title, string Message);

/// <summary>Live state of a job for the Analysis page.</summary>
/// <param name="JobId">Job id.</param>
/// <param name="Name">Job name.</param>
/// <param name="Status">Status.</param>
/// <param name="StatusReason">Why it is paused / failed.</param>
/// <param name="ResumeAtUtc">Auto-resume time of a quota pause.</param>
/// <param name="Stages">Stages of the job.</param>
/// <param name="Total">Queue length.</param>
/// <param name="Captured">Entries that completed the capture stage.</param>
/// <param name="Assessed">Entries that completed the AI stage.</param>
/// <param name="Done">Finished entries.</param>
/// <param name="Failed">Failed entries.</param>
/// <param name="Skipped">Skipped entries.</param>
/// <param name="InProgress">Entries in progress.</param>
/// <param name="IsRunning">Whether the pipeline is running in this process.</param>
/// <param name="CaptureItemsPerMinute">Measured capture throughput.</param>
/// <param name="AiItemsPerMinute">Measured AI throughput.</param>
/// <param name="FinishedItemsPerMinute">Measured rate of finished entries (basis of the ETA).</param>
/// <param name="CurrentItem">Item the AI stage works on.</param>
public sealed record JobSnapshot(
    AnalysisJobId JobId,
    string Name,
    JobStatus Status,
    string? StatusReason,
    DateTime? ResumeAtUtc,
    JobStages Stages,
    int Total,
    int Captured,
    int Assessed,
    int Done,
    int Failed,
    int Skipped,
    int InProgress,
    bool IsRunning,
    double? CaptureItemsPerMinute,
    double? AiItemsPerMinute,
    double? FinishedItemsPerMinute,
    string? CurrentItem)
{
    /// <summary>Gets the number of finished entries (done, failed, skipped).</summary>
    public int Finished => Done + Failed + Skipped;

    /// <summary>Gets a value indicating whether the job can still do work.</summary>
    public bool IsOpen => Status is JobStatus.Pending or JobStatus.Running or JobStatus.Paused or JobStatus.PausedByQuota;

    /// <summary>Gets the estimated remaining time from the measured finish rate (quota pauses not included).</summary>
    public TimeSpan? EstimatedRemaining => FinishedItemsPerMinute is > 0 && Total > Finished
        ? TimeSpan.FromMinutes((Total - Finished) / FinishedItemsPerMinute.Value)
        : null;

    /// <summary>Creates a snapshot of a job.</summary>
    /// <param name="job">The job.</param>
    /// <param name="isRunning">Whether the pipeline runs.</param>
    /// <param name="captureRate">Capture throughput.</param>
    /// <param name="aiRate">AI throughput.</param>
    /// <param name="finishRate">Rate of finished entries.</param>
    /// <param name="currentItem">Current AI item.</param>
    /// <returns>The snapshot.</returns>
    public static JobSnapshot Of(AnalysisJob job, bool isRunning, double? captureRate, double? aiRate, double? finishRate, string? currentItem)
    {
        ArgumentNullException.ThrowIfNull(job);
        return new JobSnapshot(
            job.Id, job.Name, job.Status, job.StatusReason, job.ResumeAtUtc, job.Stages, job.Entries.Count,
            job.CountWithStage(JobStages.Capture), job.CountWithStage(JobStages.Ai), job.CountInState(QueueEntryState.Done),
            job.CountInState(QueueEntryState.Failed), job.CountInState(QueueEntryState.Skipped), job.CountInState(QueueEntryState.InProgress),
            isRunning, captureRate, aiRate, finishRate, currentItem);
    }
}

/// <summary>
/// Runs analysis jobs unattended (Phase 5): a bounded pipeline <c>capture → AI → score</c> with several capture
/// workers (limited per physical disk by the capture handler) and <c>Claude.Workers</c> AI workers behind the Quota Guard.
/// One coordinator owns the job aggregate and persists every state change, so a crash or restart resumes the queue.
/// A stop (pause, cancel, exit, quota) cancels the pipeline, waits for every worker and re-queues the in-flight items — a
/// cancelled AI or FFmpeg call never counts as a failure. A quota pause auto-resumes after the reset; while it
/// waits, the runner <em>captures ahead</em> (frames for the items that still need them, no AI), because the quota — not the
/// capture — is the bottleneck of a multi-day run. Only one process runs jobs at a time (<see cref="IJobRunnerLock"/>).
/// </summary>
public sealed class JobRunner(IServiceScopeFactory scopeFactory, ISettingsStore settings, IClock clock, IJobRunnerLock processLock, ILogger<JobRunner> logger)
    : IJobPipelineGate, IJobStarter
{
    /// <summary>Capture workers (each item is still limited per physical disk by the disk limiter).</summary>
    public const int CaptureWorkers = 2;

    /// <summary>Lines kept in the live log.</summary>
    public const int LogCapacity = 300;

    /// <summary>Error text when a job is changed while another process runs the pipeline.</summary>
    public const string RunsElsewhereMessage = "The job runs in another Kinorascope process (for example under another Windows user); control it there.";

    /// <summary>Error text when a closed job would be reopened while another job is open.</summary>
    public const string AnotherJobOpenMessage = "Another job is open (running or paused); let it finish or cancel it first — one job at a time.";

    /// <summary>
    /// Least time between two early ends of a quota pause: a provider limit that the latest snapshot does not show would
    /// otherwise cost a ping and a refused call on every tick.
    /// </summary>
    public static readonly TimeSpan EarlyResumeInterval = TimeSpan.FromMinutes(10);

    private readonly SemaphoreSlim _control = new(1, 1);
    private readonly SemaphoreSlim _lockGate = new(1, 1);
    private readonly Lock _publishGate = new();
    private readonly Queue<JobLogEntry> _log = new();
    private readonly RateMeter _captureRate = new();
    private readonly RateMeter _aiRate = new();
    private readonly RateMeter _finishRate = new();
    private CancellationTokenSource? _runCancellation;
    private Task? _runTask;
    private StopRequest _stopRequest;
    private string? _stopReason;
    private JobSnapshot? _snapshot;
    private string? _currentItem;
    private bool _captureOnly;
    private DateTime _captureAheadBlockedUntilUtc;
    private int _exclusiveHolds;
    private int _transcodeHolds;
    private AnalysisJobId? _startAfterTranscode;
    private DateTime? _earlyResumeTriedUtc;

    private enum StopRequest
    {
        None = 0,
        Pause = 1,
        Cancel = 2,
        Shutdown = 3,
        Yield = 4,
    }

    private static int Strength(StopRequest request) => request switch
    {
        StopRequest.Cancel => 4,
        StopRequest.Pause => 3,
        StopRequest.Shutdown => 2,
        StopRequest.Yield => 1,
        _ => 0,
    };

    private enum ResultKind
    {
        StageDone = 0,
        Done = 1,
        Flagged = 2,
        Failed = 3,
        QuotaStop = 4,
        Requeue = 5,
        Skipped = 6,
    }

    /// <summary>Raised (on a worker thread) whenever the job state changes.</summary>
    public event EventHandler<JobSnapshot>? Changed;

    /// <summary>Raised (on a worker thread) for every live-log line.</summary>
    public event EventHandler<JobLogEntry>? Logged;

    /// <summary>Gets a value indicating whether a job pipeline runs in this process.</summary>
    public bool IsRunning => _runTask is { IsCompleted: false };

    /// <summary>Gets a value indicating whether the pipeline captures ahead during a quota pause (no AI).</summary>
    public bool IsCapturingAhead => IsRunning && _captureOnly;

    /// <summary>Gets the latest snapshot of the current (or last) job.</summary>
    public JobSnapshot? Snapshot
    {
        get
        {
            lock (_publishGate)
            {
                return _snapshot;
            }
        }
    }

    /// <summary>Gets the recent live-log lines, oldest first.</summary>
    public IReadOnlyList<JobLogEntry> RecentLog
    {
        get
        {
            lock (_log)
            {
                return _log.ToArray();
            }
        }
    }

    /// <summary>Gets a value indicating whether another process (app or probe) holds the runner lock.</summary>
    public bool IsLockedByAnotherProcess { get; private set; }

    /// <summary>Error text when a job change is refused because a catalogue-wide operation holds the pipeline.</summary>
    public const string BusyMessage = "A rescore, purge or library sync is running; try again in a moment.";

    /// <summary>Why a job does not start while a re-encode runs.</summary>
    public const string TranscodeBusyMessage = "A re-encode or an Analyse & suggest is running; the job starts when it finishes.";

    /// <summary>Gets a value indicating whether a re-encode holds the pipeline (the job waits).</summary>
    public bool IsHeldByTranscode => Volatile.Read(ref _transcodeHolds) > 0;

    /// <inheritdoc />
    public async Task<IDisposable> SuspendForTranscodeAsync(CancellationToken cancellationToken)
    {
        // Counted first: from here on neither the tick nor a start begins a pipeline; a run already published is stopped (its job
        // keeps its status, so the tick resumes it after the hold). Unlike the exclusive holds this takes no process lock — a
        // library sync or rescore can still run during an encode.
        Interlocked.Increment(ref _transcodeHolds);
        try
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                await _lockGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                var running = IsRunning;
                _lockGate.Release();
                if (!running)
                {
                    break;
                }

                logger.LogInformation("The job pipeline pauses while a re-encode runs; the job resumes afterwards");
                Log(JobLogKind.Job, Snapshot?.Name ?? "Job", "Paused while a re-encode runs — resumes afterwards.");
                await StopAsync(StopRequest.Yield, null).ConfigureAwait(false);
            }

            return new TranscodeHold(this);
        }
        catch
        {
            Interlocked.Decrement(ref _transcodeHolds);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<IDisposable?> TryHoldExclusiveAsync(CancellationToken cancellationToken)
    {
        await _lockGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsRunning)
            {
                return null;
            }

            var handle = processLock.TryAcquire();
            if (handle is null)
            {
                return null;
            }

            Interlocked.Increment(ref _exclusiveHolds);
            return new ExclusiveHold(this, handle);
        }
        finally
        {
            _lockGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IDisposable?> SuspendAndHoldExclusiveAsync(CancellationToken cancellationToken)
    {
        // Counted first: from here on neither the tick nor a start can begin a pipeline, so the stop below is final.
        Interlocked.Increment(ref _exclusiveHolds);
        IDisposable? hold = null;
        try
        {
            // A start that passed its check just before the hold was counted can still publish a run: stop that one as well.
            for (var attempt = 0; attempt < 3 && hold is null; attempt++)
            {
                if (IsRunning)
                {
                    logger.LogInformation("The job pipeline stops for a catalogue-wide operation; the job resumes afterwards");
                    Log(JobLogKind.Job, Snapshot?.Name ?? "Job", "Suspended for a library sync or purge — resumes afterwards.");
                    await StopAsync(StopRequest.Yield, null).ConfigureAwait(false);
                }

                await _lockGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (IsRunning)
                    {
                        continue;
                    }

                    var handle = processLock.TryAcquire();
                    if (handle is null)
                    {
                        IsLockedByAnotherProcess = true;
                        return null;
                    }

                    hold = new ExclusiveHold(this, handle);
                }
                finally
                {
                    _lockGate.Release();
                }
            }

            return hold;
        }
        finally
        {
            if (hold is null)
            {
                Interlocked.Decrement(ref _exclusiveHolds);
            }
        }
    }

    /// <summary>Starts (or resumes) a job in the background.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="false"/> when a job is already running here or another process runs jobs.</returns>
    public Task<bool> StartAsync(AnalysisJobId jobId, CancellationToken cancellationToken) => StartCoreAsync(jobId, false, null, cancellationToken);

    /// <summary>Pauses the running job (in-flight items are re-queued) and waits until the pipeline stopped.</summary>
    /// <param name="reason">Why it pauses; <see langword="null"/> for a user pause.</param>
    /// <returns>A task.</returns>
    public Task PauseAsync(string? reason = null) => StopAsync(StopRequest.Pause, reason);

    /// <summary>
    /// Pauses a job: the running pipeline is stopped, or a job waiting for the quota is switched to a user pause so that it
    /// does not auto-resume.
    /// </summary>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="reason">Why it pauses; <see langword="null"/> for a user pause.</param>
    /// <returns>A task.</returns>
    public async Task PauseJobAsync(AnalysisJobId jobId, CancellationToken cancellationToken, string? reason = null)
    {
        if (IsRunning && Snapshot?.JobId == jobId)
        {
            await PauseAsync(reason).ConfigureAwait(false);
            return;
        }

        await UpdateJobAsync(jobId, job =>
        {
            if (job.Status is JobStatus.PausedByQuota or JobStatus.Pending or JobStatus.Running)
            {
                job.Pause(clock.UtcNow, reason);
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Cancels the running job and waits until the pipeline stopped.</summary>
    /// <returns>A task.</returns>
    public Task CancelRunningAsync() => StopAsync(StopRequest.Cancel, null);

    /// <summary>
    /// Stops the pipeline because the application exits: in-flight items are re-queued and the job stays <c>Running</c>, so
    /// it resumes at the next start.
    /// </summary>
    /// <returns>A task.</returns>
    public Task ShutdownAsync() => StopAsync(StopRequest.Shutdown, null);

    /// <summary>Waits until the running pipeline (if any) has finished.</summary>
    /// <returns>A task.</returns>
    public Task WaitAsync() => _runTask ?? Task.CompletedTask;

    /// <summary>Cancels a job (running here or waiting). A job that already finished stays as it is.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the job was cancelled.</returns>
    public async Task<bool> CancelAsync(AnalysisJobId jobId, CancellationToken cancellationToken)
    {
        if (IsRunning && Snapshot?.JobId == jobId)
        {
            await CancelRunningAsync().ConfigureAwait(false);
            return true;
        }

        var cancelled = false;
        string? name = null;
        await UpdateJobAsync(jobId, job =>
        {
            name = job.Name;
            if (job.IsOpen)
            {
                job.Cancel(clock.UtcNow);
                cancelled = true;
            }
        }, cancellationToken).ConfigureAwait(false);
        if (cancelled)
        {
            Log(JobLogKind.Job, name ?? jobId.ToString(), "Cancelled.");
        }

        return cancelled;
    }

    /// <summary>
    /// Re-queues the failed entries of a job and starts it (manual retry). A completed job is reopened, but only when
    /// no other job is open (one job at a time).
    /// </summary>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of re-queued entries.</returns>
    /// <exception cref="InvalidOperationException">Another job is open, or another process runs the pipeline.</exception>
    public async Task<int> RetryFailedAsync(AnalysisJobId jobId, CancellationToken cancellationToken)
    {
        if (IsRunning)
        {
            return 0;
        }

        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var open = await scope.ServiceProvider.GetRequiredService<IJobReadModel>().GetOpenSnapshotAsync(cancellationToken).ConfigureAwait(false);
            if (open is not null && open.JobId != jobId)
            {
                throw new InvalidOperationException(AnotherJobOpenMessage);
            }
        }

        var count = 0;
        await UpdateJobAsync(jobId, job => count = job.RetryFailed(clock.UtcNow), cancellationToken).ConfigureAwait(false);
        if (count > 0)
        {
            Log(JobLogKind.Job, Snapshot?.Name ?? jobId.ToString(), string.Format(CultureInfo.InvariantCulture, "{0} failed items re-queued.", count));
            await StartAsync(jobId, cancellationToken).ConfigureAwait(false);
        }

        return count;
    }

    /// <summary>
    /// Housekeeping, called periodically by the host (every 30 s): resumes a job interrupted by a crash or restart,
    /// auto-resumes a quota-paused job after its reset time — or earlier, as soon as the ceilings allow again — once a ping
    /// confirms the quota, captures ahead while the quota is exhausted, and refreshes the snapshot of a job that another
    /// process runs.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task TickAsync(CancellationToken cancellationToken)
    {
        if (IsRunning)
        {
            // Capture-ahead yields to the AI stage as soon as the quota pause is over (its time came, or the ceilings allow again).
            if (!_captureOnly)
            {
                return;
            }

            var due = Snapshot?.ResumeAtUtc is { } resumeAt && clock.UtcNow >= resumeAt;
            if (!due && !await QuotaAllowsEarlyResumeAsync(cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            logger.LogInformation("Quota pause over: capture-ahead yields to the AI stage");
            await StopAsync(StopRequest.Yield, null).ConfigureAwait(false);
        }

        if (Volatile.Read(ref _exclusiveHolds) > 0 || Volatile.Read(ref _transcodeHolds) > 0)
        {
            return; // a rescore or a re-encode in this process holds the pipeline
        }

        bool lockedElsewhere;
        await _lockGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsRunning)
            {
                return; // a start won the race
            }

            using var probe = processLock.TryAcquire();
            lockedElsewhere = probe is null;
            IsLockedByAnotherProcess = lockedElsewhere;
        }
        finally
        {
            _lockGate.Release();
        }

        if (lockedElsewhere)
        {
            // Another process (the probe console or a second app instance) runs the pipeline: show its progress, no resume here.
            await PublishStoredAsync(null, cancellationToken).ConfigureAwait(false);
            return;
        }

        AnalysisJob? open;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            open = await scope.ServiceProvider.GetRequiredService<IAnalysisJobRepository>().GetOpenAsync(cancellationToken).ConfigureAwait(false);
        }

        if (open is null)
        {
            // The job shown may have been finished by another process meanwhile.
            if (Snapshot is { IsOpen: true } stale)
            {
                await PublishStoredAsync(stale.JobId, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        Publish(open, false);
        switch (open.Status)
        {
            case JobStatus.Pending or JobStatus.Paused when await TakeStartAfterTranscodeAsync(open.Id, cancellationToken).ConfigureAwait(false):
                logger.LogInformation("Starting job {JobName}, which waited for a re-encode or an analysis", open.Name);
                if (await StartCoreAsync(open.Id, false, open.Status, cancellationToken).ConfigureAwait(false))
                {
                    Log(JobLogKind.Job, open.Name, "Started after the re-encode or analysis.");
                }

                break;
            case JobStatus.Running:
                logger.LogInformation("Resuming job {JobName} that was interrupted (restart or crash)", open.Name);
                if (await StartCoreAsync(open.Id, false, JobStatus.Running, cancellationToken).ConfigureAwait(false))
                {
                    Log(JobLogKind.Job, open.Name, "Resumed after a restart.");
                }

                break;
            case JobStatus.PausedByQuota when open.ResumeAtUtc is { } resumeAt && clock.UtcNow >= resumeAt:
                await TryResumeAfterQuotaAsync(open, false, cancellationToken).ConfigureAwait(false);
                break;
            case JobStatus.PausedByQuota when await QuotaAllowsEarlyResumeAsync(cancellationToken).ConfigureAwait(false):
                _earlyResumeTriedUtc = clock.UtcNow;
                logger.LogInformation("Job {JobName} was to wait for the quota until {ResumeAt:u}; the ceilings allow work again",
                    open.Name, open.ResumeAtUtc);
                await TryResumeAfterQuotaAsync(open, true, cancellationToken).ConfigureAwait(false);
                break;
            case JobStatus.PausedByQuota when open.CountNeedingCapture() > 0 && clock.UtcNow >= _captureAheadBlockedUntilUtc:
                logger.LogInformation("Job {JobName} waits for the quota; capturing ahead for {Count} items", open.Name, open.CountNeedingCapture());
                await StartCoreAsync(open.Id, true, JobStatus.PausedByQuota, cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    /// <summary>Returns whether a start of the job was refused while a re-encode or analysis held the pipeline (and forgets it).</summary>
    private async Task<bool> TakeStartAfterTranscodeAsync(AnalysisJobId jobId, CancellationToken cancellationToken)
    {
        await _lockGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_startAfterTranscode != jobId)
            {
                return false;
            }

            _startAfterTranscode = null;
            return true;
        }
        finally
        {
            _lockGate.Release();
        }
    }

    private async Task<bool> StartCoreAsync(AnalysisJobId jobId, bool captureOnly, JobStatus? requiredStatus, CancellationToken cancellationToken)
    {
        await _control.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsRunning)
            {
                return false;
            }

            // The gate stays held until the run task is published, so a concurrent tick or job change sees IsRunning and
            // never mistakes this process's own lock for another process.
            await _lockGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref _exclusiveHolds) > 0)
                {
                    logger.LogInformation("Job {JobId} not started: {Reason}", jobId, BusyMessage);
                    return false;
                }

                if (Volatile.Read(ref _transcodeHolds) > 0)
                {
                    // A start asked for (by the user or a library sync) is kept: the tick starts the job when the hold ends (a sync's job
                    // once waited a day — only running and quota-paused jobs were resumed).
                    if (requiredStatus is null)
                    {
                        _startAfterTranscode = jobId;
                    }

                    logger.LogInformation("Job {JobId} not started: {Reason}", jobId, TranscodeBusyMessage);
                    return false;
                }

                var handle = processLock.TryAcquire();
                if (handle is null)
                {
                    if (!IsLockedByAnotherProcess)
                    {
                        logger.LogInformation("Job {JobId} not started: another Kinorascope process runs the job pipeline", jobId);
                    }

                    IsLockedByAnotherProcess = true;
                    return false;
                }

                IsLockedByAnotherProcess = false;
                _stopRequest = StopRequest.None;
                _stopReason = null;
                _captureOnly = captureOnly;
                _runCancellation?.Dispose();
                _runCancellation = new CancellationTokenSource();
                var token = _runCancellation.Token;
                _runTask = Task.Run(async () =>
                {
                    using (handle)
                    {
                        await RunAsync(jobId, captureOnly, requiredStatus, token).ConfigureAwait(false);
                    }
                }, CancellationToken.None);
                return true;
            }
            finally
            {
                _lockGate.Release();
            }
        }
        finally
        {
            _control.Release();
        }
    }

    /// <summary>
    /// Whether a quota pause may end before its planned time: the Quota Guard allows with the latest known quota and the
    /// current ceilings (the user raised a ceiling, or the pause came from a rule that is gone), at most once per
    /// <see cref="EarlyResumeInterval"/>. No ping here — the resume confirms the quota with one.
    /// </summary>
    private async Task<bool> QuotaAllowsEarlyResumeAsync(CancellationToken cancellationToken)
    {
        if (_earlyResumeTriedUtc is { } tried && clock.UtcNow - tried < EarlyResumeInterval)
        {
            return false;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var status = await scope.ServiceProvider.GetRequiredService<QuotaGuardService>().GetStatusAsync(cancellationToken).ConfigureAwait(false);
        return status.Decision is { IsAllowed: true, IsQuotaKnown: true };
    }

    private async Task TryResumeAfterQuotaAsync(AnalysisJob job, bool early, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var ping = await scope.ServiceProvider.GetRequiredService<RefreshQuotaHandler>().HandleAsync(cancellationToken).ConfigureAwait(false);
        var status = await scope.ServiceProvider.GetRequiredService<QuotaGuardService>().GetStatusAsync(cancellationToken).ConfigureAwait(false);
        if (status.Decision.IsAllowed)
        {
            // Resume only if nobody paused or cancelled the job during the ping (the run re-checks the stored status).
            logger.LogInformation("Quota allows work again ({Reason}); resuming job {JobName}", status.Decision.Reason, job.Name);
            if (await StartCoreAsync(job.Id, false, JobStatus.PausedByQuota, cancellationToken).ConfigureAwait(false))
            {
                Log(JobLogKind.Job, job.Name, early ? "The quota is below the ceilings again — resumed." : "Quota reset — resumed.");
            }

            return;
        }

        var resumeAt = status.Decision.ResumeAtUtc ?? clock.UtcNow.AddMinutes(30);
        await UpdateJobAsync(job.Id, j =>
        {
            if (j.Status == JobStatus.PausedByQuota)
            {
                j.PauseForQuota(resumeAt, status.Decision.Reason, clock.UtcNow);
            }
        }, cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Quota still above the ceiling ({Reason}, ping {Ping}); job {JobName} waits until {ResumeAt:u}",
            status.Decision.Reason, ping.IsSuccess ? "ok" : ping.Error!.Message, job.Name, resumeAt);
    }

    private async Task StopAsync(StopRequest request, string? reason)
    {
        Task? running;
        await _control.WaitAsync().ConfigureAwait(false);
        try
        {
            running = _runTask;
            if (running is null || running.IsCompleted)
            {
                return;
            }

            // A weaker request never replaces a stronger pending one (app exit during a pause must still end paused).
            if (Strength(request) > Strength(_stopRequest))
            {
                _stopRequest = request;
                _stopReason = reason;
            }

            await _runCancellation!.CancelAsync().ConfigureAwait(false);
        }
        finally
        {
            _control.Release();
        }

        await running.ConfigureAwait(false);
    }

    private async Task UpdateJobAsync(AnalysisJobId jobId, Action<AnalysisJob> change, CancellationToken cancellationToken)
    {
        // The pipeline of another process owns the job aggregate in memory and would overwrite this change with its next save,
        // so the change needs the runner lock unless this process runs the pipeline. The gate serialises in-process attempts.
        await _lockGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _exclusiveHolds) > 0)
            {
                throw new InvalidOperationException(BusyMessage);
            }

            using var exclusive = IsRunning ? null : processLock.TryAcquire();
            if (!IsRunning && exclusive is null)
            {
                IsLockedByAnotherProcess = true;
                throw new InvalidOperationException(RunsElsewhereMessage);
            }

            await using var scope = scopeFactory.CreateAsyncScope();
            var job = await scope.ServiceProvider.GetRequiredService<IAnalysisJobRepository>().GetAsync(jobId, cancellationToken).ConfigureAwait(false)
                      ?? throw new InvalidOperationException($"Job {jobId} does not exist.");
            change(job);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            Publish(job, false);
        }
        finally
        {
            _lockGate.Release();
        }
    }

    private async Task PublishStoredAsync(AnalysisJobId? jobId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var readModel = scope.ServiceProvider.GetRequiredService<IJobReadModel>();
        var stored = jobId is { } id
            ? await readModel.GetSnapshotAsync(id, cancellationToken).ConfigureAwait(false)
            : await readModel.GetOpenSnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (stored is not null)
        {
            PublishSnapshot(stored);
        }
    }

    private async Task RunAsync(AnalysisJobId jobId, bool captureOnly, JobStatus? requiredStatus, CancellationToken stopToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IAnalysisJobRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var job = await repository.GetAsync(jobId, CancellationToken.None).ConfigureAwait(false);
        if (job is null || !job.IsOpen || (captureOnly && job.Status != JobStatus.PausedByQuota) || (requiredStatus is { } required && job.Status != required))
        {
            // E.g. the user paused the job while the quota ping ran: the decision to resume is stale.
            logger.LogInformation("Job {JobId} not run: missing, closed or its status changed meanwhile ({Status})", jobId, job?.Status);
            if (job is not null)
            {
                Publish(job, false);
            }

            return;
        }

        using var pipeline = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
        var jobLock = new SemaphoreSlim(1, 1);
        Task allWorkers = Task.CompletedTask;
        (DateTime ResumeAt, string Reason)? quotaStop = null;
        Exception? failure = null;
        try
        {
            if (captureOnly)
            {
                // The job stays "paused by the quota"; only frames are captured.
                RequeueInterrupted(job);
                Log(JobLogKind.Job, job.Name, string.Format(CultureInfo.InvariantCulture,
                    "Waiting for the quota — capturing frames ahead for {0} items.", job.CountNeedingCapture()));
            }
            else
            {
                job.Resume(clock.UtcNow);
                logger.LogInformation("Job {JobName} running: {Pending} of {Total} entries pending", job.Name, job.CountInState(QueueEntryState.Pending), job.Entries.Count);
                Log(JobLogKind.Job, job.Name, string.Format(CultureInfo.InvariantCulture, "Running — {0} of {1} items to go.",
                    job.CountInState(QueueEntryState.Pending), job.Entries.Count));
            }

            await unitOfWork.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            Publish(job, true);

            var captureQueue = Channel.CreateBounded<Work>(new BoundedChannelOptions(CaptureWorkers * 2) { FullMode = BoundedChannelFullMode.Wait });
            var aiWorkers = captureOnly ? 0 : Math.Clamp(settings.Current.Claude.Workers, 1, 4);
            var aiQueue = Channel.CreateBounded<Work>(new BoundedChannelOptions(aiWorkers + 1) { FullMode = BoundedChannelFullMode.Wait });
            var results = Channel.CreateUnbounded<WorkResult>();

            var producer = Task.Run(() => ProduceAsync(job, unitOfWork, jobLock, captureQueue.Writer, captureOnly, pipeline.Token), CancellationToken.None);
            var captureTasks = Enumerable.Range(0, CaptureWorkers)
                .Select(_ => Task.Run(() => CaptureLoopAsync(job.Stages, job.Options, captureOnly, captureQueue.Reader, aiQueue.Writer, results.Writer, pipeline.Token)))
                .ToArray();
            var aiTasks = Enumerable.Range(0, aiWorkers)
                .Select(_ => Task.Run(() => AiLoopAsync(job.Options, aiQueue.Reader, results.Writer, pipeline.Token)))
                .ToArray();
            _ = Task.WhenAll(captureTasks).ContinueWith(_ => aiQueue.Writer.TryComplete(), TaskScheduler.Default);
            allWorkers = Task.WhenAll([producer, .. captureTasks, .. aiTasks]);
            _ = allWorkers.ContinueWith(_ => results.Writer.TryComplete(), TaskScheduler.Default);

            await foreach (var result in results.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
            {
                await jobLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    Apply(job, result);
                    await unitOfWork.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
                }
                finally
                {
                    jobLock.Release();
                }

                if (result.Kind == ResultKind.QuotaStop && quotaStop is null)
                {
                    quotaStop = (result.ResumeAtUtc ?? clock.UtcNow.AddMinutes(30), result.Message ?? "Quota ceiling reached.");
                    logger.LogInformation("Job {JobName} pauses for the quota until {ResumeAt:u}: {Reason}", job.Name, quotaStop.Value.ResumeAt, quotaStop.Value.Reason);
                    await pipeline.CancelAsync().ConfigureAwait(false);
                }

                Publish(job, true);
            }

            // Observes a worker fault (e.g. the producer's save failed) — it must stop the job visibly, not end the run silently.
            await allWorkers.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        // Whatever happened, no worker may outlive the run (it would keep calling Claude and share the DbContext).
        if (failure is not null)
        {
            await pipeline.CancelAsync().ConfigureAwait(false);
            try
            {
                await allWorkers.ConfigureAwait(false);
            }
            catch (Exception workerFault)
            {
                logger.LogDebug(workerFault, "Worker fault observed while stopping job {JobName}", job.Name);
            }
        }

        try
        {
            if (failure is null)
            {
                await FinishRunAsync(job, unitOfWork, captureOnly, quotaStop).ConfigureAwait(false);
            }
            else
            {
                job = await RecoverFromErrorAsync(job, jobId, repository, unitOfWork, captureOnly, failure).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Job {JobName}: the final state could not be saved", job.Name);
        }
        finally
        {
            _currentItem = null;
            Publish(job, false);
        }
    }

    private async Task FinishRunAsync(AnalysisJob job, IUnitOfWork unitOfWork, bool captureOnly, (DateTime ResumeAt, string Reason)? quotaStop)
    {
        // Entries interrupted by a pause/cancel/quota stop go back to the queue.
        RequeueInterrupted(job);

        if (captureOnly)
        {
            if (_stopRequest == StopRequest.Cancel && job.IsOpen)
            {
                job.Cancel(clock.UtcNow);
                Log(JobLogKind.Job, job.Name, "Cancelled.");
            }
            else if (_stopRequest == StopRequest.Pause && job.Status == JobStatus.PausedByQuota)
            {
                job.Pause(clock.UtcNow, _stopReason);
                Log(JobLogKind.Job, job.Name, "Paused.");
            }
            else if (_stopRequest == StopRequest.None)
            {
                Log(JobLogKind.Job, job.Name, "Capture-ahead finished — waiting for the quota.");
            }
        }

        if (job.Status == JobStatus.Running && _stopRequest == StopRequest.None && quotaStop is null)
        {
            job.CompleteIfFinished(clock.UtcNow);
        }

        if (job.Status == JobStatus.Running)
        {
            if (_stopRequest == StopRequest.Cancel)
            {
                job.Cancel(clock.UtcNow);
                Log(JobLogKind.Job, job.Name, "Cancelled.");
            }
            else if (_stopRequest == StopRequest.Pause)
            {
                job.Pause(clock.UtcNow, _stopReason);
                Log(JobLogKind.Job, job.Name, _stopReason is null ? "Paused." : "Paused: " + _stopReason);
            }
            else if (quotaStop is { } stop)
            {
                job.PauseForQuota(stop.ResumeAt, stop.Reason, clock.UtcNow);
                Log(JobLogKind.Job, job.Name, string.Format(CultureInfo.InvariantCulture, "Paused by the quota until {0:HH:mm} UTC: {1}", stop.ResumeAt, stop.Reason));
            }
        }

        await unitOfWork.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        if (job.Status == JobStatus.Completed)
        {
            logger.LogInformation("Job {JobName} completed: {Done} done, {Failed} failed, {Skipped} skipped",
                job.Name, job.CountInState(QueueEntryState.Done), job.CountInState(QueueEntryState.Failed), job.CountInState(QueueEntryState.Skipped));
            Log(JobLogKind.Job, job.Name, string.Format(CultureInfo.InvariantCulture, "Completed — {0} done, {1} failed.",
                job.CountInState(QueueEntryState.Done), job.CountInState(QueueEntryState.Failed)));
        }
    }

    private async Task<AnalysisJob> RecoverFromErrorAsync(
        AnalysisJob job, AnalysisJobId jobId, IAnalysisJobRepository repository, IUnitOfWork unitOfWork, bool captureOnly, Exception failure)
    {
        var message = "Stopped by an error: " + failure.GetBaseException().Message;
        logger.LogError(failure, "Job {JobName} stopped by an unexpected error", job.Name);
        if (captureOnly)
        {
            // Do not retry capture-ahead on every tick while the cause (e.g. an unavailable drive) persists.
            _captureAheadBlockedUntilUtc = clock.UtcNow.AddMinutes(15);
        }

        Log(JobLogKind.Failed, job.Name, message);
        unitOfWork.ClearTracking();
        var fresh = await repository.GetAsync(jobId, CancellationToken.None).ConfigureAwait(false);
        if (fresh is null)
        {
            return job;
        }

        RequeueInterrupted(fresh);
        if (fresh.Status == JobStatus.Running)
        {
            // Paused with the reason, so that neither the tick nor a restart silently resumes a failing job.
            fresh.Pause(clock.UtcNow, message);
        }

        await unitOfWork.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        return fresh;
    }

    private void RequeueInterrupted(AnalysisJob job)
    {
        foreach (var entry in job.Entries.Where(e => e.State == QueueEntryState.InProgress).ToList())
        {
            job.RequeueEntry(entry.Id, clock.UtcNow);
        }
    }

    private async Task ProduceAsync(
        AnalysisJob job, IUnitOfWork unitOfWork, SemaphoreSlim jobLock, ChannelWriter<Work> output, bool captureOnly, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                Work? work = null;
                await jobLock.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    var entry = captureOnly ? job.TakeNextForCapture(clock.UtcNow) : job.TakeNext(clock.UtcNow);
                    if (entry is not null)
                    {
                        await unitOfWork.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
                        work = new Work(entry.Id, entry.MediaItemId, entry.CompletedStages);
                    }
                }
                finally
                {
                    jobLock.Release();
                }

                if (work is null)
                {
                    break;
                }

                await output.WriteAsync(work, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Pause, cancel or quota stop — the coordinator re-queues what was taken.
        }
        finally
        {
            output.TryComplete();
        }
    }

    private async Task CaptureLoopAsync(
        JobStages stages, JobOptions options, bool captureOnly, ChannelReader<Work> input, ChannelWriter<Work> aiOutput, ChannelWriter<WorkResult> results,
        CancellationToken token)
    {
        try
        {
            await foreach (var work in input.ReadAllAsync(token).ConfigureAwait(false))
            {
                var current = work;
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var services = scope.ServiceProvider;
                    var withCapture = stages.HasFlag(JobStages.Capture) || stages.HasFlag(JobStages.Probe);
                    if (withCapture && !current.Completed.HasFlag(JobStages.Capture))
                    {
                        var stopwatch = Stopwatch.StartNew();
                        var capture = await services.GetRequiredService<CaptureFramesHandler>()
                            .HandleAsync(new CaptureFramesCommand(current.ItemId, options.ForceReanalysis), token).ConfigureAwait(false);

                        // A killed FFmpeg reports a failure; a stop is not the item's fault — it goes back to the queue.
                        token.ThrowIfCancellationRequested();
                        if (capture.IsFailure)
                        {
                            await results.WriteAsync(WorkResult.Failed(current, capture.Error!.Message), CancellationToken.None).ConfigureAwait(false);
                            continue;
                        }

                        _captureRate.Add(clock.UtcNow);
                        current = current with
                        {
                            Outcome = capture.Value.ReusedExisting
                                ? "frames reused"
                                : string.Format(CultureInfo.InvariantCulture, "{0} frames in {1:0.0} s, provisional {2}",
                                    capture.Value.FramesCaptured, stopwatch.Elapsed.TotalSeconds, capture.Value.Score?.FinalScore),
                        };
                        if (captureOnly)
                        {
                            // Capture-ahead: frames are ready; the entry waits in the queue for the AI stage.
                            await results.WriteAsync(new WorkResult(current, ResultKind.Requeue, null, JobStages.Capture, null), CancellationToken.None)
                                .ConfigureAwait(false);
                            continue;
                        }

                        await results.WriteAsync(WorkResult.Stage(current, JobStages.Capture), CancellationToken.None).ConfigureAwait(false);
                    }

                    if (!stages.HasFlag(JobStages.Ai))
                    {
                        await results.WriteAsync(WorkResult.Done(current, current.Outcome ?? "captured", JobStages.Score), CancellationToken.None).ConfigureAwait(false);
                        continue;
                    }

                    var decision = await DecideAiAsync(services, current.ItemId, options, current.Completed.HasFlag(JobStages.Ai), token).ConfigureAwait(false);
                    current = current with { Title = decision.Title, FirstModel = decision.FirstModel, SecondOpinionOnly = decision.SecondOpinionOnly };
                    if (!decision.NeedsAi)
                    {
                        var (kind, text) = decision.Reason switch
                        {
                            AiSelectionReason.AlreadyAssessed => (ResultKind.Done, "already assessed"),
                            AiSelectionReason.NotSuspect => (ResultKind.Done, "AI not needed (not a suspect)"),
                            AiSelectionReason.AiOff => (ResultKind.Done, "AI off for this library"),
                            _ when !withCapture => (ResultKind.Skipped, "no frames — the capture stage is not part of this job"),
                            _ => (ResultKind.Failed, "no frames to assess"),
                        };
                        await results.WriteAsync(new WorkResult(current, kind, text, JobStages.Score, null), CancellationToken.None).ConfigureAwait(false);
                        continue;
                    }

                    await aiOutput.WriteAsync(current, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception) when (token.IsCancellationRequested)
                {
                    // A stop can surface as another exception (killed process, disposed context): the item goes back to the queue.
                    throw new OperationCanceledException(token);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Capture stage failed for item {ItemId}", current.ItemId);
                    await results.WriteAsync(WorkResult.Failed(current, ex.GetBaseException().Message), CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Stopped; in-flight entries are re-queued by the coordinator.
        }
    }

    private async Task<AiDecision> DecideAiAsync(
        IServiceProvider services, MediaItemId itemId, JobOptions options, bool primaryDoneInJob, CancellationToken token)
    {
        var item = await services.GetRequiredService<IMediaItemRepository>().GetAsync(itemId, token).ConfigureAwait(false);
        if (item is null)
        {
            return new AiDecision(false, AiSelectionReason.NoFrames, itemId.ToString(), null, false);
        }

        var library = await services.GetRequiredService<ILibraryRepository>().GetAsync(item.LibraryId, token).ConfigureAwait(false);
        var analysis = await services.GetRequiredService<IQualityAnalysisRepository>().GetCurrentAsync(itemId, token).ConfigureAwait(false);
        var promptVersion = services.GetRequiredService<IVisionQualityAssessor>().PromptVersion;
        var title = GetJobOverviewHandler.DisplayName(item.Title, item.Episode);
        var firstModel = options.ModelOverride ?? library?.AnalysisPolicy.ModelAlias ?? settings.Current.Claude.DefaultModel;
        if (primaryDoneInJob)
        {
            // The primary verdict was saved before a stop: only a pending escalation is left, never a second primary call.
            var owed = options.PreciseMode && analysis is not null && NeedsEscalation(analysis, promptVersion);
            return new AiDecision(owed, AiSelectionReason.AlreadyAssessed, title, firstModel, owed);
        }

        var (needsAi, reason) = AiSelectionPolicy.Decide(
            library?.AnalysisPolicy.AiMode ?? Domain.Catalog.AiMode.AllItems, item.TechnicalScore, analysis, promptVersion,
            options.SkipAlreadyAssessed, options.ForceReanalysis);

        // Precise mode: a verdict that should have been escalated but was not (quota stop, pause, failure) gets its
        // second opinion now instead of being skipped as "already assessed".
        if (!needsAi && reason == AiSelectionReason.AlreadyAssessed && options.PreciseMode && analysis is not null && NeedsEscalation(analysis, promptVersion))
        {
            return new AiDecision(true, AiSelectionReason.Suspect, title, firstModel, true);
        }

        return new AiDecision(needsAi, reason, title, firstModel, false);
    }

    private bool NeedsEscalation(QualityAnalysis analysis, string promptVersion)
    {
        var claude = settings.Current.Claude;
        if (analysis.AiVerdicts.Any(v => v.IsSecondOpinion && v.PromptVersion == promptVersion))
        {
            return false;
        }

        var primary = analysis.AiVerdicts.Where(v => !v.IsSecondOpinion && v.PromptVersion == promptVersion).OrderByDescending(v => v.AssessedAtUtc).FirstOrDefault();
        return primary is not null
               && !IsSameModel(primary.ModelId, claude.PreciseModel)
               && PreciseModePolicy.ShouldEscalate(primary.SourceType, primary.Confidence, false, claude.PreciseConfidenceThreshold);
    }

    private static bool IsSameModel(string? modelIdOrAlias, string alias) =>
        modelIdOrAlias is not null && modelIdOrAlias.Contains(alias, StringComparison.OrdinalIgnoreCase);

    private async Task AiLoopAsync(JobOptions options, ChannelReader<Work> input, ChannelWriter<WorkResult> results, CancellationToken token)
    {
        try
        {
            await foreach (var work in input.ReadAllAsync(token).ConfigureAwait(false))
            {
                try
                {
                    _currentItem = work.Title;
                    PublishCurrentItem();
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var assess = scope.ServiceProvider.GetRequiredService<AssessQualityHandler>();
                    var claude = settings.Current.Claude;
                    var text = string.Empty;
                    var flagged = false;
                    AssessmentReport? first = null;
                    if (!work.SecondOpinionOnly)
                    {
                        var outcome = await assess.HandleAsync(new AssessQualityCommand(work.ItemId, options.ModelOverride), token).ConfigureAwait(false);

                        // A killed CLI call reports "Cancelled"; a stop is not the item's fault — it goes back to the queue.
                        token.ThrowIfCancellationRequested();
                        if (outcome.IsFailure)
                        {
                            await results.WriteAsync(WorkResult.Failed(work, outcome.Error!.Message), CancellationToken.None).ConfigureAwait(false);
                            continue;
                        }

                        first = outcome.Value;
                        if (first.Failure == AiFailureKind.QuotaLimitReached)
                        {
                            await results.WriteAsync(new WorkResult(work, ResultKind.QuotaStop, first.ErrorMessage, JobStages.None, first.RetryAfterUtc),
                                CancellationToken.None).ConfigureAwait(false);
                            continue;
                        }

                        if (first.Failure == AiFailureKind.ProviderUnavailable)
                        {
                            // The app works without Claude — the item keeps its score from the technical analysis.
                            await results.WriteAsync(new WorkResult(work, ResultKind.Skipped, "AI skipped — Claude is not connected", JobStages.Score, null),
                                CancellationToken.None).ConfigureAwait(false);
                            continue;
                        }

                        if (!first.IsSuccess)
                        {
                            await results.WriteAsync(WorkResult.Failed(work, $"AI {first.Failure}: {first.ErrorMessage}"), CancellationToken.None).ConfigureAwait(false);
                            continue;
                        }

                        _aiRate.Add(clock.UtcNow);
                        var verdict = first.Verdict!;
                        text = string.Format(CultureInfo.InvariantCulture, "AI {0:0.0} {1} ({2:0.00}) → final {3}",
                            verdict.Score, verdict.SourceType, verdict.Confidence, first.Score?.FinalScore);
                        flagged = first.Score?.IsCamSuspect == true;
                    }

                    var escalate = options.PreciseMode && !IsSameModel(work.FirstModel, claude.PreciseModel) &&
                                   (work.SecondOpinionOnly || PreciseModePolicy.ShouldEscalate(first!.Verdict!.SourceType, first.Verdict.Confidence, false,
                                       claude.PreciseConfidenceThreshold));
                    if (escalate && !work.SecondOpinionOnly)
                    {
                        // The primary verdict is saved: a stop or quota stop before the second opinion must not repeat it.
                        await results.WriteAsync(WorkResult.Stage(work, JobStages.Ai), CancellationToken.None).ConfigureAwait(false);
                    }

                    if (escalate)
                    {
                        var second = await assess.HandleAsync(new AssessQualityCommand(work.ItemId, IsSecondOpinion: true), token).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        if (second.IsSuccess && second.Value.Failure == AiFailureKind.QuotaLimitReached)
                        {
                            // The escalation is still owed: the entry goes back to the queue and gets only the second opinion later.
                            await results.WriteAsync(new WorkResult(work, ResultKind.QuotaStop, second.Value.ErrorMessage, JobStages.None,
                                second.Value.RetryAfterUtc), CancellationToken.None).ConfigureAwait(false);
                            continue;
                        }

                        if (second.IsSuccess && second.Value.IsSuccess)
                        {
                            var precise = second.Value.Verdict!;
                            text += string.Format(CultureInfo.InvariantCulture, "{0}precise {1:0.0} {2} ({3:0.00}) → final {4}",
                                text.Length == 0 ? string.Empty : "; ", precise.Score, precise.SourceType, precise.Confidence, second.Value.Score?.FinalScore);
                            flagged = second.Value.Score?.IsCamSuspect == true;
                        }
                        else
                        {
                            text += (text.Length == 0 ? string.Empty : "; ") + "precise " + (second.IsSuccess ? second.Value.Failure?.ToString() : second.Error!.Message);
                        }
                    }

                    await results.WriteAsync(new WorkResult(work, flagged ? ResultKind.Flagged : ResultKind.Done, text, JobStages.Ai | JobStages.Score, null),
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception) when (token.IsCancellationRequested)
                {
                    throw new OperationCanceledException(token);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "AI stage failed for item {ItemId}", work.ItemId);
                    await results.WriteAsync(WorkResult.Failed(work, ex.GetBaseException().Message), CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Stopped; in-flight entries are re-queued by the coordinator.
        }
        finally
        {
            _currentItem = null;
        }
    }

    private void Apply(AnalysisJob job, WorkResult result)
    {
        var now = clock.UtcNow;
        var entry = job.Entries.FirstOrDefault(e => e.Id == result.Work.EntryId);
        if (entry is null || entry.State != QueueEntryState.InProgress)
        {
            return; // already re-queued (e.g. a late result after a stop)
        }

        var title = result.Work.Title ?? result.Work.ItemId.ToString();
        switch (result.Kind)
        {
            case ResultKind.StageDone:
                job.MarkStageDone(entry.Id, result.Stages, now);
                break;
            case ResultKind.QuotaStop:
                job.RequeueEntry(entry.Id, now);
                break;
            case ResultKind.Requeue:
                job.MarkStageDone(entry.Id, result.Stages, now);
                job.RequeueEntry(entry.Id, now);
                break;
            case ResultKind.Failed:
                job.FinishEntryWithOutcome(entry.Id, QueueEntryState.Failed, result.Message, now);
                _finishRate.Add(now);
                Log(JobLogKind.Failed, title, result.Message ?? "failed");
                break;
            case ResultKind.Skipped:
                job.FinishEntryWithOutcome(entry.Id, QueueEntryState.Skipped, result.Message, now);
                _finishRate.Add(now);
                Log(JobLogKind.Done, title, result.Message ?? "skipped");
                break;
            default:
                if (result.Stages != JobStages.None)
                {
                    job.MarkStageDone(entry.Id, result.Stages, now);
                }

                job.FinishEntryWithOutcome(entry.Id, QueueEntryState.Done, result.Message, now);
                _finishRate.Add(now);
                Log(result.Kind == ResultKind.Flagged ? JobLogKind.Flagged : JobLogKind.Done, title, result.Message ?? "done");
                break;
        }
    }

    private void Publish(AnalysisJob job, bool running)
    {
        var now = clock.UtcNow;
        JobSnapshot snapshot;
        lock (_publishGate)
        {
            snapshot = JobSnapshot.Of(job, running, _captureRate.PerMinute(now), _aiRate.PerMinute(now), _finishRate.PerMinute(now), _currentItem);
            _snapshot = snapshot;
        }

        Changed?.Invoke(this, snapshot);
    }

    private void PublishCurrentItem()
    {
        JobSnapshot? snapshot;
        lock (_publishGate)
        {
            snapshot = _snapshot is { } previous ? previous with { CurrentItem = _currentItem } : null;
            _snapshot = snapshot;
        }

        if (snapshot is not null)
        {
            Changed?.Invoke(this, snapshot);
        }
    }

    private void PublishSnapshot(JobSnapshot snapshot)
    {
        lock (_publishGate)
        {
            _snapshot = snapshot;
        }

        Changed?.Invoke(this, snapshot);
    }

    private void Log(JobLogKind kind, string title, string message)
    {
        var entry = new JobLogEntry(clock.UtcNow, kind, title, message);
        lock (_log)
        {
            _log.Enqueue(entry);
            while (_log.Count > LogCapacity)
            {
                _log.Dequeue();
            }
        }

        Logged?.Invoke(this, entry);
    }

    private sealed record AiDecision(bool NeedsAi, AiSelectionReason Reason, string Title, string? FirstModel, bool SecondOpinionOnly);

    private sealed record Work(
        QueueEntryId EntryId, MediaItemId ItemId, JobStages Completed, string? Title = null, string? Outcome = null, string? FirstModel = null,
        bool SecondOpinionOnly = false);

    private sealed record WorkResult(Work Work, ResultKind Kind, string? Message, JobStages Stages, DateTime? ResumeAtUtc)
    {
        public static WorkResult Failed(Work work, string message) => new(work, ResultKind.Failed, message, JobStages.None, null);

        public static WorkResult Stage(Work work, JobStages stage) => new(work, ResultKind.StageDone, null, stage, null);

        public static WorkResult Done(Work work, string message, JobStages stages) => new(work, ResultKind.Done, message, stages, null);
    }

    private sealed class TranscodeHold(JobRunner owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Interlocked.Decrement(ref owner._transcodeHolds);
            }
        }
    }

    private sealed class ExclusiveHold(JobRunner owner, IDisposable handle) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                handle.Dispose();
                Interlocked.Decrement(ref owner._exclusiveHolds);
            }
        }
    }

    /// <summary>Items per minute over the last 10 minutes (thread-safe).</summary>
    private sealed class RateMeter
    {
        private static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
        private readonly Queue<DateTime> _events = new();

        public void Add(DateTime nowUtc)
        {
            lock (_events)
            {
                _events.Enqueue(nowUtc);
                Trim(nowUtc);
            }
        }

        public double? PerMinute(DateTime nowUtc)
        {
            lock (_events)
            {
                Trim(nowUtc);
                if (_events.Count < 2)
                {
                    return null;
                }

                var span = (_events.Last() - _events.Peek()).TotalMinutes;
                return span <= 0 ? null : (_events.Count - 1) / span;
            }
        }

        private void Trim(DateTime nowUtc)
        {
            while (_events.Count > 0 && nowUtc - _events.Peek() > Window)
            {
                _events.Dequeue();
            }
        }
    }
}
