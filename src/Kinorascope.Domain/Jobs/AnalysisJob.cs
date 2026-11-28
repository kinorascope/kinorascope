using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Jobs;

/// <summary>Lifecycle of an analysis job.</summary>
public enum JobStatus
{
    /// <summary>Created, not started.</summary>
    Pending = 0,

    /// <summary>Processing items.</summary>
    Running = 1,

    /// <summary>Paused by the user.</summary>
    Paused = 2,

    /// <summary>Paused by the Quota Guard until <see cref="AnalysisJob.ResumeAtUtc"/>.</summary>
    PausedByQuota = 3,

    /// <summary>All items processed.</summary>
    Completed = 4,

    /// <summary>Cancelled by the user.</summary>
    Cancelled = 5,

    /// <summary>Stopped by an unrecoverable error.</summary>
    Failed = 6,
}

/// <summary>Pipeline stages a job runs.</summary>
[Flags]
public enum JobStages
{
    /// <summary>No stage.</summary>
    None = 0,

    /// <summary>Technical probing.</summary>
    Probe = 1,

    /// <summary>Frame capture (includes local metrics).</summary>
    Capture = 2,

    /// <summary>AI assessment.</summary>
    Ai = 4,

    /// <summary>Final scoring.</summary>
    Score = 8,

    /// <summary>Every stage.</summary>
    All = Probe | Capture | Ai | Score,
}

/// <summary>State of one queued item.</summary>
public enum QueueEntryState
{
    /// <summary>Waiting.</summary>
    Pending = 0,

    /// <summary>Being processed.</summary>
    InProgress = 1,

    /// <summary>Finished successfully.</summary>
    Done = 2,

    /// <summary>Failed after retries.</summary>
    Failed = 3,

    /// <summary>Skipped (e.g. already analysed with the same prompt version).</summary>
    Skipped = 4,
}

/// <summary>Options of a job.</summary>
/// <param name="SkipAlreadyAssessed">Skip items that already have an AI verdict with the current prompt version.</param>
/// <param name="ForceReanalysis">Capture new frames even when frames exist.</param>
/// <param name="PreciseMode">Re-assess CAM suspects and low-confidence verdicts with opus.</param>
/// <param name="ModelOverride">Model alias that overrides the library policy, if any.</param>
public sealed record JobOptions(bool SkipAlreadyAssessed, bool ForceReanalysis, bool PreciseMode, string? ModelOverride)
{
    /// <summary>Gets the default options.</summary>
    public static JobOptions Default { get; } = new(true, false, false, null);
}

/// <summary>One item in a job's queue.</summary>
public sealed class QueueEntry : Entity<QueueEntryId>
{
    private QueueEntry(QueueEntryId id, MediaItemId mediaItemId, int priority)
        : base(id)
    {
        MediaItemId = mediaItemId;
        Priority = priority;
        State = QueueEntryState.Pending;
    }

    /// <summary>Constructor used only by the persistence layer.</summary>
    private QueueEntry()
    {
    }

    /// <summary>Gets the queued item.</summary>
    public MediaItemId MediaItemId { get; private set; }

    /// <summary>Gets the priority (higher first).</summary>
    public int Priority { get; private set; }

    /// <summary>Gets the state.</summary>
    public QueueEntryState State { get; private set; }

    /// <summary>Gets the number of attempts so far.</summary>
    public int Attempts { get; private set; }

    /// <summary>Gets the last error, when an attempt failed.</summary>
    public string? LastError { get; private set; }

    /// <summary>Gets when the entry last changed (UTC).</summary>
    public DateTime? UpdatedAtUtc { get; private set; }

    /// <summary>Gets the stages this entry has completed (per-stage progress).</summary>
    public JobStages CompletedStages { get; private set; }

    /// <summary>Gets a short text of the outcome (e.g. "AI 4.8 DvdRip → 4.7"), for the job history.</summary>
    public string? Outcome { get; private set; }

