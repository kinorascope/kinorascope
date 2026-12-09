using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Jobs;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Usage;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Catalog.Scanning;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Jobs;
using Kinorascope.Domain.Usage;

namespace Kinorascope.Application.Tests;

/// <summary>
/// In-memory fakes of the application ports. Thread-safe where the job runner's workers touch it concurrently (analyses,
/// usage records, jobs); tests read the lists after the work has finished.
/// </summary>
internal sealed class FakeStore : IUnitOfWork, ILibraryRepository, IMediaItemRepository, IQualityAnalysisRepository, IUsageRepository,
    IAnalysisJobRepository, IJobReadModel, ILibraryHistoryRepository
{
    private readonly Lock _sync = new();
    private int _saveCount;

    public List<Library> Libraries { get; } = [];

    public List<AnalysisJob> Jobs { get; } = [];

    public List<MediaItem> Items { get; } = [];

    public List<QualityAnalysis> Analyses { get; } = [];

    public List<AiUsageRecord> UsageRecords { get; } = [];

    public List<QuotaSnapshot> Snapshots { get; } = [];

    public List<LibrarySizeSnapshot> SizeSnapshots { get; } = [];

    public List<LibraryFileChange> FileChanges { get; } = [];

    Task<bool> ILibraryHistoryRepository.HasSnapshotsAsync(LibraryId libraryId, CancellationToken cancellationToken) =>
        Task.FromResult(SizeSnapshots.Any(snapshot => snapshot.LibraryId == libraryId));

    Task<IReadOnlyList<LibrarySizeSnapshot>> ILibraryHistoryRepository.GetSnapshotsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<LibrarySizeSnapshot>>([.. SizeSnapshots.OrderBy(snapshot => snapshot.TakenAtUtc)]);

    Task<LibrarySizeSnapshot?> ILibraryHistoryRepository.GetLatestSnapshotAsync(LibraryId libraryId, CancellationToken cancellationToken) =>
        Task.FromResult(SizeSnapshots.Where(snapshot => snapshot.LibraryId == libraryId).OrderByDescending(snapshot => snapshot.TakenAtUtc).FirstOrDefault());

    Task<IReadOnlyList<LibraryFileChange>> ILibraryHistoryRepository.GetChangesAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<LibraryFileChange>>([.. FileChanges.OrderByDescending(change => change.DetectedAtUtc)]);

    void ILibraryHistoryRepository.Add(LibrarySizeSnapshot snapshot) => SizeSnapshots.Add(snapshot);

    void ILibraryHistoryRepository.Add(LibraryFileChange change) => FileChanges.Add(change);

    public int SaveCount => _saveCount;

    /// <summary>Gets or sets a predicate over the save number (1-based) that makes that save fail (database error tests).</summary>
    public Func<int, bool>? FailSave { get; set; }

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var number = Interlocked.Increment(ref _saveCount);
        if (FailSave?.Invoke(number) == true)
        {
            throw new InvalidOperationException("database is locked");
        }

        return Task.FromResult(1);
    }

    public void ClearTracking()
    {
    }

    Task<IReadOnlyList<Library>> ILibraryRepository.GetAllAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Library>>(Libraries.ToList());

    Task<Library?> ILibraryRepository.GetAsync(LibraryId id, CancellationToken cancellationToken) =>
        Task.FromResult(Libraries.FirstOrDefault(l => l.Id == id));

    void ILibraryRepository.Add(Library library) => Libraries.Add(library);

    void ILibraryRepository.Remove(Library library) => Libraries.Remove(library);

    Task<MediaItem?> IMediaItemRepository.GetAsync(MediaItemId id, CancellationToken cancellationToken) =>
        Task.FromResult(Items.FirstOrDefault(i => i.Id == id));

    Task<IReadOnlyList<MediaItem>> IMediaItemRepository.GetByLibraryAsync(LibraryId libraryId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MediaItem>>(Items.Where(i => i.LibraryId == libraryId).ToList());

    void IMediaItemRepository.AddRange(IEnumerable<MediaItem> items) => Items.AddRange(items);

    Task<int> IMediaItemRepository.DeleteByLibraryAsync(LibraryId libraryId, CancellationToken cancellationToken) =>
        Task.FromResult(Items.RemoveAll(i => i.LibraryId == libraryId));

    Task<int> IMediaItemRepository.DeleteMissingAsync(IReadOnlyCollection<MediaItemId> itemIds, CancellationToken cancellationToken) =>
        Task.FromResult(Items.RemoveAll(i => itemIds.Contains(i.Id) && i.Presence == ItemPresence.Missing));

    Task<QualityAnalysis?> IQualityAnalysisRepository.GetCurrentAsync(MediaItemId mediaItemId, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            return Task.FromResult(Analyses.Where(a => a.MediaItemId == mediaItemId && a.Status != AnalysisStatus.Superseded)
                .OrderByDescending(a => a.CreatedAtUtc).ThenByDescending(a => Analyses.IndexOf(a)).FirstOrDefault());
        }
    }

    Task<QualityAnalysis?> IQualityAnalysisRepository.GetAsync(QualityAnalysisId id, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            return Task.FromResult(Analyses.FirstOrDefault(a => a.Id == id));
        }
    }

    Task<IReadOnlyList<QualityAnalysis>> IQualityAnalysisRepository.GetHistoryAsync(MediaItemId mediaItemId, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            return Task.FromResult<IReadOnlyList<QualityAnalysis>>(Analyses.Where(a => a.MediaItemId == mediaItemId).Reverse().ToList());
        }
    }

    Task<int> IQualityAnalysisRepository.CountAsync(MediaItemId mediaItemId, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            return Task.FromResult(Analyses.Count(a => a.MediaItemId == mediaItemId));
        }
    }

    void IQualityAnalysisRepository.Remove(QualityAnalysis analysis)
    {
        lock (_sync)
        {
            Analyses.Remove(analysis);
        }
    }

    void IQualityAnalysisRepository.Add(QualityAnalysis analysis)
    {
        lock (_sync)
        {
            Analyses.Add(analysis);
        }
    }

    void IUsageRepository.Add(AiUsageRecord record)
    {
        lock (_sync)
        {
            UsageRecords.Add(record);
        }
    }

    void IUsageRepository.Add(QuotaSnapshot snapshot)
    {
        lock (_sync)
        {
            Snapshots.Add(snapshot);
        }
    }

    Task<QuotaSnapshot?> IUsageRepository.GetLatestSnapshotAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            return Task.FromResult(Snapshots.OrderByDescending(s => s.CapturedAtUtc).FirstOrDefault());
        }
    }

    Task<IReadOnlyList<QuotaSnapshot>> IUsageRepository.GetSnapshotsSinceAsync(DateTime sinceUtc, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            return Task.FromResult<IReadOnlyList<QuotaSnapshot>>(Snapshots.Where(s => s.CapturedAtUtc >= sinceUtc).ToList());
        }
    }

    Task<IReadOnlyList<AiUsageRecord>> IUsageRepository.GetRecordsSinceAsync(DateTime sinceUtc, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            return Task.FromResult<IReadOnlyList<AiUsageRecord>>(UsageRecords.Where(r => r.StartedAtUtc >= sinceUtc).OrderBy(r => r.StartedAtUtc).ToList());
        }
    }

    Task<UsageTotals> IUsageRepository.GetTotalsAsync(ServiceId provider, DateTime sinceUtc, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            var records = UsageRecords.Where(r => r.Provider == provider && r.StartedAtUtc >= sinceUtc).ToList();
            return Task.FromResult(new UsageTotals(records.Sum(r => r.ListCostUsd ?? 0), records.Sum(r => r.Tokens.TotalTokens), records.Count));
        }
    }

    Task<IReadOnlyList<AiUsageRecord>> IUsageRepository.GetRecentRecordsAsync(int count, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            return Task.FromResult<IReadOnlyList<AiUsageRecord>>(UsageRecords.OrderByDescending(r => r.StartedAtUtc).Take(count).ToList());
        }
    }

    void IAnalysisJobRepository.Add(AnalysisJob job)
    {
        lock (_sync)
        {
            Jobs.Add(job);
        }
    }

    Task<AnalysisJob?> IAnalysisJobRepository.GetAsync(AnalysisJobId id, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            return Task.FromResult(Jobs.FirstOrDefault(j => j.Id == id));
        }
    }

    Task<AnalysisJob?> IAnalysisJobRepository.GetOpenAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            return Task.FromResult(Jobs.Where(j => j.IsOpen).OrderByDescending(j => j.CreatedAtUtc).ThenByDescending(j => Jobs.IndexOf(j)).FirstOrDefault());
        }
    }

    Task<IReadOnlyList<JobHistoryLine>> IJobReadModel.GetHistoryAsync(int count, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            return Task.FromResult<IReadOnlyList<JobHistoryLine>>(Jobs.AsEnumerable().Reverse().Take(count)
                .Select(j => new JobHistoryLine(j.Id, j.Name, j.Status, j.Stages, j.CreatedAtUtc, j.FinishedAtUtc, j.Entries.Count,
                    j.CountInState(QueueEntryState.Done), j.CountInState(QueueEntryState.Failed), j.CountInState(QueueEntryState.Skipped), j.StatusReason))
                .ToList());
        }
    }

    Task<JobSnapshot?> IJobReadModel.GetOpenSnapshotAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            var job = Jobs.Where(j => j.IsOpen).OrderByDescending(j => j.CreatedAtUtc).ThenByDescending(j => Jobs.IndexOf(j)).FirstOrDefault();
            return Task.FromResult(job is null ? null : JobSnapshot.Of(job, false, null, null, null, null));
        }
    }

    Task<JobSnapshot?> IJobReadModel.GetSnapshotAsync(AnalysisJobId jobId, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            var job = Jobs.FirstOrDefault(j => j.Id == jobId);
            return Task.FromResult(job is null ? null : JobSnapshot.Of(job, false, null, null, null, null));
        }
    }

    Task<JobSnapshot?> IJobReadModel.GetLatestSnapshotAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            var job = Jobs.LastOrDefault();
            return Task.FromResult(job is null ? null : JobSnapshot.Of(job, false, null, null, null, null));
        }
    }

    Task<IReadOnlyList<JobEntryLine>> IJobReadModel.GetEntriesAsync(AnalysisJobId jobId, QueueEntryState state, int count, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            var job = Jobs.FirstOrDefault(j => j.Id == jobId);
            return Task.FromResult<IReadOnlyList<JobEntryLine>>(job is null
                ? []
                : job.Entries.Where(e => e.State == state).Take(count)
                    .Select(e => new JobEntryLine(e.MediaItemId, Items.FirstOrDefault(i => i.Id == e.MediaItemId)?.Title.DisplayTitle ?? "?", e.State,
                        e.Outcome ?? e.LastError, e.Attempts, e.UpdatedAtUtc))
                    .ToList());
        }
    }
}

