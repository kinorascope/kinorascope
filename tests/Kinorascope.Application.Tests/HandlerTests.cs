using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Usage;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Catalog.Scanning;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Domain.Usage;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

public sealed class HandlerTests
{
    private readonly FakeStore _store = new();
    private readonly FakeEncodeHistory _encodes = new();
    private readonly FakeClock _clock = new();
    private readonly FakeGuard _guard = new();
    private readonly FakeScanner _scanner = new();
    private readonly FakeProbe _probe = new();
    private readonly FakeCapture _capture = new();
    private readonly FakeFrameStore _frames = new();
    private readonly FakeSettings _settings = new();
    private readonly FakeAssessor _assessor = new();
    private readonly QuotaTracker _tracker = new();

    private static readonly DateTime Written = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Add_library_rejects_overlaps_and_the_data_folder_and_feeds_the_guard()
    {
        var handler = AddLibraryHandler();

        (await handler.HandleAsync(new AddLibraryCommand("DivX", @"D:\Movies DivX", LibraryKind.Movies, ScoringProfile.StandardDefinition), TestContext.Current.CancellationToken)).IsSuccess.ShouldBeTrue();
        _guard.Roots.ShouldBe([@"D:\Movies DivX\"]);

        var nested = await handler.HandleAsync(new AddLibraryCommand("Nested", @"D:\Movies DivX\Sub", LibraryKind.Movies, ScoringProfile.StandardDefinition), TestContext.Current.CancellationToken);
        nested.Error!.Code.ShouldBe("Library.Overlaps");

        var dataFolder = await handler.HandleAsync(new AddLibraryCommand("Data", @"F:\", LibraryKind.Movies, ScoringProfile.StandardDefinition), TestContext.Current.CancellationToken);
        dataFolder.Error!.Code.ShouldBe("Library.ContainsDataFolder");

        var relative = await handler.HandleAsync(new AddLibraryCommand("Rel", @"Movies", LibraryKind.Movies, ScoringProfile.StandardDefinition), TestContext.Current.CancellationToken);
        relative.Error!.Code.ShouldBe("Library.InvalidPath");
    }

    [Fact]
    public async Task Scan_discovers_probes_and_marks_missing_items()
    {
        var library = Library.Create("DivX", @"D:\Movies DivX", LibraryKind.Movies, ScoringProfile.StandardDefinition, _clock.UtcNow);
        _store.Libraries.Add(library);
        _scanner.Listing = new LibraryListing(
            [
                new ScannedFile(@"Hazelmere Rise (1979)\Hazelmere Rise (1979).avi", 700, Written),
                new ScannedFile(@"Pellwick (2004)\Pellwick (2004) CD1.avi", 700, Written),
                new ScannedFile(@"Pellwick (2004)\Pellwick (2004) CD2.avi", 700, Written),
            ],
            [new SkippedFolder(@"X (2001)\Featurettes", 3)],
            []);
        _probe.Behaviour = path => path.Contains("CD2", StringComparison.Ordinal)
            ? Result.Failure<TechnicalProfile>(new Error("Media.ProbeFailed", "Invalid data"))
            : Result.Success(Profiles.Divx());

        var first = await ScanHandler().HandleAsync(new ScanLibraryCommand(library.Id), null, TestContext.Current.CancellationToken);

        first.Value.ItemsFound.ShouldBe(2);
        first.Value.NewItems.ShouldBe(2);
        first.Value.ProbedFiles.ShouldBe(2);
        first.Value.ProbeFailures.ShouldBe(1);
        first.Value.SkippedExtrasVideos.ShouldBe(3);
        _store.Items.Single(i => i.Title.Title == "Hazelmere Rise").TechnicalScore.ShouldNotBeNull();
        _probe.ProbedPaths.ShouldContain(@"D:\Movies DivX\Hazelmere Rise (1979)\Hazelmere Rise (1979).avi");
        library.LastScannedAtUtc.ShouldNotBeNull();

        // Second scan: one movie gone, nothing re-probed, failed probe only retried on request.
        _scanner.Listing = new LibraryListing([new ScannedFile(@"Hazelmere Rise (1979)\Hazelmere Rise (1979).avi", 700, Written)], [], []);
        _probe.ProbedPaths.Clear();
        var second = await ScanHandler().HandleAsync(new ScanLibraryCommand(library.Id), null, TestContext.Current.CancellationToken);
        second.Value.MissingItems.ShouldBe(1);
        second.Value.NewItems.ShouldBe(0);
        _probe.ProbedPaths.ShouldBeEmpty();
        _store.Items.Single(i => i.Title.Title == "Pellwick").Presence.ShouldBe(ItemPresence.Missing);
    }

    [Fact]
    public async Task A_scan_without_ffprobe_leaves_the_files_unread_and_the_next_scan_reads_them()
    {
        var library = Library.Create("Films", @"D:\Movies", LibraryKind.Movies, ScoringProfile.StandardDefinition, _clock.UtcNow);
        _store.Libraries.Add(library);
        _scanner.Listing = new LibraryListing(
            [
                new ScannedFile(@"Sintel (2010)\Sintel (2010).mkv", 700, Written),
                new ScannedFile(@"Spring (2019)\Spring (2019).mkv", 700, Written),
            ],
            [],
            []);
        _probe.Behaviour = _ => Result.Failure<TechnicalProfile>(new Error(ProbeErrors.ToolMissing, ProbeErrors.ToolMissingMessage));

        var without = await ScanHandler().HandleAsync(new ScanLibraryCommand(library.Id), null, TestContext.Current.CancellationToken);

        without.Value.ProbeFailures.ShouldBe(0);
        without.Value.NotProbed.ShouldBe(2);
        _store.Items.ShouldAllBe(item => !item.HasProbeError && item.Files.All(file => file.NeedsProbe));

        // FFprobe is there now: the next scan reads both files.
        _probe.Behaviour = _ => Result.Success(Profiles.Divx());
        var with = await ScanHandler().HandleAsync(new ScanLibraryCommand(library.Id), null, TestContext.Current.CancellationToken);

        with.Value.ProbedFiles.ShouldBe(2);
        with.Value.NotProbed.ShouldBe(0);
        _store.Items.ShouldAllBe(item => item.TechnicalScore != null);
    }

    [Fact]
    public async Task A_file_stored_as_failed_because_ffprobe_was_missing_is_read_again()
    {
        var library = Library.Create("Films", @"D:\Movies", LibraryKind.Movies, ScoringProfile.StandardDefinition, _clock.UtcNow);
        _store.Libraries.Add(library);
        _scanner.Listing = new LibraryListing(
            [
                new ScannedFile(@"Sintel (2010)\Sintel (2010).mkv", 700, Written),
                new ScannedFile(@"Spring (2019)\Spring (2019).mkv", 700, Written),
            ],
            [],
            []);
        await ScanHandler().HandleAsync(new ScanLibraryCommand(library.Id), null, TestContext.Current.CancellationToken);

        // As earlier versions stored a scan without FFprobe; a real probe failure stays as it is.
        var stuck = _store.Items.Single(i => i.Title.Title == "Sintel");
        var broken = _store.Items.Single(i => i.Title.Title == "Spring");
        stuck.RecordProbeFailure(stuck.MainFile.Id, ProbeErrors.ToolMissingMessage, _clock.UtcNow);
        broken.RecordProbeFailure(broken.MainFile.Id, "Invalid data found when processing input", _clock.UtcNow);
        _probe.ProbedPaths.Clear();

        await ScanHandler().HandleAsync(new ScanLibraryCommand(library.Id), null, TestContext.Current.CancellationToken);

        _probe.ProbedPaths.ShouldBe([@"D:\Movies\Sintel (2010)\Sintel (2010).mkv"]);
        stuck.MainFile.TechnicalProfile.ShouldNotBeNull();
        broken.MainFile.ProbeError.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_replaced_file_supersedes_the_analyses_and_clears_the_users_decision()
    {
        var (library, item) = SeedProbedItem(Profiles.Divx());
        await CaptureHandler().HandleAsync(new CaptureFramesCommand(item.Id, false), TestContext.Current.CancellationToken);
        item.SetUserVerdict(UserVerdictKind.ToReplace, "TS", _clock.UtcNow);
        _scanner.Listing = new LibraryListing([new ScannedFile(@"Movie (2009)\Movie (2009) 1080p.mkv", 4_000, Written.AddYears(5))], [], []);

        var report = (await ScanHandler().HandleAsync(new ScanLibraryCommand(library.Id), null, TestContext.Current.CancellationToken)).Value;

        report.ChangedItemIds.ShouldBe([item.Id]);
        report.ClearedDecisionIds.ShouldBe([item.Id]);

        // The replacement and the library's size are recorded: another name in the film's folder, 700 → 4,000 bytes.
        var replaced = _store.FileChanges.ShouldHaveSingleItem();
        (replaced.Kind, replaced.OldBytes, replaced.NewBytes, replaced.SavedBytes).ShouldBe((FileChangeKind.OtherFiles, 700L, 4_000L, -3_300L));
        replaced.OldPaths.ShouldBe([@"Movie (2009)\Movie (2009).avi"]);
        replaced.NewPaths.ShouldBe([@"Movie (2009)\Movie (2009) 1080p.mkv"]);
        replaced.NewCodec.ShouldBe(Profiles.Divx().Video.Codec, "probed in the same scan");
        (report.Replacements, report.SavedBytes).ShouldBe((1, -3_300L));
        var size = _store.SizeSnapshots.ShouldHaveSingleItem();
        (size.Source, size.PresentItems, size.Files, size.Bytes).ShouldBe((SizeRecordSource.Scan, 1, 1, 4_000L));
        size.Drive.ShouldNotBeNull().Root.ShouldBe(@"F:\");
        item.UserVerdict.ShouldBeNull("the decision was made for the previous file");
        report.NewItemIds.ShouldBeEmpty();
        report.MissingItems.ShouldBe(0);
        item.Quality.ShouldBeNull();
        _store.Analyses.ShouldAllBe(a => a.Status == AnalysisStatus.Superseded);
        _frames.DeletedAnalyses.ShouldBeEmpty("frames are deleted only by the user's purge");
        _probe.ProbedPaths.ShouldContain(@"D:\Movies DivX\Movie (2009)\Movie (2009) 1080p.mkv");

        // A scan that finds nothing new adds no size record.
        report.NoChanges.ShouldBeFalse();
        var again = (await ScanHandler().HandleAsync(new ScanLibraryCommand(library.Id), null, TestContext.Current.CancellationToken)).Value;
        (again.NoChanges, again.SizeRecorded).ShouldBe((true, false));
        _store.SizeSnapshots.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Items_in_folders_that_could_not_be_read_are_not_marked_missing()
    {
        var library = Library.Create("DivX", @"D:\Movies DivX", LibraryKind.Movies, ScoringProfile.StandardDefinition, _clock.UtcNow);
        _store.Libraries.Add(library);
        _scanner.Listing = new LibraryListing(
            [new ScannedFile(@"Hazelmere Rise (1979)\Hazelmere Rise (1979).avi", 700, Written), new ScannedFile(@"Heroverse\Steel Sparrow (2008)\Steel Sparrow (2008).avi", 700, Written)], [], []);
        await ScanHandler().HandleAsync(new ScanLibraryCommand(library.Id), null, TestContext.Current.CancellationToken);

        _scanner.Listing = new LibraryListing([new ScannedFile(@"Hazelmere Rise (1979)\Hazelmere Rise (1979).avi", 700, Written)], [], [@"D:\Movies DivX\Heroverse"]);
        var report = (await ScanHandler().HandleAsync(new ScanLibraryCommand(library.Id), null, TestContext.Current.CancellationToken)).Value;

        report.MissingItems.ShouldBe(0);
        report.UnreadableItems.ShouldBe(1);
        report.PresentBefore.ShouldBe(2);
        _store.Items.ShouldAllBe(i => i.Presence == ItemPresence.Present);
    }

    [Theory]
    [InlineData(10, 40, true)]
    [InlineData(9, 20, false)]
    [InlineData(10, 100, false)]
    [InlineData(400, 4000, false)]
    [InlineData(1500, 4000, true)]
    public void A_large_share_of_missing_items_suggests_a_drive_problem(int missing, int presentBefore, bool suspicious) =>
        SyncPolicy.IsSuspiciousMissingShare(missing, presentBefore).ShouldBe(suspicious);

    [Fact]
    public async Task Capture_places_frames_retries_black_frames_and_scores_provisionally()
    {
        var (library, item) = SeedProbedItem(Profiles.Divx());
        _capture.Metrics.Enqueue(new FrameMetrics(5, 0, 30, 0, 4.5, 1.6)); // first attempt of frame 1 is black → retried

        var result = await CaptureHandler().HandleAsync(new CaptureFramesCommand(item.Id, false), TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue(result.Error?.Message);
        result.Value.FramesCaptured.ShouldBe(5);
        result.Value.FramesRejected.ShouldBe(1);
        _frames.Deleted.Count.ShouldBe(1);
        var analysis = _store.Analyses.ShouldHaveSingleItem();
        analysis.Status.ShouldBe(AnalysisStatus.Completed);
        analysis.IsProvisional.ShouldBeTrue();
        analysis.Frames.ShouldNotContain(f => f.Kind == FrameKind.NativeCrop, "SD items get no native crop");
        item.Quality!.IsProvisional.ShouldBeTrue();
        item.Quality.ThumbnailPath.ShouldNotBeNull();
        _capture.Requests.ShouldAllBe(r => r.SourcePath.StartsWith(library.RootPath, StringComparison.Ordinal));

        // Re-running without re-roll reuses the frames; re-roll creates a new analysis and supersedes the old one.
        (await CaptureHandler().HandleAsync(new CaptureFramesCommand(item.Id, false), TestContext.Current.CancellationToken)).Value.ReusedExisting.ShouldBeTrue();
        await CaptureHandler().HandleAsync(new CaptureFramesCommand(item.Id, true), TestContext.Current.CancellationToken);
        _store.Analyses.Count.ShouldBe(2);
        _store.Analyses[0].Status.ShouldBe(AnalysisStatus.Superseded);
    }

    [Fact]
    public async Task The_users_re_roll_deletes_the_earlier_analyses_with_their_verdicts_and_a_jobs_new_frames_keep_them()
    {
        var (_, item) = SeedProbedItem(Profiles.Divx());
        var report = new AiCallReport(_clock.UtcNow, "m", new TokenUsage(2, 0, 4000, 250, 0), 1_000_000, 0.02, 2700, 2, null);
        _assessor.Outcomes.Enqueue(VisionAssessmentOutcome.Success(
            new VisionVerdict(6.0, SourceType.DvdRip, 0.8, QualityFlags.None, "clean SD", [], "claude-opus-5-5", "v3"), report));
        (await AssessHandler().HandleAsync(new AssessQualityCommand(item.Id), TestContext.Current.CancellationToken)).Value.IsSuccess.ShouldBeTrue();
        await CaptureHandler().HandleAsync(new CaptureFramesCommand(item.Id, ReRoll: true), TestContext.Current.CancellationToken);
        _store.Analyses.Count.ShouldBe(2, "a job's new frames keep the earlier analysis as history");
        var earlier = _store.Analyses.Select(a => a.Id).ToList();

        var reRolled = await CaptureHandler().HandleAsync(new CaptureFramesCommand(item.Id, ReRoll: true, DeleteEarlier: true), TestContext.Current.CancellationToken);

        reRolled.Value.DeletedAnalyses.ShouldBe(2);
        reRolled.Value.DeletedVerdicts.ShouldBe(1);
        var analysis = _store.Analyses.ShouldHaveSingleItem();
        analysis.AiVerdicts.ShouldBeEmpty();
        analysis.FrameRoll.ShouldBe(2, "the next roll after the highest used — new positions, not the first roll's again");
        _frames.DeletedAnalyses.ShouldBe(earlier, ignoreOrder: true);
        item.Quality!.AiScore.ShouldBeNull("the new frames are provisional until assessed");
    }

    [Fact]
    public async Task Capture_adds_three_native_crops_for_uhd_items_where_their_frames_show_the_most_detail()
    {
        var (_, item) = SeedProbedItem(Profiles.UhdHdr10());
        var video = item.MainFile.TechnicalProfile!.Video;
        var (columns, rows) = (video.Width / 32, video.Height / 32);
        _capture.Map = new DetailMap(columns, rows, [.. Enumerable.Range(0, columns * rows).Select(i => i % columns >= columns * 3 / 4 ? (byte)200 : (byte)0)]);

        await CaptureHandler().HandleAsync(new CaptureFramesCommand(item.Id, false), TestContext.Current.CancellationToken);

        var analysis = _store.Analyses.Single();
        analysis.NativeCrops.Select(c => c.Index).ShouldBe([1, 2, 3]);
        analysis.NativeCrops.Select(c => c.Timestamp).Distinct().Count().ShouldBe(3, "each from another frame");
        var crops = _capture.Requests.Where(r => r.Kind == FrameKind.NativeCrop).ToList();
        crops.Count.ShouldBe(3);
        crops.ShouldAllBe(r => r.CropAt != null && r.CropAt.Value.X > (video.Width - 1024) / 2, "to the right, where the detail is");
        _capture.MeasuredImages.Count.ShouldBe(3);
    }

    [Fact]
    public async Task An_analysis_with_fewer_crops_gets_the_missing_ones_before_it_is_assessed_and_keeps_its_frames()
    {
        var (_, item) = SeedProbedItem(Profiles.UhdHdr10());
        _settings.Current.Capture.NativeCropCount = 1;
        await CaptureHandler().HandleAsync(new CaptureFramesCommand(item.Id, false), TestContext.Current.CancellationToken);
        var analysis = _store.Analyses.Single();
        var sampled = analysis.SampledFrames.Select(f => f.Timestamp).ToList();
        analysis.NativeCrops.ShouldHaveSingleItem();

        _settings.Current.Capture.NativeCropCount = 3;
        var report = new AiCallReport(_clock.UtcNow, "m", new TokenUsage(2, 0, 4000, 250, 0), 1_000_000, 0.02, 2700, 2, null);
        _assessor.Outcomes.Enqueue(VisionAssessmentOutcome.Success(
            new VisionVerdict(9.4, SourceType.BluRay, 0.7, QualityFlags.None, "clean", [], "claude-opus-5-5", "v3"), report));
        (await AssessHandler().HandleAsync(new AssessQualityCommand(item.Id), TestContext.Current.CancellationToken)).Value.IsSuccess.ShouldBeTrue();

        _store.Analyses.ShouldHaveSingleItem("no new analysis");
        analysis.SampledFrames.Select(f => f.Timestamp).ShouldBe(sampled);
        analysis.NativeCrops.Select(c => c.Index).ShouldBe([1, 2, 3]);
        _assessor.Requests.ShouldHaveSingleItem().Images.Count(i => i.Kind == FrameKind.NativeCrop).ShouldBe(3);
    }

    [Fact]
    public async Task Assessment_records_the_verdict_usage_and_quota()
    {
        var (_, item) = SeedProbedItem(Profiles.Divx());
        await CaptureHandler().HandleAsync(new CaptureFramesCommand(item.Id, false), TestContext.Current.CancellationToken);
        var quota = QuotaSnapshot.Capture(_clock.UtcNow, new QuotaWindow(0.02, _clock.UtcNow.AddHours(3)), new QuotaWindow(0.35, _clock.UtcNow.AddDays(2)),
            "allowed", "five_hour", QuotaSnapshotSource.RateLimitEvent, false);
        _assessor.Outcomes.Enqueue(VisionAssessmentOutcome.Success(
            new VisionVerdict(1.5, SourceType.Cam, 0.9, QualityFlags.AudienceSilhouettes, "heads visible", [], "claude-sonnet-5-5", "v1"),
            new AiCallReport(_clock.UtcNow, "claude-sonnet-5-5", new TokenUsage(2, 0, 2418, 210, 119), 200_000, 0.0128, 2245, 2, quota)));

        var result = await AssessHandler().HandleAsync(new AssessQualityCommand(item.Id), TestContext.Current.CancellationToken);

        result.Value.IsSuccess.ShouldBeTrue();
        result.Value.Score!.IsCamSuspect.ShouldBeTrue();
        result.Value.Score.FinalScore.ShouldBe(QualityScore.FromTenths(25));
        item.Quality!.SourceType.ShouldBe(SourceType.Cam);
        item.Quality.IsProvisional.ShouldBeFalse();
        _store.UsageRecords.ShouldHaveSingleItem().FiveHourAtStart!.Utilization.ShouldBe(0.02);
        _store.Snapshots.ShouldHaveSingleItem();
        _tracker.Latest.ShouldBe(quota);
        var request = _assessor.Requests.ShouldHaveSingleItem();
        request.ModelAlias.ShouldBe("sonnet");
        request.Images.Count.ShouldBe(5);
        request.Metadata.Title.ShouldBe("Movie");
        request.Metadata.Year.ShouldBe(2009);
    }

    [Fact]
    public async Task A_library_set_to_default_follows_the_default_model_of_the_settings_and_its_own_choice_wins()
    {
        var (library, item) = SeedProbedItem(Profiles.Divx());
        _settings.Current.Claude.DefaultModel = "opus";
        var report = new AiCallReport(_clock.UtcNow, "m", new TokenUsage(2, 0, 4000, 250, 0), 1_000_000, 0.02, 2700, 2, null);
        _assessor.Outcomes.Enqueue(VisionAssessmentOutcome.Success(
            new VisionVerdict(6.0, SourceType.DvdRip, 0.8, QualityFlags.None, "clean SD", [], "claude-opus-5-5", "v2"), report));
        _assessor.Outcomes.Enqueue(VisionAssessmentOutcome.Success(
            new VisionVerdict(6.0, SourceType.DvdRip, 0.8, QualityFlags.None, "clean SD", [], "claude-haiku-5-5", "v2"), report));

        library.AnalysisPolicy.ModelAlias.ShouldBeNull("a new library follows the default");
        (await AssessHandler().HandleAsync(new AssessQualityCommand(item.Id), TestContext.Current.CancellationToken)).Value.IsSuccess.ShouldBeTrue();
        library.ChangeAnalysisPolicy(AnalysisPolicy.Create(AiMode.AllItems, 5, "haiku", LibraryPriority.High, SeriesSamplingMode.OnePerEncodeGroup));
        (await AssessHandler().HandleAsync(new AssessQualityCommand(item.Id), TestContext.Current.CancellationToken)).Value.IsSuccess.ShouldBeTrue();

        _assessor.Requests.Select(r => r.ModelAlias).ShouldBe(["opus", "haiku"]);
    }

    [Fact]
    public async Task Assessment_is_postponed_by_the_quota_guard()
    {
        var (_, item) = SeedProbedItem(Profiles.Divx());
        _tracker.Record(QuotaSnapshot.Capture(_clock.UtcNow, new QuotaWindow(0.75, _clock.UtcNow.AddHours(1)), new QuotaWindow(0.4, _clock.UtcNow.AddDays(2)),
            "allowed", "five_hour", QuotaSnapshotSource.RateLimitEvent, false));

        var result = await AssessHandler().HandleAsync(new AssessQualityCommand(item.Id), TestContext.Current.CancellationToken);

        result.Value.Failure.ShouldBe(AiFailureKind.QuotaLimitReached);
        result.Value.RetryAfterUtc.ShouldBe(_clock.UtcNow.AddHours(1).AddMinutes(2));
        _assessor.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task With_the_ai_services_turned_off_nothing_is_asked_and_the_item_keeps_its_technical_score()
    {
        var (_, item) = SeedProbedItem(Profiles.Divx());
        _settings.Current.Services.Off.AddRange(["claude-code", "anthropic-api"]);

        var result = await AssessHandler().HandleAsync(new AssessQualityCommand(item.Id), TestContext.Current.CancellationToken);

        result.Value.Failure.ShouldBe(AiFailureKind.ProviderUnavailable, "a job skips the AI as without Claude");
        result.Value.Verdict.ShouldBeNull();
        _assessor.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_api_answers_first_and_claude_code_when_the_api_would_go_over_its_limit()
    {
        var (_, item) = SeedProbedItem(Profiles.Divx());
        await CaptureHandler().HandleAsync(new CaptureFramesCommand(item.Id, false), TestContext.Current.CancellationToken);
        var api = new FakeAssessor { Service = ServiceId.AnthropicApi };
        api.Outcomes.Enqueue(Success("claude-sonnet-5-5", ServiceId.AnthropicApi));
        _assessor.Outcomes.Enqueue(Success("claude-sonnet-5-5", null));
        _settings.Current.AnthropicApi.DailyLimitUsd = 0.01; // less than the most one call could cost

        var first = await AssessHandler(api, _assessor).HandleAsync(new AssessQualityCommand(item.Id), TestContext.Current.CancellationToken);

        first.Value.IsSuccess.ShouldBeTrue();
        api.Requests.ShouldBeEmpty("the API is never asked past its limit");
        _assessor.Requests.ShouldHaveSingleItem();

        _settings.Current.AnthropicApi.DailyLimitUsd = 5;
        var second = await AssessHandler(api, _assessor).HandleAsync(new AssessQualityCommand(item.Id), TestContext.Current.CancellationToken);

        second.Value.IsSuccess.ShouldBeTrue();
        api.Requests.ShouldHaveSingleItem("the API is first by default");
        _store.UsageRecords.Last().Provider.ShouldBe(ServiceId.AnthropicApi);
    }

    [Fact]
    public async Task A_provider_without_a_key_or_one_that_is_not_available_hands_over_to_the_next()
    {
        var (_, item) = SeedProbedItem(Profiles.Divx());
        await CaptureHandler().HandleAsync(new CaptureFramesCommand(item.Id, false), TestContext.Current.CancellationToken);
        var api = new FakeAssessor { Service = ServiceId.AnthropicApi, IsConfigured = false };
        _assessor.Outcomes.Enqueue(Success("claude-sonnet-5-5", null));

        (await AssessHandler(api, _assessor).HandleAsync(new AssessQualityCommand(item.Id), TestContext.Current.CancellationToken)).Value.IsSuccess.ShouldBeTrue();
        api.Requests.ShouldBeEmpty("without a key the API is not asked");

        api.IsConfigured = true;
        api.Outcomes.Enqueue(VisionAssessmentOutcome.Fail(AiFailureKind.ProviderUnavailable, "The Anthropic API refused the key (401)."));
        _assessor.Outcomes.Enqueue(Success("claude-sonnet-5-5", null));

        var result = await AssessHandler(api, _assessor).HandleAsync(new AssessQualityCommand(item.Id), TestContext.Current.CancellationToken);

        result.Value.IsSuccess.ShouldBeTrue();
        api.Requests.ShouldHaveSingleItem();
        _assessor.Requests.Count.ShouldBe(2);
    }

    [Fact]
    public async Task When_every_provider_is_limited_the_item_waits_for_the_one_that_frees_up_first()
    {
        var (_, item) = SeedProbedItem(Profiles.Divx());
        await CaptureHandler().HandleAsync(new CaptureFramesCommand(item.Id, false), TestContext.Current.CancellationToken);
        var api = new FakeAssessor { Service = ServiceId.AnthropicApi };
        _settings.Current.AnthropicApi.DailyLimitUsd = 0; // waits for the next local midnight
        _tracker.Record(QuotaSnapshot.Capture(_clock.UtcNow, new QuotaWindow(0.75, _clock.UtcNow.AddHours(1)), new QuotaWindow(0.4, _clock.UtcNow.AddDays(2)),
            "allowed", "five_hour", QuotaSnapshotSource.RateLimitEvent, false));

        var result = await AssessHandler(api, _assessor).HandleAsync(new AssessQualityCommand(item.Id), TestContext.Current.CancellationToken);

        result.Value.Failure.ShouldBe(AiFailureKind.QuotaLimitReached);
        result.Value.RetryAfterUtc.ShouldBe(_clock.UtcNow.AddHours(1).AddMinutes(2), "Claude Code's window resets before the API's day ends");
        api.Requests.ShouldBeEmpty();
        _assessor.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task With_claude_code_turned_off_the_quota_is_not_pinged()
    {
        var probe = Substitute.For<IAiQuotaProbe>();
        _settings.Current.Services.Off.Add("claude-code");
        var handler = new RefreshQuotaHandler(probe, new UsageRecorder(_store, _tracker, NullLogger<UsageRecorder>.Instance), _store,
            NullLogger<RefreshQuotaHandler>.Instance, TestServices.Registry(_settings));

        var result = await handler.HandleAsync(TestContext.Current.CancellationToken);

        result.Error!.Code.ShouldBe(RefreshQuotaHandler.TurnedOffCode);
        await probe.DidNotReceive().PingAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Transient_ai_failures_are_retried_and_recorded()
    {
        _settings.Current.Claude.RetryBackoffSeconds = 0;
        var (_, item) = SeedProbedItem(Profiles.Divx());
        var report = new AiCallReport(_clock.UtcNow, "sonnet", TokenUsage.None, null, null, 180_000, 0, null);
        _assessor.Outcomes.Enqueue(VisionAssessmentOutcome.Fail(AiFailureKind.Timeout, "timed out", report));
        _assessor.Outcomes.Enqueue(VisionAssessmentOutcome.Fail(AiFailureKind.InvalidOutput, "bad json", report));
        _assessor.Outcomes.Enqueue(VisionAssessmentOutcome.Fail(AiFailureKind.Timeout, "timed out", report));

        var result = await AssessHandler().HandleAsync(new AssessQualityCommand(item.Id), TestContext.Current.CancellationToken);

        result.Value.IsSuccess.ShouldBeFalse();
        _assessor.Requests.Count.ShouldBe(3, "1 attempt + 2 retries");
        _store.UsageRecords.Count.ShouldBe(3);
        _store.UsageRecords.ShouldAllBe(r => !r.Succeeded);
    }

    [Fact]
    public async Task Precise_mode_escalates_cam_verdicts_to_the_precise_model_and_the_stronger_verdict_wins()
    {
        var (_, item) = SeedProbedItem(Profiles.Divx());
        var report = new AiCallReport(_clock.UtcNow, "m", new TokenUsage(2, 0, 4000, 250, 0), 1_000_000, 0.02, 2700, 2, null);
        _assessor.Outcomes.Enqueue(VisionAssessmentOutcome.Success(
            new VisionVerdict(1.5, SourceType.Cam, 0.9, QualityFlags.AudienceSilhouettes, "heads visible", [], "claude-sonnet-5-5", "v1"), report));
        _assessor.Outcomes.Enqueue(VisionAssessmentOutcome.Success(
            new VisionVerdict(5.5, SourceType.DvdRip, 0.8, QualityFlags.None, "clean SD", [], "claude-opus-5-5", "v1"), report));

        var batch = await AnalyzeHandler().HandleAsync(
            new AnalyzeItemsCommand([item.Id], Capture: true, Assess: true, PreciseMode: true), null, TestContext.Current.CancellationToken);

        batch.Assessed.ShouldBe(1);
        batch.Escalated.ShouldBe(1);
        _assessor.Requests.Select(r => r.ModelAlias).ShouldBe(["sonnet", "opus"]);
        _assessor.Requests[1].Purpose.ShouldBe(AiCallPurpose.SecondOpinion);
        var analysis = _store.Analyses.Single();
        analysis.AiVerdicts.Count.ShouldBe(2);
        analysis.EffectiveVerdict!.ModelId.ShouldBe("claude-opus-5-5");
        item.Quality!.SourceType.ShouldBe(SourceType.DvdRip);
        item.Quality.IsCamSuspect.ShouldBeFalse();
    }

    [Fact]
    public async Task Without_precise_mode_a_confident_verdict_is_final()
    {
        var (_, item) = SeedProbedItem(Profiles.Divx());
        _assessor.Outcomes.Enqueue(VisionAssessmentOutcome.Success(
            new VisionVerdict(1.5, SourceType.Cam, 0.9, QualityFlags.None, "cam", [], "claude-sonnet-5-5", "v1"),
            new AiCallReport(_clock.UtcNow, "m", TokenUsage.None, null, null, 1, 2, null)));

        var batch = await AnalyzeHandler().HandleAsync(
            new AnalyzeItemsCommand([item.Id], Capture: true, Assess: true), null, TestContext.Current.CancellationToken);

        batch.Escalated.ShouldBe(0);
        _assessor.Requests.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_dark_scene_with_highlights_is_kept_and_only_a_frame_without_them_is_black()
    {
        // A night scene — mean luma 15 but highlights up to 255 — is a picture, not a black frame.
        var (_, item) = SeedProbedItem(Profiles.Divx());
        _capture.Metrics.Enqueue(new FrameMetrics(15, 0, 255, 6, 4.5, 1.6));
        _capture.Metrics.Enqueue(new FrameMetrics(12, 0, 60, 2, 4.5, 1.6)); // dark without highlights → black, retried

        var report = await CaptureHandler().HandleAsync(new CaptureFramesCommand(item.Id, false), TestContext.Current.CancellationToken);

        report.Value.FramesCaptured.ShouldBe(5);
        report.Value.FramesRejected.ShouldBe(1);
        _store.Analyses.Single().SampledFrames.ShouldContain(f => f.Metrics.LumaAverage == 15);
        _store.Analyses.Single().CaptureRejections.ShouldHaveSingleItem().Reason.ShouldBe(FrameRejectionReason.Black);
    }

    [Fact]
    public async Task Decode_artefacts_are_rejected_and_hybrid_frames_are_recorded()
    {
        var (_, item) = SeedProbedItem(Profiles.Divx());
        _capture.Metrics.Enqueue(new FrameMetrics(128.0, 98, 181, 0.2, 2.1, 13.9)); // grey residual → retried
        _capture.SeekModes.Enqueue(FrameSeekMode.Fast);
        _capture.SeekModes.Enqueue(FrameSeekMode.Hybrid);                          // retry captured after a "no keyframe" warning

        var report = await CaptureHandler().HandleAsync(new CaptureFramesCommand(item.Id, false), TestContext.Current.CancellationToken);

        report.Value.FramesRejected.ShouldBe(1);
        var frames = _store.Analyses.Single().SampledFrames.ToList();
        frames.Count.ShouldBe(5);
        frames[0].SeekMode.ShouldBe(FrameSeekMode.Hybrid);
        frames.Skip(1).ShouldAllBe(f => f.SeekMode == FrameSeekMode.Fast);
        frames.ShouldAllBe(f => !f.Metrics.LooksLikeDecodeArtefact());
    }

    [Fact]
    public async Task Rescore_applies_new_weights_and_records_the_breakdown()
    {
        var (library, item) = SeedProbedItem(Profiles.Divx());
        await CaptureHandler().HandleAsync(new CaptureFramesCommand(item.Id, false), TestContext.Current.CancellationToken);
        var before = item.Quality!.FinalScore;
        var analysis = _store.Analyses.Single();
        analysis.MetricsEvaluation.ShouldNotBeNull().PolicyVersion.ShouldBe(MetricsScoringPolicy.Version);
        analysis.ScoreBreakdown!.TechnicalWeight.ShouldBe(0.85);
        item.Quality.LumaMinimumLowest.ShouldBe(8);

        library.ChangeScoringWeights(ScoringWeights.Create(0.70, 0.20, 0.10, 0.50, 0.50));
        var report = await RescoreHandler().HandleAsync(new RescoreCommand(library.Id), null, TestContext.Current.CancellationToken);

        report.Items.ShouldBe(1);
        report.Rescored.ShouldBe(1);
        analysis.ScoreBreakdown!.TechnicalWeight.ShouldBe(0.50);
        analysis.ScoreBreakdown.MetricsWeight.ShouldBe(0.50);
        item.Quality!.ScoredAtUtc.ShouldBe(_clock.UtcNow);
        (report.Changed == 1).ShouldBe(item.Quality.FinalScore != before);
    }

    [Fact]
    public async Task Rescore_scores_a_verified_re_encode_by_its_measurement_not_its_bits_per_pixel()
    {
        // An efficient 720p x265 encode, moved over its original: 522 kbit/s would count as starved.
        var lean = new TechnicalProfile("matroska,webm", TimeSpan.FromHours(2), 900_000,
            new VideoStreamInfo("hevc", "Main 10", 1280, 536, 23.976, 10, "yuv420p10le", null, null, HdrFormat.Sdr, null, null, "160:67", "progressive", 522_000),
            [new AudioStreamInfo("ac3", 6, "eng")], 0);
        var (library, item) = SeedProbedItem(lean);
        await CaptureHandler().HandleAsync(new CaptureFramesCommand(item.Id, false), TestContext.Current.CancellationToken);
        item.TechnicalScore.ShouldBe(QualityScore.From(6.3));

        _encodes.Entries.Add(FinishedEncode(item, item.MainFile.SizeBytes, 95.6));
        await RescoreHandler().HandleAsync(new RescoreCommand(library.Id), null, TestContext.Current.CancellationToken);

        item.TechnicalScore.ShouldBe(QualityScore.From(7.3));
        _store.Analyses.Single().TechnicalScore.ShouldBe(QualityScore.From(7.3));
    }

    [Fact]
    public void Only_finished_encodes_with_every_picture_in_place_and_a_vmaf_count_as_verified()
    {
        var item = SeedProbedItem(Profiles.Divx()).Item;
        var clean = FinishedEncode(item, 1_000, 95.6);
        var withWarning = FinishedEncode(item, 2_000, 94.0, warnings: ["the subtitles end earlier"]);
        var notVerified = FinishedEncode(item, 3_000, 96.0, notVerified: ["part 4 holds later pictures"]);
        var noVmaf = FinishedEncode(item, 4_000, null);

        var verified = VerifiedEncodesReader.From([clean, withWarning, notVerified, noVmaf]);

        verified.Count.ShouldBe(2);
        verified.VmafOf(1_000).ShouldBe(95.6);
        verified.VmafOf(2_000).ShouldBe(94.0);
        verified.VmafOf(3_000).ShouldBeNull();
        verified.VmafOf(4_000).ShouldBeNull();
    }

    [Fact]
    public async Task Assessment_stores_the_call_trace_and_sends_the_analysis_id()
    {
        var (_, item) = SeedProbedItem(Profiles.Divx());
        await CaptureHandler().HandleAsync(new CaptureFramesCommand(item.Id, false), TestContext.Current.CancellationToken);
        var trace = AiCallTrace.Create("sonnet", "low", "Base64StreamJson", true, _store.Analyses.Single().Id.Value, "Movie: Movie (2009)",
            [new AiImageTrace(FrameKind.Sampled, 1, 600, 720, 288, 27_000)], "{\"score\":4.8}");
        _assessor.Outcomes.Enqueue(VisionAssessmentOutcome.Success(
            new VisionVerdict(4.8, SourceType.DvdRip, 0.55, QualityFlags.None, "soft SD", [], "claude-sonnet-5-5", "v1"),
            new AiCallReport(_clock.UtcNow, "claude-sonnet-5-5", new TokenUsage(2, 0, 4000, 250, 0), 1_000_000, 0.0136, 2700, 2, null, trace)));

        await AssessHandler().HandleAsync(new AssessQualityCommand(item.Id), TestContext.Current.CancellationToken);

        _assessor.Requests.ShouldHaveSingleItem().AnalysisId.ShouldBe(_store.Analyses.Single().Id);
        _store.UsageRecords.ShouldHaveSingleItem().Trace.ShouldBe(trace);
    }

    private TranscodeEntry FinishedEncode(MediaItem item, long outputBytes, double? vmaf, string[]? warnings = null, string[]? notVerified = null)
    {
        var entry = TranscodeEntry.Queue(item.Id, item.Title.DisplayTitle, @"D:\Movies DivX\Movie (2009)\Movie (2009).avi", 4_690_000_000, Written,
            "720p H.264", TranscodeSettings.Default, @"G:\Encodes\Movie (2009)\Movie (2009) [x265].mkv", [], 1, _clock.UtcNow).Value;
        entry.Start(@"I:\log.txt", _clock.UtcNow);
        entry.Complete(new TranscodeResult(outputBytes, TimeSpan.FromHours(1), 60, vmaf, vmaf - 1.5, HdrMode.Sdr, X265Preset.Slow, "ffmpeg", [],
            [.. warnings ?? [], .. notVerified ?? []]) { NotVerified = notVerified ?? [] }, _clock.UtcNow);
        return entry;
    }

    private (Library Library, MediaItem Item) SeedProbedItem(TechnicalProfile profile)
    {
        var library = Library.Create("DivX", @"D:\Movies DivX", LibraryKind.Movies, ScoringProfile.StandardDefinition, _clock.UtcNow);
        var candidate = LibraryLayoutInterpreter.Interpret(
            new LibraryListing([new ScannedFile(@"Movie (2009)\Movie (2009).avi", 700, Written)], [], []), LibraryKind.Movies, ScanOptions.Default).Single();
        var item = MediaItem.Discover(library.Id, candidate, _clock.UtcNow);
        item.RecordProbe(item.MainFile.Id, profile, _clock.UtcNow);
        item.RefreshTechnicalFacts(TechnicalScoringPolicy.Default, _clock.UtcNow);
        _store.Libraries.Add(library);
        _store.Items.Add(item);
        return (library, item);
    }

    private AddLibraryHandler AddLibraryHandler() => new(
        _store, _scanner, new FakeDataFolder(), _store, new LibraryRootsSynchronizer(_store, _guard), _clock, NullLogger<AddLibraryHandler>.Instance);

    private ScanLibraryHandler ScanHandler() => new(
        _store, _store, _store, _scanner, _probe, new NoLimit(), _store, new FakeDrives(), new VerifiedEncodesReader(_encodes), _store, _clock,
        NullLogger<ScanLibraryHandler>.Instance);

    private CaptureFramesHandler CaptureHandler() => new(
        _store, _store, _store, _probe, _capture, _frames, new NoLimit(), _settings, new VerifiedEncodesReader(_encodes), _store, _clock,
        NullLogger<CaptureFramesHandler>.Instance);

    private AssessQualityHandler AssessHandler() => AssessHandler(_assessor);

    private AssessQualityHandler AssessHandler(params IVisionQualityAssessor[] assessors) => new(
        _store, _store, _store, CaptureHandler(),
        new AiProviders(
            assessors,
            [new ClaudeCodeQuotaGuard(new QuotaGuardService(_tracker, _store, _settings, _clock)), new ApiSpendingGuard(_store, _settings, _clock) { Zone = TimeZoneInfo.Utc }],
            TestServices.Registry(_settings)),
        _frames,
        new UsageRecorder(_store, _tracker, NullLogger<UsageRecorder>.Instance), _settings, _store, _clock, NullLogger<AssessQualityHandler>.Instance,
        TestServices.Registry(_settings));

    private VisionAssessmentOutcome Success(string model, ServiceId? provider) => VisionAssessmentOutcome.Success(
        new VisionVerdict(6.0, SourceType.DvdRip, 0.8, QualityFlags.None, "clean DVD rip", [], model, "v1"),
        new AiCallReport(_clock.UtcNow, model, new TokenUsage(1500, 700, 0, 250, 0), 1_000_000, 0.006, 900, 1, null, null, provider));

    private AnalyzeItemsHandler AnalyzeHandler() => new(_store, CaptureHandler(), AssessHandler(), _store, _settings, NullLogger<AnalyzeItemsHandler>.Instance);

    private RescoreHandler RescoreHandler() => new(
        _store, _store, _store, _settings, _store, _clock, new FakePipelineGate(), new VerifiedEncodesReader(_encodes), NullLogger<RescoreHandler>.Instance);
}
