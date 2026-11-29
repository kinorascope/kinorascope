using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>
/// The job runner end to end over in-memory fakes: pipeline completion, quota pause and auto-resume, crash
/// resume, pause / cancel, retry of failed items, the cross-process lock and job planning.
/// </summary>
public sealed class JobRunnerTests : IAsyncDisposable
{
    private static readonly DateTime Written = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly FakeStore _store = new();
    private readonly FakeClock _clock = new();
    private readonly FakeCapture _capture = new();
    private readonly FakeSettings _settings = new();
    private readonly FakeAssessor _assessor = new();
    private readonly FakeQuotaProbe _quotaProbe = new();
    private readonly FakeJobLock _lock = new();
    private readonly FakeScanner _scanner = new();
    private readonly ServiceProvider _services;
    private readonly JobRunner _runner;

    public JobRunnerTests()
    {
        _settings.Current.Claude.RetryBackoffSeconds = 0;
        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddKinorascopeApplication();
        services.AddSingleton<IUnitOfWork>(_store);
        services.AddSingleton<ILibraryRepository>(_store);
        services.AddSingleton<IMediaItemRepository>(_store);
        services.AddSingleton<IQualityAnalysisRepository>(_store);
        services.AddSingleton<IUsageRepository>(_store);
        services.AddSingleton<IAnalysisJobRepository>(_store);
        services.AddSingleton<IJobReadModel>(_store);
        services.AddSingleton<IClock>(_clock);
        services.AddSingleton<IDataFolder>(new FakeDataFolder());
        services.AddSingleton<IReadOnlyLibraryGuard>(new FakeGuard());
        services.AddSingleton<IMediaProbe>(new FakeProbe());
        services.AddSingleton<IDiskConcurrencyLimiter>(new NoLimit());
        services.AddSingleton<IFrameStore>(new FakeFrameStore());
        services.AddSingleton<IFrameCaptureService>(_capture);
        services.AddSingleton<ISettingsStore>(_settings);
        services.AddSingleton<IVisionQualityAssessor>(_assessor);
        services.AddSingleton(Kinorascope.Application.OnlineServices.KnownServices.AnthropicApi);
        services.AddSingleton(Kinorascope.Application.OnlineServices.KnownServices.ClaudeCode);
        services.AddSingleton<IAiQuotaProbe>(_quotaProbe);
        services.AddSingleton<IJobRunnerLock>(_lock);
        services.AddSingleton<IMediaFileScanner>(_scanner);
        services.AddSingleton<ILibraryHistoryRepository>(_store);
        services.AddSingleton<IDriveSpaceReader>(new FakeDrives());
        services.AddSingleton<ICatalogReadModel>(new FakeCatalog(_store));
        services.AddSingleton<Kinorascope.Application.Transcoding.ITranscodeEntryRepository>(new FakeEncodeHistory());
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        _runner = _services.GetRequiredService<JobRunner>();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        _assessor.Gate?.TrySetResult();
        await _runner.ShutdownAsync();
        await _services.DisposeAsync();
    }

    [Fact]
    public async Task A_job_captures_assesses_and_completes_every_item()
    {
        var (library, items) = SeedLibrary(4);
        _assessor.Fallback = _ => FakeAssessor.DvdRip(_clock.UtcNow);
        var jobId = await CreateJobAsync(library);

        (await _runner.StartAsync(jobId, Ct)).ShouldBeTrue();
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);