/// <summary>
/// The cross-process runner lock; <see cref="HeldElsewhere"/> simulates another process. Not reentrant, like the real file
/// lock (FileShare.None also excludes a second handle of the same process).
/// </summary>
internal sealed class FakeJobLock : IJobRunnerLock
{
    private int _held;

    public bool HeldElsewhere { get; set; }

    public IDisposable? TryAcquire() => HeldElsewhere || Interlocked.CompareExchange(ref _held, 1, 0) != 0 ? null : new Handle(this);

    private sealed class Handle(FakeJobLock owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Interlocked.Exchange(ref owner._held, 0);
            }
        }
    }
}

/// <summary>Quota ping that reports a fixed snapshot; <see cref="Gate"/> holds the ping (race tests).</summary>
internal sealed class FakeQuotaProbe : IAiQuotaProbe
{
    public QuotaSnapshot? Snapshot { get; set; }

    public int Pings { get; private set; }

    public TaskCompletionSource? Gate { get; set; }

    public TaskCompletionSource PingStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<QuotaPingResult> PingAsync(CancellationToken cancellationToken)
    {
        Pings++;
        PingStarted.TrySetResult();
        if (Gate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        return new QuotaPingResult(
            new AiCallReport(Snapshot?.CapturedAtUtc ?? DateTime.UtcNow, "haiku", TokenUsage.None, null, null, 100, 1, Snapshot), null, null);
    }
}

internal sealed class FakeClock : IClock
{
    public DateTime UtcNow { get; set; } = new(2026, 10, 4, 12, 0, 0, DateTimeKind.Utc);
}

internal sealed class FakeDataFolder : IDataFolder
{
    public string Root => @"F:\KinorascopeData\";