    internal static QueueEntry Create(MediaItemId mediaItemId, int priority) => new(QueueEntryId.New(), mediaItemId, priority);

    internal void MarkStage(JobStages stage, DateTime nowUtc)
    {
        CompletedStages |= stage;
        UpdatedAtUtc = nowUtc;
    }

    internal void SetOutcome(string? outcome) =>
        Outcome = outcome is { Length: > 300 } ? outcome[..300] : outcome;

    internal void Begin(DateTime nowUtc)
    {
        State = QueueEntryState.InProgress;
        Attempts++;
        UpdatedAtUtc = nowUtc;
    }

    internal void Finish(QueueEntryState state, string? error, DateTime nowUtc)
    {
        State = state;
        LastError = error;
        UpdatedAtUtc = nowUtc;
    }

    internal void ResetToPending(DateTime nowUtc)
    {
        State = QueueEntryState.Pending;
        UpdatedAtUtc = nowUtc;
    }

    internal void Restart(int priority, DateTime nowUtc)
    {
        State = QueueEntryState.Pending;
        Priority = priority;
        Attempts = 0;
        LastError = null;
        CompletedStages = JobStages.None;
        Outcome = null;
        UpdatedAtUtc = nowUtc;
    }
}

/// <summary>
/// A long-running, resumable analysis job over a set of items. The persistent queue makes jobs
/// restart-safe. Orchestrated by the application's job runner (Phase 5).
/// </summary>
public sealed class AnalysisJob : AggregateRoot<AnalysisJobId>
{
    private readonly List<QueueEntry> _entries = [];

    private AnalysisJob(AnalysisJobId id, string name, JobStages stages, JobOptions options, DateTime nowUtc)
        : base(id)
    {
        Name = name;
        Stages = stages;
        Options = options;
        Status = JobStatus.Pending;
        CreatedAtUtc = nowUtc;
    }

    /// <summary>Constructor used only by the persistence layer.</summary>
    private AnalysisJob()
    {
        Name = string.Empty;
        Options = JobOptions.Default;
    }

    /// <summary>Status reason of a pause requested by the user.</summary>
    public const string UserPauseReason = "Paused by the user.";

    /// <summary>Gets the display name (e.g. "Movies DivX — full analysis").</summary>
    public string Name { get; private set; }

    /// <summary>Gets the stages the job runs.</summary>
    public JobStages Stages { get; private set; }

    /// <summary>Gets the job options.</summary>
    public JobOptions Options { get; private set; }

    /// <summary>Gets the status.</summary>
    public JobStatus Status { get; private set; }

    /// <summary>Gets the queue.</summary>
    public IReadOnlyList<QueueEntry> Entries => _entries;

    /// <summary>Gets when the job was created (UTC).</summary>
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>Gets when the job was last started or resumed (UTC).</summary>
    public DateTime? StartedAtUtc { get; private set; }

    /// <summary>Gets when the job finished (UTC).</summary>
    public DateTime? FinishedAtUtc { get; private set; }

    /// <summary>Gets when a quota pause ends (UTC).</summary>
    public DateTime? ResumeAtUtc { get; private set; }

    /// <summary>Gets the reason of the current pause or failure.</summary>
    public string? StatusReason { get; private set; }

    /// <summary>Gets the number of finished entries (done, failed or skipped).</summary>
    public int FinishedCount => _entries.Count(e => e.State is QueueEntryState.Done or QueueEntryState.Failed or QueueEntryState.Skipped);