        var job = _store.Jobs.Single();
        job.Status.ShouldBe(JobStatus.Completed);
        job.Entries.ShouldAllBe(e => e.State == QueueEntryState.Done && e.CompletedStages.HasFlag(JobStages.Capture | JobStages.Ai | JobStages.Score));
        job.Entries.ShouldAllBe(e => e.Outcome != null && e.Outcome.Contains("DvdRip"));
        _assessor.Requests.Count.ShouldBe(4);
        _capture.Requests.Count.ShouldBe(20, "5 frames per item");
        items.ShouldAllBe(i => i.Quality!.AiScore != null);
        _runner.Snapshot!.Done.ShouldBe(4);
        _runner.Snapshot.IsRunning.ShouldBeFalse();
        _runner.RecentLog.ShouldContain(l => l.Kind == JobLogKind.Job && l.Message.StartsWith("Completed", StringComparison.Ordinal));
        _runner.RecentLog.Count(l => l.Kind == JobLogKind.Done).ShouldBe(4);
    }

    [Fact]
    public async Task The_duration_counts_the_plans_five_hour_pauses_only_when_claude_code_answers_first()
    {
        var (library, _) = SeedLibrary(120);
        _settings.Current.QuotaGuard.FiveHourCeilingPercent = 5; // the default cost per title (0.1 %) fills a window every 50 titles

        var withPlan = await PlanAsync(library);
        withPlan.AiCandidates.ShouldBeGreaterThan(100);
        var pauses = TimeSpan.FromHours(5) * (Math.Ceiling(withPlan.AiCandidates / 50.0) - 1);
        pauses.ShouldBeGreaterThan(TimeSpan.Zero);

        // The API answers first: its daily and monthly limits are money the user sets, no window that refills by itself.
        _assessor.Service = ServiceId.AnthropicApi;
        var withApi = await PlanAsync(library);
        withApi.AiCandidates.ShouldBe(withPlan.AiCandidates);
        (withPlan.EstimatedDuration - withApi.EstimatedDuration).ShouldBe(pauses);
    }

    [Fact]
    public async Task Already_assessed_items_are_skipped_by_the_ai_stage()
    {
        var (library, items) = SeedLibrary(3);
        _assessor.Fallback = _ => FakeAssessor.DvdRip(_clock.UtcNow);
        await RunToEndAsync(await CreateJobAsync(library, items: [items[0].Id]));
        _assessor.Requests.Count.ShouldBe(1);

        var plan = await PlanAsync(library);
        plan.Items.Count.ShouldBe(3);
        plan.NeedCapture.ShouldBe(2);
        plan.AlreadyAssessed.ShouldBe(1);
        plan.AiCandidates.ShouldBe(2);
        plan.EstimatedFrameBytes.ShouldBe(2 * PlanJobHandler.EstimatedFrameBytes(ResolutionClass.Sd, 5));
        plan.CostIsMeasured.ShouldBeFalse();

        await RunToEndAsync(await CreateJobAsync(library));
        _assessor.Requests.Count.ShouldBe(3, "the assessed item is not sent again");
        _store.Jobs[1].Entries.Single(e => e.MediaItemId == items[0].Id).Outcome.ShouldBe("already assessed");
    }

    [Fact]
    public async Task The_quota_guard_pauses_the_job_and_a_tick_after_the_reset_resumes_it()
    {
        var (library, _) = SeedLibrary(4);
        _assessor.Fallback = _ => FakeAssessor.DvdRip(_clock.UtcNow);
        var tracker = _services.GetRequiredService<QuotaTracker>();
        var resetsAt = _clock.UtcNow.AddHours(1);
        tracker.Record(QuotaSnapshot.Capture(_clock.UtcNow, new QuotaWindow(0.75, resetsAt), new QuotaWindow(0.40, _clock.UtcNow.AddDays(2)),
            "allowed", "five_hour", QuotaSnapshotSource.RateLimitEvent, false));
        var jobId = await CreateJobAsync(library);

        await RunToEndAsync(jobId);

        var job = _store.Jobs.Single();
        job.Status.ShouldBe(JobStatus.PausedByQuota);
        job.ResumeAtUtc.ShouldBe(resetsAt.AddMinutes(2), "reset + 2 min margin");
        job.Entries.ShouldAllBe(e => e.State == QueueEntryState.Pending, "in-flight items go back to the queue");
        job.CountWithStage(JobStages.Capture).ShouldBeGreaterThan(0);
        _assessor.Requests.ShouldBeEmpty();
        _runner.Snapshot!.Status.ShouldBe(JobStatus.PausedByQuota);

        // Before the reset there is no ping and no AI call — only the frames still missing are captured ahead.
        await _runner.TickAsync(Ct);
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);
        _quotaProbe.Pings.ShouldBe(0);
        _assessor.Requests.ShouldBeEmpty();
        job.Status.ShouldBe(JobStatus.PausedByQuota);
        job.CountWithStage(JobStages.Capture).ShouldBe(4);

        // After the reset a ping confirms the quota and the job resumes.
        _clock.UtcNow = resetsAt.AddMinutes(3);
        _quotaProbe.Snapshot = QuotaSnapshot.Capture(_clock.UtcNow, new QuotaWindow(0.05, _clock.UtcNow.AddHours(5)),
            new QuotaWindow(0.41, _clock.UtcNow.AddDays(2)), "allowed", "five_hour", QuotaSnapshotSource.RateLimitEvent, false);
        await _runner.TickAsync(Ct);
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);

        _quotaProbe.Pings.ShouldBe(1);
        job.Status.ShouldBe(JobStatus.Completed);
        job.CountInState(QueueEntryState.Done).ShouldBe(4);
        _capture.Requests.Count.ShouldBe(20, "frames captured before the pause are reused");
    }

    [Fact]
    public async Task A_tick_after_the_reset_re_pauses_when_the_quota_is_still_above_the_ceiling()
    {
        var (library, _) = SeedLibrary(2);
        var tracker = _services.GetRequiredService<QuotaTracker>();
        tracker.Record(QuotaSnapshot.Capture(_clock.UtcNow, new QuotaWindow(0.75, _clock.UtcNow.AddHours(1)), new QuotaWindow(0.40, _clock.UtcNow.AddDays(2)),
            "allowed", "five_hour", QuotaSnapshotSource.RateLimitEvent, false));
        await RunToEndAsync(await CreateJobAsync(library));

        _clock.UtcNow = _clock.UtcNow.AddHours(2);
        _quotaProbe.Snapshot = QuotaSnapshot.Capture(_clock.UtcNow, new QuotaWindow(0.72, _clock.UtcNow.AddHours(4)),
            new QuotaWindow(0.41, _clock.UtcNow.AddDays(2)), "allowed", "five_hour", QuotaSnapshotSource.RateLimitEvent, false);
        await _runner.TickAsync(Ct);

        _runner.IsRunning.ShouldBeFalse();
        var job = _store.Jobs.Single();
        job.Status.ShouldBe(JobStatus.PausedByQuota);
        job.ResumeAtUtc.ShouldBe(_clock.UtcNow.AddHours(4).AddMinutes(2));
    }

    [Fact]
    public async Task A_quota_paused_job_resumes_before_the_reset_when_a_raised_ceiling_allows_it()
    {
        var (library, _) = SeedLibrary(3);
        _assessor.Fallback = _ => FakeAssessor.DvdRip(_clock.UtcNow);
        _settings.Current.QuotaGuard.WeeklyCeilingPercent = 50;
        var weeklyReset = _clock.UtcNow.AddDays(1);
        _services.GetRequiredService<QuotaTracker>().Record(QuotaSnapshot.Capture(_clock.UtcNow, new QuotaWindow(0.20, _clock.UtcNow.AddHours(2)),
            new QuotaWindow(0.52, weeklyReset), "allowed", "seven_day", QuotaSnapshotSource.RateLimitEvent, false));
        await RunToEndAsync(await CreateJobAsync(library));

        var job = _store.Jobs.Single();
        job.Status.ShouldBe(JobStatus.PausedByQuota);
        job.ResumeAtUtc.ShouldBe(weeklyReset.AddMinutes(2));

        // Still at the ceiling: no ping and no AI call before the reset (only the frames are captured ahead).
        await _runner.TickAsync(Ct);
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);
        _quotaProbe.Pings.ShouldBe(0);
        _assessor.Requests.ShouldBeEmpty();

        // The user raises the weekly ceiling: the next tick confirms the quota with one ping and the job goes on a day early.
        _settings.Current.QuotaGuard.WeeklyCeilingPercent = 80;
        _clock.UtcNow = _clock.UtcNow.AddMinutes(1);
        _quotaProbe.Snapshot = QuotaSnapshot.Capture(_clock.UtcNow, new QuotaWindow(0.21, _clock.UtcNow.AddHours(2)),
            new QuotaWindow(0.52, weeklyReset), "allowed", "seven_day", QuotaSnapshotSource.RateLimitEvent, false);
        await _runner.TickAsync(Ct);
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);

        _quotaProbe.Pings.ShouldBe(1);
        job.Status.ShouldBe(JobStatus.Completed);
        _assessor.Requests.Count.ShouldBe(3);
        _runner.RecentLog.ShouldContain(l => l.Message.StartsWith("The quota is below the ceilings again", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_limit_the_snapshot_does_not_show_is_tried_early_only_once_per_interval()
    {
        // The provider refuses the call although its own quota report is below both ceilings: an early resume every tick would
        // cost a ping and a refused call each time.
        var (library, _) = SeedLibrary(1);
        Func<DateTime, QuotaSnapshot> below = at => QuotaSnapshot.Capture(at, new QuotaWindow(0.20, at.AddHours(2)), new QuotaWindow(0.30, at.AddDays(2)),
            "allowed", "five_hour", QuotaSnapshotSource.RateLimitEvent, false);
        _assessor.Fallback = _ => VisionAssessmentOutcome.Fail(AiFailureKind.QuotaLimitReached, "You've hit your limit",
            new AiCallReport(_clock.UtcNow, "m", TokenUsage.None, null, null, 100, 1, below(_clock.UtcNow)), _clock.UtcNow.AddHours(3));
        _quotaProbe.Snapshot = below(_clock.UtcNow);
        await RunToEndAsync(await CreateJobAsync(library));
        var job = _store.Jobs.Single();
        job.Status.ShouldBe(JobStatus.PausedByQuota);
        _assessor.Requests.Count.ShouldBe(1);

        await _runner.TickAsync(Ct);
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);
        _quotaProbe.Pings.ShouldBe(1, "the ceilings allow: one early try");
        _assessor.Requests.Count.ShouldBe(2);
        job.Status.ShouldBe(JobStatus.PausedByQuota);

        _clock.UtcNow = _clock.UtcNow.Add(JobRunner.EarlyResumeInterval - TimeSpan.FromMinutes(1));
        await _runner.TickAsync(Ct);
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);
        _quotaProbe.Pings.ShouldBe(1, "no second try within the interval");
        _assessor.Requests.Count.ShouldBe(2);

        _clock.UtcNow = _clock.UtcNow.AddMinutes(2);
        await _runner.TickAsync(Ct);
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);
        _quotaProbe.Pings.ShouldBe(2);
        _assessor.Requests.Count.ShouldBe(3);
    }

    [Fact]
    public async Task During_a_quota_pause_frames_are_captured_ahead_without_ai()
    {
        var (library, _) = SeedLibrary(3);
        _assessor.Fallback = _ => FakeAssessor.DvdRip(_clock.UtcNow);
        await CreateJobAsync(library);
        var job = _store.Jobs.Single();
        var resumeAt = _clock.UtcNow.AddHours(1);
        job.Start(_clock.UtcNow);
        job.PauseForQuota(resumeAt, "5-hour ceiling", _clock.UtcNow);

        await _runner.TickAsync(Ct);
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);

        job.Status.ShouldBe(JobStatus.PausedByQuota);
        job.Entries.ShouldAllBe(e => e.State == QueueEntryState.Pending && e.CompletedStages.HasFlag(JobStages.Capture));
        _capture.Requests.Count.ShouldBe(15);
        _assessor.Requests.ShouldBeEmpty();
        _quotaProbe.Pings.ShouldBe(0);
        _runner.RecentLog.ShouldContain(l => l.Message.StartsWith("Capture-ahead finished", StringComparison.Ordinal));

        await _runner.TickAsync(Ct);
        _runner.IsRunning.ShouldBeFalse("nothing is left to capture");

        _clock.UtcNow = resumeAt.AddMinutes(1);
        _quotaProbe.Snapshot = QuotaSnapshot.Capture(_clock.UtcNow, new QuotaWindow(0.05, _clock.UtcNow.AddHours(5)),
            new QuotaWindow(0.41, _clock.UtcNow.AddDays(2)), "allowed", "five_hour", QuotaSnapshotSource.RateLimitEvent, false);
        await _runner.TickAsync(Ct);
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);

        job.Status.ShouldBe(JobStatus.Completed);
        _assessor.Requests.Count.ShouldBe(3);
        _capture.Requests.Count.ShouldBe(15, "the frames captured ahead are used");
    }

    [Fact]
    public async Task Capture_ahead_yields_to_the_ai_when_the_quota_pause_is_over()
    {
        var (library, _) = SeedLibrary(2);
        _assessor.Fallback = _ => FakeAssessor.DvdRip(_clock.UtcNow);
        _capture.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await CreateJobAsync(library);
        var job = _store.Jobs.Single();
        var resumeAt = _clock.UtcNow.AddHours(1);
        job.Start(_clock.UtcNow);
        job.PauseForQuota(resumeAt, "5-hour ceiling", _clock.UtcNow);

        await _runner.TickAsync(Ct);
        await _capture.CallStarted.Task.WaitAsync(Timeout, Ct);
        _runner.IsCapturingAhead.ShouldBeTrue();
        _runner.Snapshot!.Status.ShouldBe(JobStatus.PausedByQuota);

        await _runner.TickAsync(Ct);
        _runner.IsCapturingAhead.ShouldBeTrue("the pause is not over yet");

        _capture.Gate = null;
        _clock.UtcNow = resumeAt.AddMinutes(1);
        _quotaProbe.Snapshot = QuotaSnapshot.Capture(_clock.UtcNow, new QuotaWindow(0.05, _clock.UtcNow.AddHours(5)),
            new QuotaWindow(0.41, _clock.UtcNow.AddDays(2)), "allowed", "five_hour", QuotaSnapshotSource.RateLimitEvent, false);
        await _runner.TickAsync(Ct).WaitAsync(Timeout, Ct);
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);

        job.Status.ShouldBe(JobStatus.Completed);
        job.CountInState(QueueEntryState.Done).ShouldBe(2);
        _quotaProbe.Pings.ShouldBe(1);
    }

    [Fact]
    public async Task Pausing_capture_ahead_turns_the_quota_pause_into_a_user_pause()
    {
        var (library, _) = SeedLibrary(2);
        _capture.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobId = await CreateJobAsync(library);
        var job = _store.Jobs.Single();
        job.Start(_clock.UtcNow);
        job.PauseForQuota(_clock.UtcNow.AddHours(1), "5-hour ceiling", _clock.UtcNow);
        await _runner.TickAsync(Ct);
        await _capture.CallStarted.Task.WaitAsync(Timeout, Ct);

        await _runner.PauseJobAsync(jobId, Ct).WaitAsync(Timeout, Ct);

        job.Status.ShouldBe(JobStatus.Paused);
        job.CountInState(QueueEntryState.InProgress).ShouldBe(0);
        await _runner.TickAsync(Ct);
        _runner.IsRunning.ShouldBeFalse("a user pause does not capture ahead");
    }

    [Fact]
    public async Task A_job_interrupted_by_a_crash_resumes_at_the_next_start()
    {
        var (library, _) = SeedLibrary(3);
        _assessor.Fallback = _ => FakeAssessor.DvdRip(_clock.UtcNow);
        await CreateJobAsync(library);
        var job = _store.Jobs.Single();
        job.Start(_clock.UtcNow);
        var interrupted = job.TakeNext(_clock.UtcNow)!; // Running with an entry in progress — the state a crash leaves behind

        await _runner.TickAsync(Ct);
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);

        job.Status.ShouldBe(JobStatus.Completed);
        interrupted.State.ShouldBe(QueueEntryState.Done);
        interrupted.Attempts.ShouldBe(2);
        _runner.RecentLog.ShouldContain(l => l.Message == "Resumed after a restart.");
    }

    [Fact]
    public async Task Pause_requeues_the_in_flight_items_and_resume_finishes_the_job()
    {
        var (library, _) = SeedLibrary(3);
        _assessor.Fallback = _ => FakeAssessor.DvdRip(_clock.UtcNow);
        _assessor.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobId = await CreateJobAsync(library);

        (await _runner.StartAsync(jobId, Ct)).ShouldBeTrue();
        await _assessor.CallStarted.Task.WaitAsync(Timeout, Ct);
        await _runner.PauseAsync().WaitAsync(Timeout, Ct);

        var job = _store.Jobs.Single();
        job.Status.ShouldBe(JobStatus.Paused);
        job.StatusReason.ShouldBe(AnalysisJob.UserPauseReason);
        job.CountInState(QueueEntryState.InProgress).ShouldBe(0);
        job.CountInState(QueueEntryState.Done).ShouldBe(0);
        job.CountInState(QueueEntryState.Failed).ShouldBe(0, "a CLI call killed by the pause is re-queued, not failed");

        _assessor.Gate = null;
        (await _runner.StartAsync(jobId, Ct)).ShouldBeTrue();
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);

        job.Status.ShouldBe(JobStatus.Completed);
        job.CountInState(QueueEntryState.Done).ShouldBe(3);
    }

    [Fact]
    public async Task An_app_exit_during_a_pause_keeps_the_job_paused()
    {
        var (library, _) = SeedLibrary(2);
        _assessor.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobId = await CreateJobAsync(library);
        (await _runner.StartAsync(jobId, Ct)).ShouldBeTrue();
        await _assessor.CallStarted.Task.WaitAsync(Timeout, Ct);

        await Task.WhenAll(_runner.PauseAsync(), _runner.ShutdownAsync()).WaitAsync(Timeout, Ct);

        _store.Jobs.Single().Status.ShouldBe(JobStatus.Paused, "the weaker shutdown must not replace the pause");
    }

    [Fact]
    public async Task Rescore_is_refused_while_a_job_pipeline_runs()
    {
        var (library, _) = SeedLibrary(1);
        _assessor.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobId = await CreateJobAsync(library);
        (await _runner.StartAsync(jobId, Ct)).ShouldBeTrue();
        await _assessor.CallStarted.Task.WaitAsync(Timeout, Ct);

        await using (var scope = _services.CreateAsyncScope())
        {
            var rescore = scope.ServiceProvider.GetRequiredService<RescoreHandler>();
            var error = await Should.ThrowAsync<InvalidOperationException>(() => rescore.HandleAsync(new RescoreCommand(null), null, Ct));
            error.Message.ShouldBe(RescoreHandler.JobRunningMessage);
        }

        await _runner.CancelRunningAsync().WaitAsync(Timeout, Ct);
        await using (var scope = _services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<RescoreHandler>().HandleAsync(new RescoreCommand(null), null, Ct)).Items.ShouldBe(1);
        }
    }

    [Fact]
    public async Task Cancel_stops_the_job_for_good()
    {
        var (library, _) = SeedLibrary(2);
        _assessor.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobId = await CreateJobAsync(library);
        (await _runner.StartAsync(jobId, Ct)).ShouldBeTrue();
        await _assessor.CallStarted.Task.WaitAsync(Timeout, Ct);

        await _runner.CancelAsync(jobId, Ct).WaitAsync(Timeout, Ct);

        var job = _store.Jobs.Single();
        job.Status.ShouldBe(JobStatus.Cancelled);
        job.IsOpen.ShouldBeFalse();
        (await _runner.StartAsync(jobId, Ct)).ShouldBeTrue();
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);
        job.Status.ShouldBe(JobStatus.Cancelled, "a cancelled job never runs again");
    }

    [Fact]
    public async Task Failed_items_can_be_retried()
    {
        var (library, _) = SeedLibrary(2);
        var report = new AiCallReport(_clock.UtcNow, "sonnet", TokenUsage.None, null, null, 1000, 0, null);
        _assessor.Fallback = _ => VisionAssessmentOutcome.Fail(AiFailureKind.InvalidOutput, "bad json", report);
        var jobId = await CreateJobAsync(library);
        await RunToEndAsync(jobId);

        var job = _store.Jobs.Single();
        job.Status.ShouldBe(JobStatus.Completed);
        job.CountInState(QueueEntryState.Failed).ShouldBe(2);
        _assessor.Requests.Count.ShouldBe(6, "1 attempt + 2 retries per item");
        var overview = await _services.CreateScope().ServiceProvider.GetRequiredService<GetJobOverviewHandler>().HandleAsync(Ct);
        overview.Failures.Count.ShouldBe(2);
        overview.Failures[0].Outcome!.ShouldContain("bad json");

        _assessor.Fallback = _ => FakeAssessor.DvdRip(_clock.UtcNow);
        (await _runner.RetryFailedAsync(jobId, Ct)).ShouldBe(2);
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);

        job.Status.ShouldBe(JobStatus.Completed);
        job.CountInState(QueueEntryState.Done).ShouldBe(2);
        _capture.Requests.Count.ShouldBe(10, "the retry reuses the captured frames");
    }

    [Fact]
    public async Task A_user_pause_during_the_quota_ping_wins_over_the_auto_resume()
    {
        var (library, _) = SeedLibrary(2);
        _assessor.Fallback = _ => FakeAssessor.DvdRip(_clock.UtcNow);
        var jobId = await CreateJobAsync(library);
        var job = _store.Jobs.Single();
        job.Start(_clock.UtcNow);
        job.PauseForQuota(_clock.UtcNow.AddMinutes(-1), "5-hour ceiling", _clock.UtcNow);
        foreach (var entry in job.Entries)
        {
            job.TakeNext(_clock.UtcNow);
        }

        _quotaProbe.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _quotaProbe.Snapshot = QuotaSnapshot.Capture(_clock.UtcNow, new QuotaWindow(0.05, _clock.UtcNow.AddHours(5)),
            new QuotaWindow(0.41, _clock.UtcNow.AddDays(2)), "allowed", "five_hour", QuotaSnapshotSource.RateLimitEvent, false);

        var tick = _runner.TickAsync(Ct);
        await _quotaProbe.PingStarted.Task.WaitAsync(Timeout, Ct);
        await _runner.PauseJobAsync(jobId, Ct);
        _quotaProbe.Gate.SetResult();
        await tick.WaitAsync(Timeout, Ct);
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);

        job.Status.ShouldBe(JobStatus.Paused, "the explicit pause must not be overridden");
        _assessor.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_database_error_stops_the_job_visibly_and_leaves_no_item_in_progress()
    {
        var (library, _) = SeedLibrary(3);
        _assessor.Fallback = _ => FakeAssessor.DvdRip(_clock.UtcNow);
        var jobId = await CreateJobAsync(library);
        var failAt = _store.SaveCount + 4;
        _store.FailSave = n => n == failAt;

        (await _runner.StartAsync(jobId, Ct)).ShouldBeTrue();
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);

        var job = _store.Jobs.Single();
        job.Status.ShouldBe(JobStatus.Paused);
        job.StatusReason!.ShouldStartWith("Stopped by an error: database is locked");
        job.CountInState(QueueEntryState.InProgress).ShouldBe(0);
        _runner.IsRunning.ShouldBeFalse();
        _runner.RecentLog.ShouldContain(l => l.Kind == JobLogKind.Failed && l.Message.Contains("database is locked", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Failed_items_of_a_completed_job_stay_retryable_after_a_restart()
    {
        var (library, _) = SeedLibrary(1);
        var report = new AiCallReport(_clock.UtcNow, "sonnet", TokenUsage.None, null, null, 1000, 0, null);
        _assessor.Fallback = _ => VisionAssessmentOutcome.Fail(AiFailureKind.InvalidOutput, "bad json", report);
        await RunToEndAsync(await CreateJobAsync(library));

        // A fresh runner (new process) knows nothing about the finished job.
        var restarted = new JobRunner(_services.GetRequiredService<IServiceScopeFactory>(), _settings, _clock, _lock, NullLogger<JobRunner>.Instance);
        var overview = await new GetJobOverviewHandler(_store, restarted).HandleAsync(Ct);

        overview.Current.ShouldNotBeNull().Status.ShouldBe(JobStatus.Completed);
        overview.Current.Failed.ShouldBe(1);
        overview.Failures.ShouldHaveSingleItem();

        _assessor.Fallback = _ => FakeAssessor.DvdRip(_clock.UtcNow);
        (await restarted.RetryFailedAsync(overview.Current.JobId, Ct)).ShouldBe(1);
        await restarted.WaitAsync().WaitAsync(Timeout, Ct);
        _store.Jobs.Single().CountInState(QueueEntryState.Done).ShouldBe(1);
    }

    [Fact]
    public async Task A_job_without_the_capture_stage_skips_items_without_frames()
    {
        var (library, _) = SeedLibrary(2);
        var plan = await PlanAsync(library, JobStages.Ai | JobStages.Score);
        plan.WithoutFrames.ShouldBe(2);
        plan.NeedCapture.ShouldBe(0);
        plan.AiCandidates.ShouldBe(0);

        await RunToEndAsync(await CreateJobAsync(library, stages: JobStages.Ai | JobStages.Score));

        var job = _store.Jobs.Single();
        job.Status.ShouldBe(JobStatus.Completed);
        job.CountInState(QueueEntryState.Skipped).ShouldBe(2);
        _capture.Requests.ShouldBeEmpty();
        _assessor.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_precise_second_opinion_stopped_by_the_quota_is_made_up_after_the_resume()
    {
        var (library, items) = SeedLibrary(1);
        var report = new AiCallReport(_clock.UtcNow, "m", new TokenUsage(2, 0, 4000, 250, 0), 1_000_000, 0.02, 2700, 2, null);
        _assessor.Outcomes.Enqueue(VisionAssessmentOutcome.Success(
            new VisionVerdict(1.5, SourceType.Cam, 0.9, QualityFlags.AudienceSilhouettes, "heads", [], "claude-sonnet-5-5", "v1"), report));
        _assessor.Outcomes.Enqueue(VisionAssessmentOutcome.Fail(AiFailureKind.QuotaLimitReached, "You've hit your session limit", null, _clock.UtcNow.AddHours(1)));
        _assessor.Outcomes.Enqueue(VisionAssessmentOutcome.Success(
            new VisionVerdict(5.5, SourceType.DvdRip, 0.8, QualityFlags.None, "clean SD", [], "claude-opus-5-5", "v1"), report));
        var result = await CreateAsync(new JobRequest("precise", [library.Id], null, JobStages.All, new JobOptions(true, false, true, null)));

        await RunToEndAsync(result.Value.JobId);
        var job = _store.Jobs.Single();
        job.Status.ShouldBe(JobStatus.PausedByQuota);
        job.ResumeAtUtc.ShouldBe(_clock.UtcNow.AddHours(1).AddMinutes(2), "a CLI-reported limit also gets the 2-minute margin");
        job.Entries.Single().State.ShouldBe(QueueEntryState.Pending);

        _clock.UtcNow = _clock.UtcNow.AddHours(1).AddMinutes(3);
        _quotaProbe.Snapshot = QuotaSnapshot.Capture(_clock.UtcNow, new QuotaWindow(0.05, _clock.UtcNow.AddHours(5)),
            new QuotaWindow(0.41, _clock.UtcNow.AddDays(2)), "allowed", "five_hour", QuotaSnapshotSource.RateLimitEvent, false);
        await _runner.TickAsync(Ct);
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);

        job.Status.ShouldBe(JobStatus.Completed);
        _assessor.Requests.Select(r => r.Purpose).ShouldBe([AiCallPurpose.Assessment, AiCallPurpose.SecondOpinion, AiCallPurpose.SecondOpinion]);
        items.Single().Quality!.SourceType.ShouldBe(SourceType.DvdRip);
    }

    [Fact]
    public async Task A_tick_shows_the_progress_of_a_job_that_another_process_runs()
    {
        var (library, _) = SeedLibrary(2);
        await CreateJobAsync(library);
        var job = _store.Jobs.Single();
        job.Start(_clock.UtcNow);
        job.FinishEntryWithOutcome(job.TakeNext(_clock.UtcNow)!.Id, QueueEntryState.Done, "AI 5.5 DvdRip", _clock.UtcNow);
        _lock.HeldElsewhere = true;
        JobSnapshot? published = null;
        _runner.Changed += (_, s) => published = s;

        await _runner.TickAsync(Ct);

        published.ShouldNotBeNull().Done.ShouldBe(1);
        published.IsRunning.ShouldBeFalse();
        _runner.IsLockedByAnotherProcess.ShouldBeTrue();
        await Should.ThrowAsync<InvalidOperationException>(() => _runner.PauseJobAsync(job.Id, Ct));
    }

    [Fact]
    public async Task Another_process_holding_the_lock_blocks_start_and_tick()
    {
        var (library, _) = SeedLibrary(1);
        var jobId = await CreateJobAsync(library);
        _store.Jobs.Single().Start(_clock.UtcNow);
        _lock.HeldElsewhere = true;

        (await _runner.StartAsync(jobId, Ct)).ShouldBeFalse();
        _runner.IsLockedByAnotherProcess.ShouldBeTrue();
        await _runner.TickAsync(Ct);
        _runner.IsRunning.ShouldBeFalse();
        _quotaProbe.Pings.ShouldBe(0);

        _lock.HeldElsewhere = false;
        _assessor.Fallback = _ => FakeAssessor.DvdRip(_clock.UtcNow);
        await _runner.TickAsync(Ct);
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);
        _store.Jobs.Single().Status.ShouldBe(JobStatus.Completed);
        _runner.IsLockedByAnotherProcess.ShouldBeFalse();
    }

    [Fact]
    public async Task A_job_started_while_a_re_encode_holds_the_pipeline_starts_when_the_hold_ends()
    {
        // a library sync's job was refused during Analyse & suggest and waited a day as Pending.
        var (library, _) = SeedLibrary(1);
        var jobId = await CreateJobAsync(library);
        var hold = await _runner.SuspendForTranscodeAsync(Ct);

        (await _runner.StartAsync(jobId, Ct)).ShouldBeFalse();
        await _runner.TickAsync(Ct);
        _runner.IsRunning.ShouldBeFalse();
        _store.Jobs.Single().Status.ShouldBe(JobStatus.Pending);

        hold.Dispose();
        _assessor.Fallback = _ => FakeAssessor.DvdRip(_clock.UtcNow);
        await _runner.TickAsync(Ct);
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);
        _store.Jobs.Single().Status.ShouldBe(JobStatus.Completed);
    }

    [Fact]
    public async Task A_pending_job_nobody_started_stays_pending_after_a_tick()
    {
        var (library, _) = SeedLibrary(1);
        await CreateJobAsync(library);

        await _runner.TickAsync(Ct);

        _runner.IsRunning.ShouldBeFalse();
        _store.Jobs.Single().Status.ShouldBe(JobStatus.Pending);
    }

    [Fact]
    public async Task Only_one_job_may_be_open_and_an_empty_scope_is_rejected()
    {
        var (library, _) = SeedLibrary(1);
        await CreateJobAsync(library);

        var second = await CreateAsync(new JobRequest("second", [library.Id], null, JobStages.All, JobOptions.Default));
        second.Error!.Code.ShouldBe(CreateJobHandler.AnotherJobOpenCode);
        second.Error.Message.ShouldBe("DivX job");

        _store.Jobs.Single().Cancel(_clock.UtcNow);
        var empty = await CreateAsync(new JobRequest("empty", [LibraryId.New()], null, JobStages.All, JobOptions.Default));
        empty.Error!.Code.ShouldBe(CreateJobHandler.EmptyScopeCode);
    }

    [Fact]
    public async Task Capture_only_jobs_finish_without_ai()
    {
        var (library, items) = SeedLibrary(2);
        await RunToEndAsync(await CreateJobAsync(library, stages: JobStages.Probe | JobStages.Capture | JobStages.Score));

        _store.Jobs.Single().Status.ShouldBe(JobStatus.Completed);
        _assessor.Requests.ShouldBeEmpty();
        items.ShouldAllBe(i => i.Quality != null && i.Quality.AiScore == null);
    }

    [Fact]
    public async Task Sync_queues_new_and_changed_items_in_a_new_job_and_only_hides_items_whose_files_are_gone()
    {
        var (library, items) = SeedLibrary(3);
        items[1].SetUserVerdict(UserVerdictKind.ToReplace, null, _clock.UtcNow);
        _assessor.Fallback = _ => FakeAssessor.DvdRip(_clock.UtcNow);
        _scanner.ByRoot[library.RootPath] = new LibraryListing(
            [
                new ScannedFile(items[0].MainFile.RelativePath, 700, Written),
                new ScannedFile(items[1].MainFile.RelativePath, 4_000, Written.AddYears(5)), // replaced by a better version
                new ScannedFile(@"New (2020)\New (2020).avi", 700, Written),
            ],
            [],
            []);

        var report = (await SyncAsync()).Value;

        (report.NewItems, report.ChangedItems, report.NewlyMissing, report.MissingTotal, report.ClearedDecisions).ShouldBe((1, 1, 1, 1, 1));
        report.Unanalysed.ShouldBe(1, "Movie 1 was never analysed (e.g. found by an older build) — queued too");
        report.JobAction.ShouldBe(SyncJobAction.Created);
        report.QueuedItems.ShouldBe(3);
        report.HasDriveWarning.ShouldBeFalse();
        _store.Items.Count.ShouldBe(4, "nothing is deleted by the sync");
        items[2].Presence.ShouldBe(ItemPresence.Missing);
        items[1].UserVerdict.ShouldBeNull("the replaced film starts without the earlier decision");

        await _runner.WaitAsync().WaitAsync(Timeout, Ct);
        var job = _store.Jobs.ShouldHaveSingleItem();
        job.Name.ShouldStartWith("Library changes — ");
        job.Status.ShouldBe(JobStatus.Completed);
        job.Entries.Select(e => e.MediaItemId).ShouldBe([items[0].Id, items[1].Id, _store.Items.Single(i => i.Title.Title == "New").Id], ignoreOrder: true);
        _assessor.Requests.Count.ShouldBe(3);
    }

    [Fact]
    public async Task Sync_suspends_the_running_job_adds_the_changes_to_it_and_the_job_resumes_afterwards()
    {
        var (library, items) = SeedLibrary(2);
        _assessor.Gate = new TaskCompletionSource();
        var jobId = await CreateJobAsync(library);
        (await _runner.StartAsync(jobId, Ct)).ShouldBeTrue();
        await _assessor.CallStarted.Task.WaitAsync(Timeout, Ct);
        _scanner.ByRoot[library.RootPath] = new LibraryListing(
            [
                new ScannedFile(items[0].MainFile.RelativePath, 900, Written.AddDays(1)),
                new ScannedFile(items[1].MainFile.RelativePath, 700, Written),
                new ScannedFile(@"New (2020)\New (2020).avi", 700, Written),
            ],
            [],
            []);

        var report = (await SyncAsync()).Value;

        report.JobAction.ShouldBe(SyncJobAction.AddedToOpenJob);
        report.QueuedItems.ShouldBe(2);
        _runner.IsRunning.ShouldBeFalse();
        var job = _store.Jobs.ShouldHaveSingleItem();
        job.Status.ShouldBe(JobStatus.Running, "the job keeps its status and resumes after the sync");
        job.Entries.Count.ShouldBe(3);
        job.Entries.ShouldAllBe(e => e.State == QueueEntryState.Pending);

        _assessor.Gate.TrySetResult();
        _assessor.Fallback = _ => FakeAssessor.DvdRip(_clock.UtcNow);
        await _runner.TickAsync(Ct);
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);
        job.Status.ShouldBe(JobStatus.Completed);
        job.Entries.ShouldAllBe(e => e.State == QueueEntryState.Done);
        items[0].Quality.ShouldNotBeNull().AiScore.ShouldNotBeNull();
    }

    [Fact]
    public async Task Sync_is_refused_while_another_process_runs_jobs_and_skips_a_library_whose_drive_is_missing()
    {
        var (library, items) = SeedLibrary(1);
        _assessor.Fallback = _ => FakeAssessor.DvdRip(_clock.UtcNow);
        await RunToEndAsync(await CreateJobAsync(library)); // analysed already — an unchanged sync has nothing to queue
        var series = Library.Create("Series", @"E:\Series", LibraryKind.Series, ScoringProfile.StandardDefinition, _clock.UtcNow);
        _store.Libraries.Add(series);
        _scanner.UnavailableRoots.Add(series.RootPath);
        _scanner.ByRoot[library.RootPath] = new LibraryListing([new ScannedFile(items[0].MainFile.RelativePath, 700, Written)], [], []);
        _lock.HeldElsewhere = true;

        (await SyncAsync()).Error!.Code.ShouldBe(SyncLibrariesHandler.RunsElsewhereCode);

        _lock.HeldElsewhere = false;
        var report = (await SyncAsync()).Value;
        report.Libraries.Count.ShouldBe(2);
        report.Libraries.Single(l => l.LibraryId == series.Id).Error.ShouldNotBeNull();
        report.Libraries.Single(l => l.LibraryId == library.Id).Scan.ShouldNotBeNull().ItemsFound.ShouldBe(1);
        report.JobAction.ShouldBe(SyncJobAction.None);
        _store.Jobs.ShouldHaveSingleItem().Status.ShouldBe(JobStatus.Completed, "only the job that analysed the item");
    }

    private async Task<Result<SyncReport>> SyncAsync()
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SyncLibrariesHandler>().HandleAsync(new SyncLibrariesCommand(), null, Ct);
    }

    private async Task RunToEndAsync(AnalysisJobId jobId)
    {
        (await _runner.StartAsync(jobId, Ct)).ShouldBeTrue();
        await _runner.WaitAsync().WaitAsync(Timeout, Ct);
    }

    private async Task<AnalysisJobId> CreateJobAsync(Library library, IReadOnlyList<MediaItemId>? items = null, JobStages stages = JobStages.All)
    {
        var result = await CreateAsync(new JobRequest("DivX job", [library.Id], items, stages, JobOptions.Default));
        return result.Value.JobId;
    }

    private async Task<Result<(AnalysisJobId JobId, JobPlan Plan)>> CreateAsync(JobRequest request)
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<CreateJobHandler>().HandleAsync(request, Ct);
    }

    private async Task<JobPlan> PlanAsync(Library library, JobStages stages = JobStages.All)
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PlanJobHandler>()
            .HandleAsync(new JobRequest("plan", [library.Id], null, stages, JobOptions.Default), Ct);
    }

    private (Library Library, List<MediaItem> Items) SeedLibrary(int count)
    {
        var library = Library.Create("DivX", @"D:\Movies DivX", LibraryKind.Movies, ScoringProfile.StandardDefinition, _clock.UtcNow);
        var files = Enumerable.Range(1, count).Select(i => new ScannedFile($@"Movie {i} (200{i % 10})\Movie {i} (200{i % 10}).avi", 700, Written)).ToList();
        var items = LibraryLayoutInterpreter.Interpret(new LibraryListing(files, [], []), LibraryKind.Movies, ScanOptions.Default)
            .Select(candidate =>
            {
                var item = MediaItem.Discover(library.Id, candidate, _clock.UtcNow);
                item.RecordProbe(item.MainFile.Id, Profiles.Divx(), _clock.UtcNow);
                item.RefreshTechnicalFacts(TechnicalScoringPolicy.Default, _clock.UtcNow);
                return item;
            })
            .ToList();
        _store.Libraries.Add(library);
        _store.Items.AddRange(items);
        return (library, items);
    }
}