    public string DatabasePath => Root + "catalog.db3";

    public string FramesRoot => Root + "frames";

    public string LogsRoot => Root + "logs";

    public string ExportsRoot => Root + "exports";

    public string CliWorkingDirectory => Root + "cli-cwd";

    public string TempRoot => Root + "temp";

    public string ToolsRoot => Root + "tools";

    public string BackupsRoot => Root + "backups";
}

internal sealed class FakeGuard : IReadOnlyLibraryGuard
{
    public void EnsureExtensionChangeAllowed(string sourcePath, string targetPath)
    {
    }

    public List<string> Roots { get; } = [];

    public void SetLibraryRoots(IEnumerable<string> libraryRoots)
    {
        Roots.Clear();
        Roots.AddRange(libraryRoots);
    }

    public bool IsInsideLibrary(string path) => Roots.Any(r => LibraryPathRules.IsSameOrInside(path, r));

    public void EnsureWriteAllowed(string path)
    {
        if (IsInsideLibrary(path))
        {
            throw new ReadOnlyLibraryViolationException(path);
        }
    }
}

/// <summary>A drive of 10 TB with 0.36 TB free, or none (a network share).</summary>
internal sealed class FakeDrives : IDriveSpaceReader
{
    public DriveSpace? Space { get; set; } = new(@"F:\", 10_000_000_000_000, 362_700_000_000);

    public DriveSpace? Read(string path) => Space;
}

internal sealed class FakeScanner(bool folderExists = true) : IMediaFileScanner
{
    public LibraryListing Listing { get; set; } = new([], [], []);