    /// <summary>Creates a job with a queue.</summary>
    /// <param name="name">Display name.</param>
    /// <param name="stages">Stages to run.</param>
    /// <param name="options">Options.</param>
    /// <param name="items">Items with their priority (higher first).</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>The job.</returns>
    public static AnalysisJob Create(
        string name, JobStages stages, JobOptions options, IEnumerable<(MediaItemId ItemId, int Priority)> items, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (stages == JobStages.None)
        {
            throw new DomainException("A job needs at least one stage.");
        }

        var job = new AnalysisJob(AnalysisJobId.New(), Guard.NotBlank(name, nameof(name)), stages,
            options ?? JobOptions.Default, Guard.Utc(nowUtc, nameof(nowUtc)));
        foreach (var (itemId, priority) in items.DistinctBy(i => i.ItemId))
        {
            job._entries.Add(QueueEntry.Create(itemId, priority));
        }

        return job;
    }

    /// <summary>Starts or resumes the job; entries left in progress by a crash return to pending.</summary>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void Start(DateTime nowUtc)
    {
        if (Status is JobStatus.Completed or JobStatus.Cancelled)
        {
            throw new DomainException($"Job {Id} is {Status} and cannot be started.");
        }

        foreach (var entry in _entries.Where(e => e.State == QueueEntryState.InProgress))
        {
            entry.ResetToPending(nowUtc);
        }

        Status = JobStatus.Running;
        StartedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
        ResumeAtUtc = null;
        StatusReason = null;
    }

    /// <summary>Returns the next pending entry (highest priority first, then queue order) and marks it in progress.</summary>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>The entry, or <see langword="null"/> when the queue is exhausted.</returns>
    public QueueEntry? TakeNext(DateTime nowUtc)
    {
        if (Status != JobStatus.Running)
        {
            return null;
        }

        var next = _entries.Where(e => e.State == QueueEntryState.Pending).OrderByDescending(e => e.Priority).FirstOrDefault();
        next?.Begin(Guard.Utc(nowUtc, nameof(nowUtc)));
        return next;
    }

    /// <summary>
    /// Capture-ahead during a quota pause: returns the next pending entry that still needs frames (highest priority first) and
    /// marks it in progress, while the job stays <see cref="JobStatus.PausedByQuota"/>. The quota is the bottleneck of a
    /// multi-day run; capturing costs no quota, so the frames are ready when the AI may work again.
    /// </summary>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>The entry, or <see langword="null"/> when no entry needs a capture (or the job is not quota-paused).</returns>
    public QueueEntry? TakeNextForCapture(DateTime nowUtc)
    {
        if (Status != JobStatus.PausedByQuota || !Stages.HasFlag(JobStages.Capture))
        {
            return null;
        }

        var next = _entries.Where(NeedsCapture).OrderByDescending(e => e.Priority).FirstOrDefault();
        next?.Begin(Guard.Utc(nowUtc, nameof(nowUtc)));
        return next;
    }

    /// <summary>Counts the pending entries that still need frames (capture-ahead work).</summary>
    /// <returns>The count.</returns>
    public int CountNeedingCapture() => Stages.HasFlag(JobStages.Capture) ? _entries.Count(NeedsCapture) : 0;

    /// <summary>Records the outcome of an entry.</summary>
    /// <param name="entryId">The entry.</param>
    /// <param name="state">Done, failed or skipped.</param>
    /// <param name="error">Error message for failures.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void FinishEntry(QueueEntryId entryId, QueueEntryState state, string? error, DateTime nowUtc)
    {
        if (state is QueueEntryState.Pending or QueueEntryState.InProgress)
        {
            throw new DomainException("An entry can only finish as done, failed or skipped.");
        }

        var entry = _entries.FirstOrDefault(e => e.Id == entryId) ?? throw new DomainException($"Entry {entryId} is not part of job {Id}.");
        entry.Finish(state, error, Guard.Utc(nowUtc, nameof(nowUtc)));
        if (_entries.All(e => e.State is QueueEntryState.Done or QueueEntryState.Failed or QueueEntryState.Skipped))
        {
            Status = JobStatus.Completed;
            FinishedAtUtc = nowUtc;
        }
    }

