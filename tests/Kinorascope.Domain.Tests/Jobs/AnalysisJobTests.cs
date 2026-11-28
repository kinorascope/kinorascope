using Kinorascope.Domain.Common;
using Kinorascope.Domain.Jobs;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Jobs;

public sealed class AnalysisJobTests
{
    [Fact]
    public void Takes_highest_priority_first_and_completes_when_all_entries_finish()
    {
        var low = MediaItemId.New();
        var high = MediaItemId.New();
        var job = AnalysisJob.Create("DivX", JobStages.All, JobOptions.Default, [(low, 1), (high, 5)], TestData.Now);
        job.Start(TestData.Now);

        var first = job.TakeNext(TestData.Now)!;
        first.MediaItemId.ShouldBe(high);
        first.Attempts.ShouldBe(1);
        job.FinishEntry(first.Id, QueueEntryState.Done, null, TestData.Now);

        var second = job.TakeNext(TestData.Now)!;
        job.FinishEntry(second.Id, QueueEntryState.Failed, "ffmpeg failed", TestData.Now);

        job.Status.ShouldBe(JobStatus.Completed);
        job.FinishedCount.ShouldBe(2);
        job.TakeNext(TestData.Now).ShouldBeNull();
    }

    [Fact]
    public void Restart_returns_interrupted_entries_to_the_queue()
    {
        var job = AnalysisJob.Create("HD", JobStages.Capture, JobOptions.Default, [(MediaItemId.New(), 1)], TestData.Now);
        job.Start(TestData.Now);
        var entry = job.TakeNext(TestData.Now)!;
        entry.State.ShouldBe(QueueEntryState.InProgress);

        job.Start(TestData.Now.AddMinutes(1));

        entry.State.ShouldBe(QueueEntryState.Pending);
    }

    [Fact]
    public void Quota_pause_stores_resume_time_and_blocks_taking_work()
    {
        var job = AnalysisJob.Create("DivX", JobStages.Ai, JobOptions.Default, [(MediaItemId.New(), 1)], TestData.Now);
        job.Start(TestData.Now);

        job.PauseForQuota(TestData.Now.AddHours(2), "5-hour ceiling", TestData.Now);

        job.Status.ShouldBe(JobStatus.PausedByQuota);
        job.ResumeAtUtc.ShouldBe(TestData.Now.AddHours(2));
        job.TakeNext(TestData.Now).ShouldBeNull();
    }

    [Fact]
    public void Enqueue_adds_new_items_and_restarts_finished_ones_but_never_touches_work_in_progress()
    {
        var done = MediaItemId.New();
        var busy = MediaItemId.New();
        var job = AnalysisJob.Create("All", JobStages.All, JobOptions.Default, [(done, 5), (busy, 1)], TestData.Now);
        job.Start(TestData.Now);
        var first = job.TakeNext(TestData.Now)!;
        job.MarkStageDone(first.Id, JobStages.Capture, TestData.Now);
        job.FinishEntryWithOutcome(first.Id, QueueEntryState.Done, "AI 4.8 DvdRip", TestData.Now);
        var second = job.TakeNext(TestData.Now)!;
        second.MediaItemId.ShouldBe(busy);
        var added = MediaItemId.New();

        var count = job.Enqueue([(added, 3), (done, 7), (busy, 9), (added, 4)], TestData.Now.AddMinutes(1));

        count.ShouldBe(2);
        job.Entries.Count.ShouldBe(3);
        var restarted = job.Entries.Single(e => e.MediaItemId == done);
        (restarted.State, restarted.CompletedStages, restarted.Outcome, restarted.Attempts, restarted.Priority)
            .ShouldBe((QueueEntryState.Pending, JobStages.None, (string?)null, 0, 7));
        job.Entries.Single(e => e.MediaItemId == busy).State.ShouldBe(QueueEntryState.InProgress);
        job.Entries.Single(e => e.MediaItemId == added).Priority.ShouldBe(3);
    }

    [Fact]
    public void Enqueue_is_refused_for_a_closed_job()
    {
        var job = AnalysisJob.Create("x", JobStages.All, JobOptions.Default, [(MediaItemId.New(), 1)], TestData.Now);
        job.Cancel(TestData.Now);

        Should.Throw<DomainException>(() => job.Enqueue([(MediaItemId.New(), 1)], TestData.Now));
    }

    [Fact]
    public void Jobs_need_stages_and_cannot_restart_after_cancel()
    {
        Should.Throw<DomainException>(() => AnalysisJob.Create("x", JobStages.None, JobOptions.Default, [], TestData.Now));

        var job = AnalysisJob.Create("x", JobStages.All, JobOptions.Default, [], TestData.Now);
        job.Cancel(TestData.Now);
        Should.Throw<DomainException>(() => job.Start(TestData.Now));
    }
}