    /// <summary>Gets listings per library root (take precedence over <see cref="Listing"/>).</summary>
    public Dictionary<string, LibraryListing> ByRoot { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets library roots whose drive is not connected.</summary>
    public HashSet<string> UnavailableRoots { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool FolderExists(string path) => folderExists && !UnavailableRoots.Contains(path);

    public Task<LibraryListing> ScanAsync(string rootPath, ScanOptions options, IProgress<int>? progress, CancellationToken cancellationToken) =>
        Task.FromResult(ByRoot.TryGetValue(rootPath, out var listing) ? listing : Listing);
}

/// <summary>Library summaries computed from the fake store (the sync reports the missing items per library).</summary>
internal sealed class FakeCatalog(FakeStore store) : ICatalogReadModel
{
    public Task<IReadOnlyList<LibrarySummary>> GetLibrarySummariesAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<LibrarySummary>>(store.Libraries
            .Select(l =>
            {
                var items = store.Items.Where(i => i.LibraryId == l.Id).ToList();
                return new LibrarySummary(l.Id, l.Name, l.RootPath, l.Kind, l.ScoringProfile, l.IsEnabled, l.AnalysisPolicy.AiMode,
                    l.AnalysisPolicy.ModelAlias, l.AnalysisPolicy.FramesPerItem, items.Count(i => i.Presence == ItemPresence.Present),
                    items.Count(i => i.Presence == ItemPresence.Missing), 0, 0, 0, null, l.LastScannedAtUtc, l.AnalysisPolicy.Priority);
            })
            .ToList());

    public Task<IReadOnlyList<CatalogRow>> QueryAsync(CatalogQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<string>> GetCollectionNamesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

    public List<DuplicateCandidate> Duplicates { get; } = [];

    public Task<IReadOnlyList<DuplicateCandidate>> GetDuplicateCandidatesAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DuplicateCandidate>>([.. Duplicates]);
}

internal sealed class FakeProbe : IMediaProbe
{
    public Func<string, Result<TechnicalProfile>> Behaviour { get; set; } = _ => Result.Success(Profiles.Divx());

    public List<string> ProbedPaths { get; } = [];

    public Task<Result<TechnicalProfile>> ProbeAsync(string filePath, CancellationToken cancellationToken)
    {
        lock (ProbedPaths)
        {
            ProbedPaths.Add(filePath);
        }

        return Task.FromResult(Behaviour(filePath));
    }
}

internal sealed class NoLimit : IDiskConcurrencyLimiter
{
    public Task<IDisposable> AcquireAsync(string path, CancellationToken cancellationToken) => Task.FromResult<IDisposable>(new Lease());

    private sealed class Lease : IDisposable
    {
        public void Dispose()
        {
        }
    }
}

internal sealed class FakeFrameStore : IFrameStore
{
    public List<FramePaths> Deleted { get; } = [];

    private readonly Lock _sync = new();

    public FramePaths Plan(LibraryId libraryId, MediaItemId mediaItemId, QualityAnalysisId analysisId, FrameKind kind, int index, int partNumber, TimeSpan timestamp)
    {
        var name = $"{kind}{index}_{partNumber}_{(long)timestamp.TotalMilliseconds}.jpg";
        return new FramePaths(name, @"I:\f\" + name, "ai\\" + name, @"I:\f\ai\" + name, "thumbs\\" + name, @"I:\f\thumbs\" + name);
    }

    public string ToAbsolutePath(string relativePath) => @"I:\f\" + relativePath;

    public void Delete(FramePaths paths)
    {
        lock (_sync)
        {
            Deleted.Add(paths);
        }
    }

    public List<QualityAnalysisId> DeletedAnalyses { get; } = [];

    public long UsageBytes { get; set; }

    public void DeleteAnalysis(LibraryId libraryId, MediaItemId mediaItemId, QualityAnalysisId analysisId)
    {
        lock (_sync)
        {
            DeletedAnalyses.Add(analysisId);
            StoredAnalyses.Remove(analysisId);
            UsageBytes = Math.Max(0, UsageBytes - 1000);
        }
    }

    public void DeleteLibrary(LibraryId libraryId)
    {
    }

    public List<MediaItemId> DeletedItems { get; } = [];

    /// <summary>Gets or sets a value indicating whether <see cref="StoredAnalyses"/> models which analysis folders exist.</summary>
    public bool TrackFrames { get; set; }

    public HashSet<QualityAnalysisId> StoredAnalyses { get; } = [];

    public List<(MediaItemId ItemId, QualityAnalysisId AnalysisId)> Folders { get; } = [];

    public void DeleteItem(LibraryId libraryId, MediaItemId mediaItemId)
    {
        lock (_sync)
        {
            DeletedItems.Add(mediaItemId);
        }
    }

    public bool HasAnalysisFrames(LibraryId libraryId, MediaItemId mediaItemId, QualityAnalysisId analysisId) =>
        !TrackFrames || StoredAnalyses.Contains(analysisId);

    public IReadOnlyList<(MediaItemId ItemId, QualityAnalysisId AnalysisId)> ListAnalysisFolders(LibraryId libraryId) => Folders;

    public long GetLibraryUsageBytes(LibraryId libraryId) => UsageBytes;
}

internal sealed class FakeCapture : IFrameCaptureService
{
    /// <summary>Mean luma per call in order (default 90 = usable).</summary>
    public Queue<double> Lumas { get; } = new();

    public List<FrameCaptureRequest> Requests { get; } = [];

    /// <summary>Exact metrics per call in order (take precedence over <see cref="Lumas"/>).</summary>
    public Queue<FrameMetrics> Metrics { get; } = new();

    /// <summary>Seek mode reported per call in order (default Fast).</summary>
    public Queue<FrameSeekMode> SeekModes { get; } = new();

    /// <summary>Gets or sets a gate every capture waits for (job tests); honours cancellation like FFmpeg being killed.</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>Gets a signal set when a capture has started.</summary>
    public TaskCompletionSource CallStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<Result<CapturedFrame>> CaptureAsync(FrameCaptureRequest request, CancellationToken cancellationToken)
    {
        CallStarted.TrySetResult();
        if (Gate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        lock (Requests)
        {
            Requests.Add(request);
            var metrics = Metrics.Count > 0 ? Metrics.Dequeue() : new FrameMetrics(Lumas.Count > 0 ? Lumas.Dequeue() : 90, 8, 240, 10, 4.5, 1.6);
            var seekMode = SeekModes.Count > 0 ? SeekModes.Dequeue() : FrameSeekMode.Fast;
            return Result.Success(new CapturedFrame(request.Video.Width, request.Video.Height, metrics, TonemapMethod.None, false, seekMode));
        }
    }

    /// <summary>Gets or sets the detail map every frame reports (<see langword="null"/>: the measurement fails).</summary>
    public DetailMap? Map { get; set; }

    /// <summary>Gets the images whose detail was measured.</summary>
    public List<string> MeasuredImages { get; } = [];

    public Task<Result<DetailMap>> MeasureDetailAsync(string imageAbsolutePath, int width, int height, CancellationToken cancellationToken)
    {
        lock (Requests)
        {
            MeasuredImages.Add(imageAbsolutePath);
        }

        return Task.FromResult(Map is { } map
            ? Result.Success(map)
            : Result.Failure<DetailMap>(new Error("Media.DetailMapFailed", "no map in this test")));
    }
}

internal sealed class FakeSettings : ISettingsStore
{
    public AppSettings Current { get; set; } = new();

    public event EventHandler<AppSettings>? Changed;

    public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        Current = settings;
        Changed?.Invoke(this, settings);
        return Task.CompletedTask;
    }
}

internal sealed class FakeAssessor : IVisionQualityAssessor
{
    public ServiceId Service { get; set; } = ServiceId.ClaudeCode;

    public bool IsConfigured { get; set; } = true;

    public string PromptVersion => "v1";

    public Queue<VisionAssessmentOutcome> Outcomes { get; } = new();

    public List<VisionAssessmentRequest> Requests { get; } = [];

    /// <summary>Gets or sets the outcome used when <see cref="Outcomes"/> is empty (job tests with many items).</summary>
    public Func<VisionAssessmentRequest, VisionAssessmentOutcome>? Fallback { get; set; }

    /// <summary>Gets or sets a gate every call waits for (pause tests); honours cancellation like the real CLI runner.</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>Gets a signal set when a call has started.</summary>
    public TaskCompletionSource CallStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<VisionAssessmentOutcome> AssessAsync(VisionAssessmentRequest request, CancellationToken cancellationToken)
    {
        lock (Requests)
        {
            Requests.Add(request);
        }

        CallStarted.TrySetResult();
        if (Gate is { } gate)
        {
            try
            {
                await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Like ClaudeCliVisionAssessor: a killed CLI call is reported as "Cancelled", not thrown.
                return VisionAssessmentOutcome.Fail(AiFailureKind.Cancelled, "The assessment was cancelled.");
            }
        }

        lock (Outcomes)
        {
            return Outcomes.Count > 0 ? Outcomes.Dequeue() : (Fallback ?? throw new InvalidOperationException("No outcome queued."))(request);
        }
    }

    public static VisionAssessmentOutcome DvdRip(DateTime atUtc) => VisionAssessmentOutcome.Success(
        new VisionVerdict(5.5, SourceType.DvdRip, 0.8, QualityFlags.None, "clean SD", [], "claude-sonnet-5-5", "v1"),
        new AiCallReport(atUtc, "claude-sonnet-5-5", new TokenUsage(2, 0, 4000, 250, 0), 1_000_000, 0.02, 2700, 2, null));
}

internal static class Profiles
{
    public static TechnicalProfile Divx(double seconds = 6000) => new(
        "avi", TimeSpan.FromSeconds(seconds), 826_923,
        new VideoStreamInfo("mpeg4", null, 720, 288, 25, 8, "yuv420p", null, null, HdrFormat.Sdr, null, null, "5:2", "progressive", 693_075),
        [new AudioStreamInfo("mp3", 2, null)], 0);

    public static TechnicalProfile UhdHdr10() => new(
        "matroska,webm", TimeSpan.FromSeconds(8880), 27_000_000,
        new VideoStreamInfo("hevc", "Main 10", 3840, 1600, 23.976, 10, "yuv420p10le", "bt2020", "smpte2084", HdrFormat.Hdr10, null, null, "12:5", null, null),
        [], 0);
}

/// <summary>A pipeline gate that is always free (no job runs in handler tests).</summary>
internal sealed class FakePipelineGate : IJobPipelineGate
{
    private readonly Lock _sync = new();
    private int _transcodeHolds;
    private int _openTranscodeHolds;
    private TaskCompletionSource _transcodeReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<IDisposable?> TryHoldExclusiveAsync(CancellationToken cancellationToken) => Task.FromResult<IDisposable?>(new Hold(null));

    public Task<IDisposable?> SuspendAndHoldExclusiveAsync(CancellationToken cancellationToken) => Task.FromResult<IDisposable?>(new Hold(null));

    public int TranscodeHolds
    {
        get
        {
            lock (_sync)
            {
                return _transcodeHolds;
            }
        }
    }

    /// <summary>
    /// Gets a task that completes when the transcode holds taken so far are all released: the encode queue and the analysis line give the
    /// catalogue's jobs back when their run ends (after its last entry is stored). Read it before the run ends.
    /// </summary>
    public Task TranscodeReleased
    {
        get
        {
            lock (_sync)
            {
                return _transcodeReleased.Task;
            }
        }
    }

    public Task<IDisposable> SuspendForTranscodeAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            _transcodeHolds++;
            if (_openTranscodeHolds++ == 0 && _transcodeReleased.Task.IsCompleted)
            {
                _transcodeReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        return Task.FromResult<IDisposable>(new Hold(this));
    }

    private void ReleaseTranscode()
    {
        lock (_sync)
        {
            if (--_openTranscodeHolds == 0)
            {
                _transcodeReleased.TrySetResult();
            }
        }
    }

    private sealed class Hold(FakePipelineGate? transcodeOwner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                transcodeOwner?.ReleaseTranscode();
            }
        }
    }
}


/// <summary>The encode history for handlers that only read the finished entries (the verified encodes of the technical score).</summary>
internal sealed class FakeEncodeHistory : Kinorascope.Application.Transcoding.ITranscodeEntryRepository
{
    public List<Kinorascope.Domain.Transcoding.TranscodeEntry> Entries { get; } = [];

    public Task<Kinorascope.Domain.Transcoding.TranscodeEntry?> GetAsync(TranscodeEntryId id, CancellationToken cancellationToken) =>
        Task.FromResult(Entries.FirstOrDefault(e => e.Id == id));

    public Task<IReadOnlyList<Kinorascope.Domain.Transcoding.TranscodeEntry>> GetOpenAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Kinorascope.Domain.Transcoding.TranscodeEntry>>([.. Entries.Where(e => !e.IsFinished)]);

    public Task<IReadOnlyList<Kinorascope.Domain.Transcoding.TranscodeEntry>> GetFinishedAsync(MediaItemId? mediaItemId, int limit, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Kinorascope.Domain.Transcoding.TranscodeEntry>>(
            [.. Entries.Where(e => e.IsFinished && (mediaItemId is null || e.MediaItemId == mediaItemId)).Take(limit)]);

    public Task<int> GetLastPositionAsync(CancellationToken cancellationToken) => Task.FromResult(Entries.Count);

    public void Add(Kinorascope.Domain.Transcoding.TranscodeEntry entry) => Entries.Add(entry);

    public void Remove(Kinorascope.Domain.Transcoding.TranscodeEntry entry) => Entries.Remove(entry);
}