    /// <summary>Records that an entry completed a stage (it stays in progress until finished).</summary>
    /// <param name="entryId">The entry.</param>
    /// <param name="stage">The completed stage.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void MarkStageDone(QueueEntryId entryId, JobStages stage, DateTime nowUtc) =>
        Entry(entryId).MarkStage(stage, Guard.Utc(nowUtc, nameof(nowUtc)));

    /// <summary>Finishes an entry with an outcome text for the job history.</summary>
    /// <param name="entryId">The entry.</param>
    /// <param name="state">Done, failed or skipped.</param>
    /// <param name="outcome">Short outcome or error text.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void FinishEntryWithOutcome(QueueEntryId entryId, QueueEntryState state, string? outcome, DateTime nowUtc)
    {
        Entry(entryId).SetOutcome(outcome);
        FinishEntry(entryId, state, state == QueueEntryState.Failed ? outcome : null, nowUtc);
    }

    /// <summary>Resumes a paused (by the user or by the quota) or interrupted job; entries left in progress are re-queued.</summary>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void Resume(DateTime nowUtc)
    {
        if (Status is not (JobStatus.Pending or JobStatus.Running or JobStatus.Paused or JobStatus.PausedByQuota))
        {
            throw new DomainException($"Job {Id} is {Status} and cannot be resumed.");
        }

        Start(nowUtc);
    }

    /// <summary>
    /// Puts every failed entry back into the queue (manual retry) and runs the job again; a completed job is reopened.
    /// A cancelled or failed job stays closed.
    /// </summary>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>The number of re-queued entries.</returns>
    /// <exception cref="DomainException">The job was cancelled or failed.</exception>
    public int RetryFailed(DateTime nowUtc)
    {
        if (Status is JobStatus.Cancelled or JobStatus.Failed)
        {
            throw new DomainException($"Job {Id} is {Status}; its failed items cannot be retried.");
        }

        var failed = _entries.Where(e => e.State == QueueEntryState.Failed).ToList();
        if (failed.Count == 0)
        {
            return 0;
        }

        foreach (var entry in failed)
        {
            entry.ResetToPending(Guard.Utc(nowUtc, nameof(nowUtc)));
        }

        FinishedAtUtc = null;
        Status = JobStatus.Running;
        Start(nowUtc);
        return failed.Count;
    }

    /// <summary>
    /// Adds items to an open job (library sync): an item not in the queue gets a new entry, an item already in it
    /// starts over — its files changed, so the stages it completed no longer apply. Entries in progress are left alone.
    /// </summary>
    /// <param name="items">Items with their priority (higher first).</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>The number of entries added or restarted.</returns>
    /// <exception cref="DomainException">The job is no longer open.</exception>
    public int Enqueue(IEnumerable<(MediaItemId ItemId, int Priority)> items, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(items);
        Guard.Utc(nowUtc, nameof(nowUtc));
        if (!IsOpen)
        {
            throw new DomainException($"Job {Id} is {Status}; items can only be added to an open job.");
        }

        var byItem = _entries.ToDictionary(e => e.MediaItemId);
        var count = 0;
        foreach (var (itemId, priority) in items.DistinctBy(i => i.ItemId))
        {
            if (!byItem.TryGetValue(itemId, out var entry))
            {
                _entries.Add(QueueEntry.Create(itemId, priority));
                count++;
            }
            else if (entry.State != QueueEntryState.InProgress)
            {
                entry.Restart(priority, nowUtc);
                count++;
            }
        }

        return count;
    }

    /// <summary>Completes a running job whose queue has nothing left (e.g. resumed with every entry already finished).</summary>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns><see langword="true"/> when the job was completed.</returns>
    public bool CompleteIfFinished(DateTime nowUtc)
    {
        if (Status != JobStatus.Running || _entries.Any(e => e.State is QueueEntryState.Pending or QueueEntryState.InProgress))
        {
            return false;
        }

        Status = JobStatus.Completed;
        FinishedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
        StatusReason = null;
        return true;
    }

    /// <summary>Counts the entries in a state.</summary>
    /// <param name="state">The state.</param>
    /// <returns>The count.</returns>
    public int CountInState(QueueEntryState state) => _entries.Count(e => e.State == state);

    /// <summary>Counts the entries that completed a stage.</summary>
    /// <param name="stage">The stage.</param>
    /// <returns>The count.</returns>
    public int CountWithStage(JobStages stage) => _entries.Count(e => e.CompletedStages.HasFlag(stage));

    /// <summary>Gets a value indicating whether the job can still do work (not completed, cancelled or failed).</summary>
    public bool IsOpen => Status is JobStatus.Pending or JobStatus.Running or JobStatus.Paused or JobStatus.PausedByQuota;

    /// <summary>Returns an in-progress entry to the queue (e.g. interrupted by a quota pause).</summary>
    /// <param name="entryId">The entry.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void RequeueEntry(QueueEntryId entryId, DateTime nowUtc) =>
        (_entries.FirstOrDefault(e => e.Id == entryId) ?? throw new DomainException($"Entry {entryId} is not part of job {Id}."))
        .ResetToPending(Guard.Utc(nowUtc, nameof(nowUtc)));

    /// <summary>Pauses the job (by the user, or after an unexpected error so that it can be resumed).</summary>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <param name="reason">Why the job paused; <see langword="null"/> for a user pause.</param>
    public void Pause(DateTime nowUtc, string? reason = null)
    {
        EnsureActive();
        Status = JobStatus.Paused;
        StatusReason = string.IsNullOrWhiteSpace(reason) ? UserPauseReason : reason.Length > 2000 ? reason[..2000] : reason;
        Guard.Utc(nowUtc, nameof(nowUtc));
    }

    /// <summary>Pauses the job until the quota window resets.</summary>
    /// <param name="resumeAtUtc">When work may resume (UTC).</param>
    /// <param name="reason">Explanation.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void PauseForQuota(DateTime resumeAtUtc, string reason, DateTime nowUtc)
    {
        // A user pause must never turn back into an auto-resuming quota pause.
        if (Status is not (JobStatus.Running or JobStatus.PausedByQuota))
        {
            throw new DomainException($"Job {Id} is {Status} and cannot wait for the quota.");
        }

        Status = JobStatus.PausedByQuota;
        ResumeAtUtc = Guard.Utc(resumeAtUtc, nameof(resumeAtUtc));
        StatusReason = Guard.NotBlank(reason, nameof(reason));
        Guard.Utc(nowUtc, nameof(nowUtc));
    }

    /// <summary>Cancels an open job.</summary>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <exception cref="DomainException">The job already finished.</exception>
    public void Cancel(DateTime nowUtc)
    {
        if (!IsOpen)
        {
            throw new DomainException($"Job {Id} is {Status} and cannot be cancelled.");
        }

        Status = JobStatus.Cancelled;
        FinishedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
        StatusReason = "Cancelled by the user.";
    }

    /// <summary>Stops the job because of an unrecoverable error.</summary>
    /// <param name="reason">Explanation.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void Fail(string reason, DateTime nowUtc)
    {
        Status = JobStatus.Failed;
        FinishedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
        StatusReason = Guard.NotBlank(reason, nameof(reason));
    }

    private static bool NeedsCapture(QueueEntry entry) =>
        entry.State == QueueEntryState.Pending && !entry.CompletedStages.HasFlag(JobStages.Capture);

    private QueueEntry Entry(QueueEntryId entryId) =>
        _entries.FirstOrDefault(e => e.Id == entryId) ?? throw new DomainException($"Entry {entryId} is not part of job {Id}.");

    private void EnsureActive()
    {
        if (Status is not (JobStatus.Running or JobStatus.Pending or JobStatus.Paused or JobStatus.PausedByQuota))
        {
            throw new DomainException($"Job {Id} is {Status} and cannot be paused.");
        }
    }
}
