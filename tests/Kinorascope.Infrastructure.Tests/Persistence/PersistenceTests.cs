using Microsoft.EntityFrameworkCore;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Jobs;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Catalog.Scanning;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Jobs;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Domain.Usage;
using Kinorascope.Infrastructure.Persistence;
using Kinorascope.Infrastructure.Persistence.ReadModels;
using Kinorascope.Infrastructure.Persistence.Repositories;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.Persistence;

/// <summary>Round-trips the aggregates through a temporary SQLite database created by the real migrations.</summary>
public sealed class PersistenceTests : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 10, 4, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"mm-test-{Guid.NewGuid():N}.db3");

    public async ValueTask InitializeAsync()
    {
        await using var db = CreateContext();
        await new DatabaseInitializer(db).InitializeAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _databasePath, _databasePath + "-wal", _databasePath + "-shm" })
        {
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }

        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Library_and_media_item_round_trip_with_owned_values_and_json_profile()
    {
        var ct = TestContext.Current.CancellationToken;
        var library = Library.Create("Movies DivX", @"D:\Movies DivX", LibraryKind.Movies, ScoringProfile.StandardDefinition, Now);
        var item = MediaItem.Discover(library.Id, Candidate(), Now);
        item.RecordProbe(item.MainFile.Id, Profile(), Now);
        item.RefreshTechnicalFacts(TechnicalScoringPolicy.Default, Now);
        item.SetUserVerdict(UserVerdictKind.ToReplace, "find a Blu-ray", Now);

        await using (var db = CreateContext())
        {
            db.Libraries.Add(library);
            db.MediaItems.Add(item);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var loadedLibrary = await new LibraryRepository(db).GetAsync(library.Id, ct);
            loadedLibrary!.RootPath.ShouldBe(@"D:\Movies DivX\");
            loadedLibrary.ScanOptions.ExcludedFolderNames.ShouldContain("Featurettes");
            loadedLibrary.AnalysisPolicy.ModelAlias.ShouldBeNull("a new library follows the default model of the settings");
            loadedLibrary.ScoringWeights.Ai.ShouldBe(0.70);
            loadedLibrary.CreatedAtUtc.Kind.ShouldBe(DateTimeKind.Utc);

            var loaded = await new MediaItemRepository(db).GetAsync(item.Id, ct);
            loaded.ShouldNotBeNull();
            loaded.Title.Title.ShouldBe("Across the Tidewater");
            loaded.Files.Count.ShouldBe(2);
            loaded.Files[0].TechnicalProfile!.Video.Codec.ShouldBe("mpeg4");
            loaded.Files[0].TechnicalProfile!.AudioStreams.ShouldHaveSingleItem().Codec.ShouldBe("mp3");
            loaded.Subtitles.ShouldHaveSingleItem().LanguageCode.ShouldBe("mk");
            loaded.UserVerdict!.Kind.ShouldBe(UserVerdictKind.ToReplace);
            loaded.TechnicalScore.ShouldBe(item.TechnicalScore);
            loaded.FormatLabel.ShouldBe("288p");
        }
    }

    [Fact]
    public async Task Quality_analysis_round_trip_and_catalog_read_model()
    {
        var ct = TestContext.Current.CancellationToken;
        var library = Library.Create("Movies DivX", @"D:\Movies DivX", LibraryKind.Movies, ScoringProfile.StandardDefinition, Now);
        var item = MediaItem.Discover(library.Id, Candidate(), Now);
        item.RecordProbe(item.MainFile.Id, Profile(), Now);
        item.RefreshTechnicalFacts(TechnicalScoringPolicy.Default, Now);

        var analysis = QualityAnalysis.Start(item.Id, 0, item.TechnicalScore, Now);
        analysis.AddFrame(FrameSample.Create(FrameKind.Sampled, 1, item.MainFile.Id, 1, TimeSpan.FromSeconds(1800.5),
            @"lib\item\an\f1.jpg", null, @"lib\item\an\thumbs\f1.jpg", 720, 288, new FrameMetrics(97.9, 8, 242, 8.0, 5.21, 1.62), TonemapMethod.None, Now));
        analysis.MarkFramesCaptured(MetricsScoringPolicy.Default.Evaluate(analysis.SampledFrames.Select(f => f.Metrics).ToList(), ResolutionClass.Sd), Now);
        analysis.RecordAiVerdict(AiVerdict.Create(QualityScore.From(1.5), SourceType.Cam, 0.92, QualityFlags.AudienceSilhouettes | QualityFlags.TheaterScreenEdges,
            "Audience heads visible.", [new FrameNote(1, 1.0, "heads in foreground")], "claude-sonnet-5-5", "v1", false, null, Now), Now);
        analysis.Score(ScoringPolicy.Default, library.ScoringWeights, Now);
        item.ApplyQualitySummary(QualitySummary.From(analysis), Now);

        await using (var db = CreateContext())
        {
            db.Libraries.Add(library);
            db.MediaItems.Add(item);
            db.QualityAnalyses.Add(analysis);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var current = await new QualityAnalysisRepository(db).GetCurrentAsync(item.Id, ct);
            current.ShouldNotBeNull();
            current.Frames.ShouldHaveSingleItem().Timestamp.ShouldBe(TimeSpan.FromSeconds(1800.5));
            current.Frames[0].Metrics.Blockiness.ShouldBe(1.62);
            var verdict = current.AiVerdicts.ShouldHaveSingleItem();
            verdict.Flags.ShouldBe(QualityFlags.AudienceSilhouettes | QualityFlags.TheaterScreenEdges);
            verdict.FrameNotes.ShouldHaveSingleItem().Note.ShouldBe("heads in foreground");
            current.FinalScore.ShouldBe(QualityScore.FromTenths(25));
            current.IsCamSuspect.ShouldBeTrue();
            current.MetricsEvaluation.ShouldNotBeNull().PolicyVersion.ShouldBe(MetricsScoringPolicy.Version);
            current.MetricsEvaluation.LumaMinimumLowest.ShouldBe(8);
            var breakdown = current.ScoreBreakdown.ShouldNotBeNull();
            breakdown.CapApplied.ShouldBe(2.5);
            breakdown.AiSourceType.ShouldBe(SourceType.Cam);
            breakdown.AiModel.ShouldBe("claude-sonnet-5-5");

            var frameStore = Substitute.For<IFrameStore>();
            frameStore.ToAbsolutePath(Arg.Any<string>()).Returns(call => @"F:\KinorascopeData\frames\" + call.Arg<string>());
            var readModel = new CatalogReadModel(db, frameStore);

            var suspects = await readModel.QueryAsync(new CatalogQuery { CamSuspectsOnly = true }, ct);
            var row = suspects.ShouldHaveSingleItem();
            row.DisplayTitle.ShouldBe("Across the Tidewater (2004)");
            row.SourceType.ShouldBe(SourceType.Cam);
            row.AnalysisState.ShouldBe(AnalysisState.Assessed);
            row.PartCount.ShouldBe(2);
            row.ThumbnailPath.ShouldBe(@"F:\KinorascopeData\frames\lib\item\an\thumbs\f1.jpg");
            row.AbsoluteFolder.ShouldBe(@"D:\Movies DivX\Across the Tidewater (2004)");

            (await readModel.QueryAsync(new CatalogQuery { Text = "tidewater" }, ct)).Count.ShouldBe(1);
            (await readModel.QueryAsync(new CatalogQuery { Tier = QualityTier.Excellent }, ct)).ShouldBeEmpty();
            (await readModel.QueryAsync(new CatalogQuery { AnalysisState = AnalysisState.FewFrames }, ct)).ShouldHaveSingleItem("1 of 5 frames (re-capture)");

            var summary = (await readModel.GetLibrarySummariesAsync(ct)).ShouldHaveSingleItem();
            summary.ItemCount.ShouldBe(1);
            summary.AssessedCount.ShouldBe(1);
            summary.CamSuspectCount.ShouldBe(1);
            summary.AverageFinalScore.ShouldBe(2.5);
            summary.Weights.ShouldBe(library.ScoringWeights);
            summary.Priority.ShouldBe(library.AnalysisPolicy.Priority);

            var reports = new ReportReadModel(db);
            var fact = (await reports.GetQualityFactsAsync(ct)).ShouldHaveSingleItem();
            (fact.FinalScore, fact.SourceType, fact.IsAssessed).ShouldBe((QualityScore.FromTenths(25), SourceType.Cam, true));
            (await reports.GetSupersededAnalysesAsync(ct)).ShouldBeEmpty();
            (await reports.GetEpisodeScoresAsync(null, ct)).ShouldBeEmpty();
            (await readModel.QueryAsync(new CatalogQuery { WithoutUserVerdict = true }, ct)).Count.ShouldBe(1);
        }

        // The user's verdict overrides the displayed suspect status; a superseded analysis can have its frames purged.
        await using (var db = CreateContext())
        {
            var stored = await db.MediaItems.SingleAsync(ct);
            stored.SetUserVerdict(UserVerdictKind.ConfirmedOk, "clean DVD rip", Now);
            (await new QualityAnalysisRepository(db).GetCurrentAsync(item.Id, ct))!.Supersede(Now);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var readModel = new CatalogReadModel(db, Substitute.For<IFrameStore>());
            (await readModel.QueryAsync(new CatalogQuery { CamSuspectsOnly = true }, ct)).ShouldBeEmpty();
            (await readModel.QueryAsync(new CatalogQuery { WithoutUserVerdict = true }, ct)).ShouldBeEmpty();
            var row = (await readModel.QueryAsync(new CatalogQuery(), ct)).ShouldHaveSingleItem();
            row.IsCamSuspect.ShouldBeTrue("the stored AI flag never changes");
            row.IsShownAsSuspect.ShouldBeFalse();
            (await readModel.GetLibrarySummariesAsync(ct)).Single().CamSuspectCount.ShouldBe(0);
            (await new ReportReadModel(db).GetSupersededAnalysesAsync(ct)).ShouldHaveSingleItem().AnalysisId.ShouldBe(analysis.Id);
        }
    }

    [Fact]
    public async Task Missing_items_list_shows_library_folder_decision_and_where_the_title_is_now()
    {
        var ct = TestContext.Current.CancellationToken;
        var divx = Library.Create("Movies DivX", @"D:\Movies DivX", LibraryKind.Movies, ScoringProfile.StandardDefinition, Now);
        var hd = Library.Create("Movies HD", @"D:\Movies HD", LibraryKind.Movies, ScoringProfile.HighDefinition, Now);
        var moved = MediaItem.Discover(divx.Id, Candidate(), Now);
        moved.SetUserVerdict(UserVerdictKind.ToReplace, null, Now);
        moved.MarkMissing(Now.AddDays(1));
        var newVersion = MediaItem.Discover(hd.Id, Candidate(), Now.AddDays(1));
        var gone = MediaItem.Discover(divx.Id, LibraryLayoutInterpreter.Interpret(
            new LibraryListing([new ScannedFile(@"Brasswing Abbot (2003)\Brasswing Abbot (2003).avi", 1, Now)], [], []),
            LibraryKind.Movies, ScanOptions.Default).Single(), Now);
        gone.MarkMissing(Now.AddDays(1));

        await using (var db = CreateContext())
        {
            db.Libraries.AddRange(divx, hd);
            db.MediaItems.AddRange(moved, newVersion, gone);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var lines = await new ReportReadModel(db).GetMissingItemsAsync(ct);

            lines.Select(l => l.DisplayTitle).ShouldBe(["Across the Tidewater (2004)", "Brasswing Abbot (2003)"], "ordered by library and title");
            var first = lines[0];
            (first.ItemId, first.LibraryName, first.AbsoluteFolder).ShouldBe((moved.Id, "Movies DivX", @"D:\Movies DivX\Across the Tidewater (2004)"));
            first.UserVerdict.ShouldBe(UserVerdictKind.ToReplace);
            first.PresentInLibrary.ShouldBe("Movies HD", "the new version in the HD library");
            first.LastSeenAtUtc.ShouldBe(Now);
            lines[1].PresentInLibrary.ShouldBeNull();
        }
    }

    [Fact]
    public async Task Tracked_show_round_trips_and_owned_episodes_are_grouped_per_show()
    {
        var ct = TestContext.Current.CancellationToken;
        var series = Library.Create("Series", @"E:\Series", LibraryKind.Series, ScoringProfile.StandardDefinition, Now);
        var movies = Library.Create("Movies DivX", @"D:\Movies DivX", LibraryKind.Movies, ScoringProfile.StandardDefinition, Now);
        var listing = new LibraryListing(
            [
                new ScannedFile(@"Marrowby (2002)\Season 01\Marrowby (2002) - S01E01-E02 - Pilot.avi", 1, Now),
                new ScannedFile(@"Marrowby (2002)\Season 01\Marrowby (2002) - S01E04.avi", 1, Now),
                new ScannedFile(@"Vellacourt (2004)\Season 01\Vellacourt (2004) - S01E01.avi", 1, Now),
                new ScannedFile(@"Vellacourt (2004)\Season 01\Vellacourt (2004) - S01E02.avi", 1, Now),
            ],
            [],
            []);
        var episodes = LibraryLayoutInterpreter.Interpret(listing, LibraryKind.Series, ScanOptions.Default)
            .Select(c => MediaItem.Discover(series.Id, c, Now))
            .ToList();
        episodes.Single(e => e.Episode!.ShowTitle == "Vellacourt" && e.Episode.EpisodeNumber == 2).MarkMissing(Now);
        var film = MediaItem.Discover(movies.Id, Candidate(), Now);

        var show = TrackedShow.Track(series.Id, "Marrowby", 2002, Now);
        show.ApplyAutomaticMatch(new ShowMatchDecision(ShowMatchState.Matched, new ShowCandidate(1718, "Marrowby", 2002, 1), []), Now);
        show.ApplyReference(new ShowReference(1718, "Marrowby", "tt0318457", ShowStatus.Ended, new DateOnly(2002, 7, 19), new DateOnly(2009, 12, 11),
            new NextEpisodeInfo(9, 1, null, "Never"), [new ReferenceEpisode(1, 1, new DateOnly(2002, 7, 19), 60, "Pilot"), new ReferenceEpisode(1, 3, null, null, null)]), Now);
        show.IgnoreGap(1, 3, "not interested", Now);
        show.SetNumbering(EpisodeNumberingMode.Titles, [new SeasonMapping(1, 11, 2, 1)], Now);
        show.SetOwnerImdbId("tt0318457", Now);

        await using (var db = CreateContext())
        {
            db.Libraries.AddRange(series, movies);
            db.MediaItems.AddRange([.. episodes, film]);
            db.TrackedShows.Add(show);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var loaded = (await new TrackedShowRepository(db).GetAllAsync(ct)).ShouldHaveSingleItem();
            (loaded.MatchState, loaded.ExternalId, loaded.ImdbId, loaded.Status).ShouldBe((ShowMatchState.Matched, (int?)1718, "tt0318457", ShowStatus.Ended));
            loaded.FirstAirDate.ShouldBe(new DateOnly(2002, 7, 19));
            loaded.NextEpisode.ShouldBe(new NextEpisodeInfo(9, 1, null, "Never"));
            loaded.Episodes.Count.ShouldBe(2);
            loaded.Episodes[0].AirDate.ShouldBe(new DateOnly(2002, 7, 19));
            loaded.Ignores.ShouldHaveSingleItem().Note.ShouldBe("not interested");
            loaded.CheckedAtUtc!.Value.Kind.ShouldBe(DateTimeKind.Utc);
            (loaded.NumberingMode, loaded.OwnerImdbId).ShouldBe((EpisodeNumberingMode.Titles, "tt0318457"));
            loaded.SeasonTable.ShouldBe([new SeasonMapping(1, 11, 2, 1)]);

            var owned = await new OwnedEpisodeReadModel(db).GetOwnedShowsAsync(ct);
            owned.Select(o => o.Key.ShowTitle).ShouldBe(["Marrowby", "Vellacourt"], ignoreOrder: true, "only series libraries, only present episodes");
            var marrowby = owned.Single(o => o.Key.ShowTitle == "Marrowby");
            marrowby.Key.ShowYear.ShouldBe(2002);
            marrowby.Episodes.ShouldContain(e => e.Season == 1 && e.FirstNumber == 1 && e.LastNumber == 2 && e.Title == "Pilot", "a multi-episode file keeps its range and title");
            owned.Single(o => o.Key.ShowTitle == "Vellacourt").Episodes.ShouldHaveSingleItem().FirstNumber.ShouldBe(1);
        }
    }

    [Fact]
    public async Task Usage_records_and_quota_snapshots_round_trip()
    {
        var ct = TestContext.Current.CancellationToken;
        var snapshot = QuotaSnapshot.Capture(Now, new QuotaWindow(0.02, Now.AddHours(3)), new QuotaWindow(0.35, Now.AddDays(2)),
            "allowed", "five_hour", QuotaSnapshotSource.RateLimitEvent, false);
        var record = AiUsageRecord.Create(Now, AiCallPurpose.Assessment, "claude-sonnet-5-5", "v1", MediaItemId.New(),
            new TokenUsage(2, 0, 2418, 210, 119), 200_000, 0.012788, 2245, 2, true, null, snapshot.FiveHour, snapshot.SevenDay);

        await using (var db = CreateContext())
        {
            var repository = new UsageRepository(db);
            repository.Add(snapshot);
            repository.Add(record);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var repository = new UsageRepository(db);
            var latest = await repository.GetLatestSnapshotAsync(ct);
            latest!.FiveHour!.Utilization.ShouldBe(0.02);
            latest.SevenDay!.ResetsAtUtc.ShouldBe(Now.AddDays(2));

            var loaded = (await repository.GetRecentRecordsAsync(10, ct)).ShouldHaveSingleItem();
            loaded.Tokens.ContextTokens.ShouldBe(2420);
            loaded.FiveHourAtStart!.Utilization.ShouldBe(0.02);
            loaded.ContextUsedFraction!.Value.ShouldBe(0.0121, 0.0001);
        }
    }

    [Fact]
    public async Task Deleting_a_library_cascades_to_items_and_analyses()
    {
        var ct = TestContext.Current.CancellationToken;
        var library = Library.Create("HD", @"D:\Movies HD", LibraryKind.Movies, ScoringProfile.HighDefinition, Now);
        var item = MediaItem.Discover(library.Id, Candidate(), Now);
        await using (var db = CreateContext())
        {
            db.Libraries.Add(library);
            db.MediaItems.Add(item);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            (await new MediaItemRepository(db).DeleteByLibraryAsync(library.Id, ct)).ShouldBe(1);
            (await db.Set<MediaItem>().CountAsync(ct)).ShouldBe(0);
        }
    }

    [Fact]
    public async Task Call_traces_and_the_dataset_source_round_trip()
    {
        var ct = TestContext.Current.CancellationToken;
        var library = Library.Create("Movies DivX", @"D:\Movies DivX", LibraryKind.Movies, ScoringProfile.StandardDefinition, Now);
        var item = MediaItem.Discover(library.Id, Candidate(), Now);
        item.RecordProbe(item.MainFile.Id, Profile(), Now);
        item.RefreshTechnicalFacts(TechnicalScoringPolicy.Default, Now);
        var analysis = QualityAnalysis.Start(item.Id, 0, item.TechnicalScore, Now);
        analysis.RecordRejection(new FrameRejection(FrameKind.Sampled, 1, 1, 590, FrameRejectionReason.Black, new FrameMetrics(4, 0, 20, 0, 9, 1), FrameSeekMode.Fast, null));
        analysis.AddFrame(FrameSample.Create(FrameKind.Sampled, 1, item.MainFile.Id, 1, TimeSpan.FromSeconds(600),
            @"lib\item\an\f1.jpg", null, @"lib\item\an\thumbs\f1.jpg", 720, 288, new FrameMetrics(60, 40, 150, 6.0, 5.5, 2.4), TonemapMethod.None, Now, FrameSeekMode.Hybrid));
        analysis.MarkFramesCaptured(MetricsScoringPolicy.Default.Evaluate(analysis.SampledFrames.Select(f => f.Metrics).ToList(), ResolutionClass.Sd), Now);
        analysis.Score(ScoringPolicy.Default, library.ScoringWeights, Now);
        item.ApplyQualitySummary(QualitySummary.From(analysis), Now);
        var trace = AiCallTrace.Create("sonnet", "low", "Base64StreamJson", true, analysis.Id.Value, "Movie: Across the Tidewater (2004)",
            [new AiImageTrace(FrameKind.Sampled, 1, 600, 720, 288, 27_062)], "{\"score\":4.8}");
        var call = AiUsageRecord.Create(Now, AiCallPurpose.Assessment, "claude-sonnet-5-5", "v1", item.Id, new TokenUsage(2, 0, 4000, 250, 0),
            1_000_000, 0.0136, 2700, 2, true, null, new QuotaWindow(0.3, Now.AddHours(2)), null, trace);
        var ping = AiUsageRecord.Create(Now, AiCallPurpose.Ping, "claude-haiku-4-5", null, null, TokenUsage.None, 200_000, 0.002, 1100, 1, true, null, null, null);

        await using (var db = CreateContext())
        {
            db.Libraries.Add(library);
            db.MediaItems.Add(item);
            db.QualityAnalyses.Add(analysis);
            db.AiUsageRecords.AddRange(call, ping);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var stored = await db.AiUsageRecords.SingleAsync(r => r.Purpose == AiCallPurpose.Assessment, ct);
            var storedTrace = stored.Trace.ShouldNotBeNull();
            storedTrace.Images.ShouldBe(trace.Images); // element-wise (records inside a list)
            (storedTrace with { Images = trace.Images }).ShouldBe(trace);

            var rows = new List<Application.Analysis.Dataset.DatasetSourceItem>();
            await foreach (var row in new AnalysisDatasetSource(db).ReadAsync(library.Id, ct))
            {
                rows.Add(row);
            }

            var only = rows.ShouldHaveSingleItem();
            only.LibraryName.ShouldBe("Movies DivX");
            only.Item.Quality!.LumaMinimumLowest.ShouldBe(40);
            only.Item.Files.Count.ShouldBe(2);
            only.Analysis.ShouldNotBeNull().MetricsEvaluation!.LiftedBlacksPenalty.ShouldBe(1);
            only.Analysis.ScoreBreakdown!.TechnicalWeight.ShouldBe(0.85);
            only.Analysis.Frames.ShouldHaveSingleItem().SeekMode.ShouldBe(FrameSeekMode.Hybrid);
            only.Calls.ShouldHaveSingleItem().Trace!.Images.ShouldHaveSingleItem().Bytes.ShouldBe(27_062);
            only.History.ShouldHaveSingleItem().Id.ShouldBe(analysis.Id);
            only.Analysis.CaptureRejections.ShouldHaveSingleItem().Reason.ShouldBe(FrameRejectionReason.Black);
        }
    }

    [Fact]
    public async Task Usage_records_with_shared_value_objects_can_be_saved_together()
    {
        // TokenUsage.None and a snapshot's quota windows are shared instances; EF Core owned types need one instance per user.
        var ct = TestContext.Current.CancellationToken;
        var window = new QuotaWindow(0.3, Now.AddHours(2));
        var snapshot = QuotaSnapshot.Capture(Now, window, window, "allowed", "five_hour", QuotaSnapshotSource.RateLimitEvent, false);
        var first = AiUsageRecord.Create(Now, AiCallPurpose.Assessment, "m", "v1", null, TokenUsage.None, null, null, 0, 0, false, "timeout", window, window);
        var second = AiUsageRecord.Create(Now, AiCallPurpose.Ping, "m", null, null, TokenUsage.None, null, null, 0, 0, false, "timeout", window, window);

        await using (var db = CreateContext())
        {
            db.AiUsageRecords.AddRange(first, second);
            db.QuotaSnapshots.Add(snapshot);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            (await db.AiUsageRecords.CountAsync(ct)).ShouldBe(2);
            (await db.AiUsageRecords.AllAsync(r => r.Tokens.InputTokens == 0, ct)).ShouldBeTrue();
        }
    }

    [Fact]
    public async Task Usage_records_keep_their_provider_and_the_api_totals_sum_only_its_calls_since_the_time()
    {
        var ct = TestContext.Current.CancellationToken;
        var api = AiUsageRecord.Create(Now, AiCallPurpose.Assessment, "claude-sonnet-5-5", "v1", null, new TokenUsage(1500, 700, 0, 250, 0), 1_000_000, 0.0056,
            900, 1, true, null, null, null, null, ServiceId.AnthropicApi);
        var earlier = AiUsageRecord.Create(Now.AddDays(-2), AiCallPurpose.Assessment, "claude-sonnet-5-5", "v1", null, new TokenUsage(1000, 0, 0, 100, 0), 1_000_000,
            0.0030, 900, 1, true, null, null, null, null, ServiceId.AnthropicApi);
        var claudeCode = AiUsageRecord.Create(Now, AiCallPurpose.Assessment, "claude-sonnet-5-5", "v1", null, new TokenUsage(2, 2000, 2851, 257, 0), null, 0.0145,
            900, 1, true, null, null, null);

        await using (var db = CreateContext())
        {
            db.AiUsageRecords.AddRange(api, earlier, claudeCode);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var totals = await new UsageRepository(db).GetTotalsAsync(ServiceId.AnthropicApi, Now.AddHours(-1), ct);
            totals.Calls.ShouldBe(1, "the earlier call and Claude Code's are not the API's of this period");
            totals.CostUsd.ShouldBe(0.0056, 1e-12);
            totals.Tokens.ShouldBe(1500 + 700 + 250);
            (await db.AiUsageRecords.SingleAsync(r => r.Id == claudeCode.Id, ct)).Provider.ShouldBe(ServiceId.ClaudeCode, "a call without a provider is Claude Code's");
        }
    }

    [Fact]
    public async Task Jobs_round_trip_with_stage_progress_and_the_read_model_counts_entries_in_sql()
    {
        var ct = TestContext.Current.CancellationToken;
        var library = Library.Create("Movies DivX", @"D:\Movies DivX", LibraryKind.Movies, ScoringProfile.StandardDefinition, Now);
        var item = MediaItem.Discover(library.Id, Candidate(), Now);
        var other = MediaItemId.New();
        var job = AnalysisJob.Create("DivX — analysis", JobStages.All, new JobOptions(true, false, true, "opus"), [(item.Id, 5), (other, 1)], Now);
        job.Start(Now);
        var first = job.TakeNext(Now)!;
        job.MarkStageDone(first.Id, JobStages.Capture, Now);
        job.FinishEntryWithOutcome(first.Id, QueueEntryState.Failed, "AI InvalidOutput: bad json", Now);

        await using (var db = CreateContext())
        {
            db.Libraries.Add(library);
            db.MediaItems.Add(item);
            new AnalysisJobRepository(db).Add(job);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var repository = new AnalysisJobRepository(db);
            var open = (await repository.GetOpenAsync(ct)).ShouldNotBeNull();
            open.Id.ShouldBe(job.Id);
            open.Options.PreciseMode.ShouldBeTrue();
            open.Options.ModelOverride.ShouldBe("opus");
            var entry = open.Entries.Single(e => e.MediaItemId == item.Id);
            entry.CompletedStages.ShouldBe(JobStages.Capture);
            entry.Outcome.ShouldBe("AI InvalidOutput: bad json");
            entry.State.ShouldBe(QueueEntryState.Failed);

            var readModel = new JobReadModel(db);
            var line = (await readModel.GetHistoryAsync(5, ct)).ShouldHaveSingleItem();
            (line.Total, line.Done, line.Failed, line.Skipped).ShouldBe((2, 0, 1, 0));
            line.Status.ShouldBe(JobStatus.Running);
            var failure = (await readModel.GetEntriesAsync(job.Id, QueueEntryState.Failed, 10, ct)).ShouldHaveSingleItem();
            failure.Title.ShouldBe("Across the Tidewater (2004)");
            failure.Outcome.ShouldBe("AI InvalidOutput: bad json");
            failure.Attempts.ShouldBe(1);

            var snapshot = (await readModel.GetOpenSnapshotAsync(ct)).ShouldNotBeNull();
            (snapshot.Total, snapshot.Captured, snapshot.Assessed, snapshot.Failed, snapshot.InProgress).ShouldBe((2, 1, 0, 1, 0));
            snapshot.Status.ShouldBe(JobStatus.Running);
            (await readModel.GetSnapshotAsync(job.Id, ct)).ShouldNotBeNull().Name.ShouldBe("DivX — analysis");
            (await readModel.GetLatestSnapshotAsync(ct)).ShouldNotBeNull().JobId.ShouldBe(job.Id);

            open.Pause(Now, "Stopped by an error: x");

            // A library sync adds a new item and restarts the failed one; the new entry must be inserted, not updated.
            open.Enqueue([(MediaItemId.New(), 3), (item.Id, 7)], Now).ShouldBe(2);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var reloaded = (await new AnalysisJobRepository(db).GetAsync(job.Id, ct)).ShouldNotBeNull();
            reloaded.Status.ShouldBe(JobStatus.Paused);
            reloaded.StatusReason.ShouldBe("Stopped by an error: x");
            reloaded.Entries.Count.ShouldBe(3);
            var restarted = reloaded.Entries.Single(e => e.MediaItemId == item.Id);
            (restarted.State, restarted.CompletedStages, restarted.Outcome, restarted.Priority)
                .ShouldBe((QueueEntryState.Pending, JobStages.None, (string?)null, 7));
            reloaded.Cancel(Now);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            (await new AnalysisJobRepository(db).GetOpenAsync(ct)).ShouldBeNull();
        }
    }

    [Fact]
    public async Task A_queue_entry_keeps_its_stored_suggestion_with_every_probe()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = TranscodeSettings.Default with { Quality = 20, ExcludedAudioLanguages = ["srp"] };
        var entry = TranscodeEntry.Queue(null, "Bramblewood (2015)", @"D:\Movies HD\Bramblewood (2015)\Bramblewood (2015).mkv", 5_900_000_000, Now, "720p H.264", settings,
            @"G:\Encodes\Bramblewood (2015) [x265].mkv", [], 1, Now).Value;
        var best = new CrfProbe(23, 95.4, 93.6, 250_000, 21.5);
        CrfProbe[] probes = [new(20, 97.1, 95.5, 400_000, 20), best];
        var suggestion = new TranscodeSuggestion(settings with { Quality = 23, Goal = TranscodeGoal.QualityTarget }, best, probes,
            new TranscodeEstimate(1_900_000_000, TimeSpan.FromMinutes(70), 21.5, X265Preset.Slow, true, true), new SegmentMeasurement(21.5, 250_000, X265Preset.Slow), true,
            TimeSpan.FromMinutes(9), [.. probes.Select(p => new SuggestProbe(p, X265Preset.Slow, false, (long)(p.BytesPerSecond * 5400), TimeSpan.FromMinutes(70), true))],
            5_900_000_000, 95, true, Now, Rules: new SuggestRules(95, 3, 2.21, 2, SuggestChoice.Balanced, [new EncoderAim(VideoEncoder.X265, 0.46, 13)], 4, FilmCeiling: true),
            Smallest: best, Balanced: probes[0], Chosen: new SuggestPoint(VideoEncoder.X265, 23),
            BalancedPoints: [new SuggestPoint(VideoEncoder.X265, 20), new SuggestPoint(VideoEncoder.SvtAv1, 28)]);
        entry.RecordSuggestion(suggestion, Now).IsSuccess.ShouldBeTrue();
        var trueHd = new SourceTrack(1, TrackKind.Audio, "truehd", "Dolby TrueHD + Dolby Atmos", 8, null, "eng", null, true, false, 6_999_397_140);
        var ac3 = new SourceTrack(2, TrackKind.Audio, "ac3", null, 6, 640_000, "eng", null, false, false, null);
        entry.RecordPlannedTracks(new TrackPlanResult(
        [
            new TrackPlan(trueHd, TrackAction.Convert, AudioCodec.Ac3, 640, 6, null, "lossless"),
            new TrackPlan(ac3, TrackAction.Copy, null, null, null, null, "lossy within the limit"),
        ], [])).IsSuccess.ShouldBeTrue();

        await using (var db = CreateContext())
        {
            new TranscodeEntryRepository(db).Add(entry);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var loaded = (await new TranscodeEntryRepository(db).GetAsync(entry.Id, ct)).ShouldNotBeNull();

            // What the plan does with each track comes back for the queue row.
            loaded.PlannedTracks.ShouldBe(
            [
                new PlannedTrack(1, TrackKind.Audio, "truehd", "Dolby TrueHD + Dolby Atmos", 8, TrackAction.Convert, AudioCodec.Ac3, 6, 640),
                new PlannedTrack(2, TrackKind.Audio, "ac3", null, 6, TrackAction.Copy),
            ]);
            var stored = loaded.Suggestion.ShouldNotBeNull();
            stored.Best.ShouldBe(best);
            stored.Results.Count.ShouldBe(2);
            stored.IsBest(stored.Results[1]).ShouldBeTrue();
            stored.Settings.ExcludedAudioLanguages.ShouldBe(["srp"]);
            stored.Estimate.ExpectedTime.ShouldBe(TimeSpan.FromMinutes(70));
            stored.Elapsed.ShouldBe(TimeSpan.FromMinutes(9));
            (stored.VmafTarget, stored.Thorough, stored.AnalysedAtUtc).ShouldBe((95.0, true, Now));
            loaded.SuggestionStatus.ShouldBe(SuggestionStatus.Open);

            // The rules it was made by, the smallest and the balanced point and a real choice come back as they were.
            var rules = stored.Rules.ShouldNotBeNull();
            (rules.WeakestMargin, rules.PerDoubling, rules.Choice, rules.LearnedFrom, rules.AimFor(VideoEncoder.X265)).ShouldBe((3.0, 2.21, SuggestChoice.Balanced, 4, 95.46));
            (stored.Smallest, stored.Balanced, stored.Chosen).ShouldBe((best, probes[0], new SuggestPoint(VideoEncoder.X265, 23)));

            // The ceiling in the film and each encoder's balanced point too; rules stored before keep the ceiling of the samples.
            (rules.FilmCeiling, rules.CeilingFor(VideoEncoder.X265)).ShouldBe((true, 97.46));
            stored.BalancedPoints.ShouldBe([new SuggestPoint(VideoEncoder.X265, 20), new SuggestPoint(VideoEncoder.SvtAv1, 28)]);
            stored.BalancedOf(VideoEncoder.X265).ShouldNotBeNull().Probe.Crf.ShouldBe(20);
            // (the options of the persistence layer: web defaults, enums as strings)
            var before = System.Text.Json.JsonSerializer.Deserialize<SuggestRules>("""{"target":95,"weakestMargin":3,"perDoubling":2,"ceilingAbove":2,"choice":"Balanced"}""",
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } });
            (before.ShouldNotBeNull().FilmCeiling, before.CeilingFor(VideoEncoder.X265)).ShouldBe((false, 97.0));

            // A new analysis replaces the stored one.
            loaded.RecordSuggestion(stored with { VmafTarget = 97, Best = probes[0] }, Now).IsSuccess.ShouldBeTrue();
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var reloaded = (await new TranscodeEntryRepository(db).GetAsync(entry.Id, ct)).ShouldNotBeNull();
            reloaded.Suggestion.ShouldNotBeNull().VmafTarget.ShouldBe(97);
            reloaded.Suggestion.Best.Crf.ShouldBe(20);
            (reloaded.Kind, reloaded.Suggestion.WholeSource).ShouldBe((EncodeSourceKind.Film, false));
        }
    }

    [Fact]
    public async Task An_excluded_film_keeps_what_its_analysis_found_and_one_left_out_by_the_user_none()
    {
        var ct = TestContext.Current.CancellationToken;
        var path = @"D:\Movies HD\Larkspur Lane (1946)\Larkspur Lane (1946).mkv";
        var entry = TranscodeEntry.Queue(MediaItemId.New(), "Larkspur Lane (1946)", path, 4_185_195_198, Now, "1080p H.264", TranscodeSettings.Default,
            @"G:\Encodes\Larkspur Lane (1946) [x265].mkv", [], 1, Now).Value;
        var best = new CrfProbe(18, 95.0, 94.1, 598_000, 84.5);
        var suggestion = new TranscodeSuggestion(TranscodeSettings.Default with { Encoder = VideoEncoder.SvtAv1, Quality = 18 }, best, [best],
            new TranscodeEstimate(3_960_000_000, TimeSpan.FromMinutes(38), 84.5, X265Preset.Slow, true, true), new SegmentMeasurement(84.5, 598_000, X265Preset.Slow), false,
            TimeSpan.FromMinutes(5), [new SuggestProbe(best, X265Preset.Slow, false, 3_960_000_000, TimeSpan.FromMinutes(38), false, VideoEncoder.SvtAv1)], 4_185_195_198, 95, true, Now,
            SizeLimitBytes: 3_348_156_158, Encoders: [VideoEncoder.X265, VideoEncoder.SvtAv1]);
        entry.RecordSuggestion(suggestion, Now).IsSuccess.ShouldBeTrue();
        var notPaying = EncodeExclusion.Of(entry, Now);
        var chosen = EncodeExclusion.ByUser(MediaItemId.New(), "Copperline (2003)", @"D:\Movies HD\Copperline (2003)\Copperline (2003).mkv", 2_000_000_000, Now);

        await using (var db = CreateContext())
        {
            var repository = new EncodeExclusionRepository(db);
            repository.Add(notPaying);
            repository.Add(chosen);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var loaded = await new EncodeExclusionRepository(db).GetAllAsync(ct);
            loaded.Count.ShouldBe(2);
            var film = loaded.Single(exclusion => exclusion.Id == notPaying.Id);
            (film.Reason, film.Title, film.Path, film.SizeBytes, film.MediaItemId, film.ExcludedAtUtc).ShouldBe(
                (ExclusionReason.DoesNotPayOff, "Larkspur Lane (1946)", path, 4_185_195_198L, entry.MediaItemId, Now));
            film.Finding.ShouldBe(new ExclusionFinding(VideoEncoder.SvtAv1, 18, 95.0, 95, 3_960_000_000, 4_185_195_198, 20, true, Now));
            film.Finding!.ChangePercent.ShouldBe(-5.38, 0.01);
            film.AppliesTo(path.ToUpperInvariant(), 4_185_195_198).ShouldBeTrue();
            film.AppliesTo(path, 4_185_195_199).ShouldBeFalse();
            var other = loaded.Single(exclusion => exclusion.Id == chosen.Id);
            (other.Reason, other.Finding).ShouldBe((ExclusionReason.ChosenByUser, null));

            // Returning a film to the candidates removes only its exclusion.
            new EncodeExclusionRepository(db).Remove(other);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            (await new EncodeExclusionRepository(db).GetAllAsync(ct)).ShouldHaveSingleItem().Id.ShouldBe(notPaying.Id);
        }
    }

    [Fact]
    public async Task A_gopro_entry_keeps_its_kind_and_a_suggestion_measured_on_the_whole_clip()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = TranscodeSettings.Default with { Encoder = VideoEncoder.SvtAv1, Quality = 52, Goal = TranscodeGoal.QualityTarget };
        var entry = TranscodeEntry.Queue(null, "2026-03-14 Coast trip · GX010002", @"G:\GoPro\2026-03-14 Coast trip\GX010002.MP4", 190_000_000, Now, "GoPro HERO11 Black", settings,
            @"G:\Encodes\2026-03-14 Coast trip\GX010002 [AV1].mkv", [], 1, Now, EncodeSourceKind.GoPro).Value;
        var best = new CrfProbe(52, 95.3, 95.3, 375_000, 9.5);
        var suggestion = new TranscodeSuggestion(settings, best, [best], new TranscodeEstimate(13_000_000, TimeSpan.FromMinutes(2), 9.5, X265Preset.Slow, true, true),
            new SegmentMeasurement(9.5, 375_000, X265Preset.Slow), true, TimeSpan.FromMinutes(6), [new SuggestProbe(best, X265Preset.Slow, false, 13_000_000, TimeSpan.FromMinutes(2), true, VideoEncoder.SvtAv1)],
            190_000_000, 95, false, Now, WholeSource: true, CopyVideo: true);
        entry.RecordSuggestion(suggestion, Now).IsSuccess.ShouldBeTrue();
        entry.ChangeSettings(settings with { CopyVideo = true }, @"G:\Encodes\2026-03-14 Coast trip\GX010002.mkv", [], Now).IsSuccess.ShouldBeTrue();

        await using (var db = CreateContext())
        {
            new TranscodeEntryRepository(db).Add(entry);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var loaded = (await new TranscodeEntryRepository(db).GetAsync(entry.Id, ct)).ShouldNotBeNull();
            loaded.Kind.ShouldBe(EncodeSourceKind.GoPro);
            (loaded.Suggestion.ShouldNotBeNull().WholeSource, loaded.Suggestion.CopyVideo, loaded.Settings.CopyVideo).ShouldBe((true, true, true));
            loaded.SuggestionStatus.ShouldBe(SuggestionStatus.Accepted);
        }
    }

    [Fact]
    public async Task A_suggestion_from_a_stopped_analysis_keeps_that_it_was_stopped()
    {
        // a thorough analysis stopped after four probes keeps them as its suggestion.
        var ct = TestContext.Current.CancellationToken;
        var settings = TranscodeSettings.Default with { Quality = 26, Goal = TranscodeGoal.QualityTarget };
        var entry = TranscodeEntry.Queue(null, "Wildreach (2006) S01E07", @"E:\Series\Wildreach (2006)\Season 01\S1E07 - Open Steppe.mkv", 4_695_146_661, Now, "1080p",
            settings, @"G:\Encodes\Wildreach (2006)\Season 01\S1E07 - Open Steppe [x265].mkv", [], 1, Now).Value;
        var best = new CrfProbe(26, 95.46, 92.7, 626_000, 4.6);
        var suggestion = new TranscodeSuggestion(settings, best, [best], new TranscodeEstimate(2_180_000_000, TimeSpan.FromHours(3), 4.6, X265Preset.Slow, true, true),
            new SegmentMeasurement(4.6, 626_000, X265Preset.Slow), true, TimeSpan.FromMinutes(19), [new SuggestProbe(best, X265Preset.Slow, false, 2_180_000_000, TimeSpan.FromHours(3), true)],
            4_695_146_661, 95, true, Now, Stopped: true);
        entry.RecordSuggestion(suggestion, Now).IsSuccess.ShouldBeTrue();

        await using (var db = CreateContext())
        {
            new TranscodeEntryRepository(db).Add(entry);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var loaded = (await new TranscodeEntryRepository(db).GetAsync(entry.Id, ct)).ShouldNotBeNull();
            (loaded.Suggestion.ShouldNotBeNull().Stopped, loaded.Suggestion.Thorough, loaded.Suggestion.Best.Crf).ShouldBe((true, true, 26));
        }
    }

    [Fact]
    public async Task Duplicate_candidates_come_from_the_present_items_and_a_kept_group_round_trips()
    {
        // Duplicates: the same film in DivX (two parts) and HD, an episode twice in one season folder; a missing copy is no candidate.
        var ct = TestContext.Current.CancellationToken;
        var divx = Library.Create("Movies DivX", @"D:\Movies DivX", LibraryKind.Movies, ScoringProfile.StandardDefinition, Now);
        var hd = Library.Create("Movies HD", @"D:\Movies HD", LibraryKind.Movies, ScoringProfile.HighDefinition, Now);
        var series = Library.Create("Series", @"E:\Series", LibraryKind.Series, ScoringProfile.HighDefinition, Now);
        var old = MediaItem.Discover(divx.Id, Candidate(), Now);
        old.SetUserVerdict(UserVerdictKind.ToReplace, null, Now);
        var better = MediaItem.Discover(hd.Id, Candidate(), Now);
        var gone = MediaItem.Discover(hd.Id, LibraryLayoutInterpreter.Interpret(
            new LibraryListing([new ScannedFile(@"Across the Tidewater (2004) old\Across the Tidewater (2004).mkv", 1, Now)], [], []), LibraryKind.Movies, ScanOptions.Default).Single(), Now);
        gone.MarkMissing(Now);
        var episodes = LibraryLayoutInterpreter.Interpret(
            new LibraryListing(
            [
                new ScannedFile(@"Ravenmoor (2015)\Season 03\S3E04 - Long Shadows.avi", 650_000_000, Now),
                new ScannedFile(@"Ravenmoor (2015)\Season 03\S3E04 - Long Shadows.mp4", 370_000_000, Now),
            ], [], []),
            LibraryKind.Series, ScanOptions.Default).Select(candidate => MediaItem.Discover(series.Id, candidate, Now)).ToList();

        await using (var db = CreateContext())
        {
            db.Libraries.AddRange(divx, hd, series);
            db.MediaItems.AddRange([old, better, gone, .. episodes]);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var candidates = await new CatalogReadModel(db, Substitute.For<IFrameStore>()).GetDuplicateCandidatesAsync(ct);

            candidates.Count.ShouldBe(4);
            var divxCopy = candidates.Single(c => c.Id == old.Id);
            (divxCopy.LibraryName, divxCopy.Title, divxCopy.Year, divxCopy.SizeBytes, divxCopy.Verdict).ShouldBe(("Movies DivX", "Across the Tidewater", 2004, 1_400_000_000L, UserVerdictKind.ToReplace));
            divxCopy.Files.ShouldBe([@"D:\Movies DivX\Across the Tidewater (2004)\Across the Tidewater (2004) CD1.avi", @"D:\Movies DivX\Across the Tidewater (2004)\Across the Tidewater (2004) CD2.avi"]);
            divxCopy.AbsoluteFolder.ShouldBe(@"D:\Movies DivX\Across the Tidewater (2004)");
            var episode = candidates.First(c => c.Kind == MediaItemKind.Episode);
            (episode.Title, episode.Season, episode.Episode).ShouldBe(("Ravenmoor", 3, 4));

            var groups = DuplicatePolicy.Find(candidates);
            groups.Select(g => (g.Match, g.Copies.Count)).ShouldBe([(DuplicateMatch.SameFilm, 2), (DuplicateMatch.SameEpisode, 2)], ignoreOrder: true);
            groups.Single(g => g.Match == DuplicateMatch.SameFilm).First.Id.ShouldBe(better.Id, "the DivX copy is marked To replace");

            var repository = new DuplicateIgnoreRepository(db);
            repository.Add(DuplicateIgnore.Keep(groups[0], Now));
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var kept = (await new DuplicateIgnoreRepository(db).GetAllAsync(ct)).ShouldHaveSingleItem();
            var groups = DuplicatePolicy.Find(await new CatalogReadModel(db, Substitute.For<IFrameStore>()).GetDuplicateCandidatesAsync(ct));
            groups.Count(kept.Covers).ShouldBe(1);
        }
    }

    [Fact]
    public async Task Tracked_films_and_film_series_round_trip_with_candidates_parts_and_ignores()
    {
        // a matched film with its collection, a film to confirm with candidates, a series with an ignored film.
        var ct = TestContext.Current.CancellationToken;
        var brassfield = TrackedFilm.Track("Brassfield", 1988, Now);
        brassfield.ApplyAutomaticMatch(FilmSeriesPolicy.Decide("Brassfield", 1988, [new FilmSearchHit(7703, "Brassfield", null, new DateOnly(1988, 6, 24))]), Now);
        brassfield.ApplyDetails(new FilmReference(7703, "Brassfield", new DateOnly(1988, 6, 24), 7790, "Brassfield Collection"), Now);
        var tollgate = TrackedFilm.Track("The Tollgate", 2013, Now);
        tollgate.ApplyAutomaticMatch(FilmSeriesPolicy.Decide("The Tollgate", 2013,
            [new FilmSearchHit(158411, "The Tollgate", null, new DateOnly(2013, 3, 14)), new FilmSearchHit(158412, "The Tollgate", null, new DateOnly(2013, 1, 1))]), Now);
        var series = FilmCollection.Read(new CollectionReference(7790, "Brassfield Collection",
            [new CollectionPart(7706, "Brassfield 2", new DateOnly(1990, 7, 13)), new CollectionPart(7703, "Brassfield", new DateOnly(1988, 6, 24)), new CollectionPart(999999, "Brassfield 6", null)]), Now);
        series.SetPartIgnored(7706, true);
        var hollowmere = TrackedFilm.Track("Hollowmere", 2009, Now);
        hollowmere.ApplyServerMatch(22917, "Hollowmere", "tmdb:22917", Now); // from Plex
        var quarrytown = TrackedFilm.Track("Quarrytown", 2008, Now);
        quarrytown.Reject(Now); // Not this film

        await using (var db = CreateContext())
        {
            var films = new TrackedFilmRepository(db);
            films.Add(brassfield);
            films.Add(tollgate);
            films.Add(hollowmere);
            films.Add(quarrytown);
            new FilmCollectionRepository(db).Add(series);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var films = await new TrackedFilmRepository(db).GetAllAsync(ct);
            var matched = films.Single(f => f.FilmKey == "brassfield|1988");
            (matched.MatchState, matched.ExternalId, matched.CollectionId, matched.CollectionName, matched.CheckedAtUtc).ShouldBe(
                (ShowMatchState.Matched, 7703, 7790, "Brassfield Collection", Now));
            var unsure = films.Single(f => f.Title == "The Tollgate");
            unsure.MatchState.ShouldBe(ShowMatchState.NeedsConfirmation);
            unsure.Candidates.Select(c => c.Id).ShouldBe(["158411", "158412"]);
            (matched.MatchSource, unsure.MatchSource).ShouldBe((LinkSource.Search, LinkSource.Search));
            (films.Single(f => f.Title == "Hollowmere").MatchSource, films.Single(f => f.Title == "Hollowmere").MediaServerId).ShouldBe((LinkSource.MediaServer, "tmdb:22917"));
            var rejected = films.Single(f => f.Title == "Quarrytown");
            (rejected.MatchState, rejected.MatchSource, rejected.IsOwnerDecision).ShouldBe((ShowMatchState.NeedsConfirmation, LinkSource.Owner, true));

            var stored = (await new FilmCollectionRepository(db).GetAllAsync(ct)).ShouldHaveSingleItem();
            stored.Parts.Select(p => p.Title).ShouldBe(["Brassfield", "Brassfield 2", "Brassfield 6"]);
            stored.Parts[2].ReleaseDate.ShouldBeNull();
            stored.IgnoredParts.ShouldBe(["7706"]);
        }
    }

    [Fact]
    public async Task The_age_of_the_tmdb_data_and_its_removal_round_trip()
    {
        // migration TmdbDataAge: searched_at_utc (shows, films), tmdb_data_removed_at_utc (shows, films, film series).
        var ct = TestContext.Current.CancellationToken;
        var series = Library.Create("Series", @"E:\Series", LibraryKind.Series, ScoringProfile.StandardDefinition, Now);
        var waiting = TrackedShow.Track(series.Id, "Ashgrove", 2004, Now);
        waiting.ApplyAutomaticMatch(new ShowMatchDecision(ShowMatchState.NeedsConfirmation, null, [new ShowCandidate(10, "Ashgrove", 2004, 0.9)]), Now);
        var removed = TrackedShow.Track(series.Id, "Marrowby", 2002, Now);
        removed.ApplyAutomaticMatch(new ShowMatchDecision(ShowMatchState.Matched, new ShowCandidate(1718, "Marrowby", 2002, 1), []), Now);
        removed.IgnoreGap(1, 3, "not interested", Now);
        removed.RemoveTmdbData(Now.AddMonths(7));
        var film = TrackedFilm.Track("Brassfield", 1988, Now);
        film.ApplyAutomaticMatch(FilmSeriesPolicy.Decide("Brassfield", 1988, [new FilmSearchHit(7703, "Brassfield", null, new DateOnly(1988, 6, 24))]), Now);
        film.ApplyDetails(new FilmReference(7703, "Brassfield", new DateOnly(1988, 6, 24), 7790, "Brassfield Collection", 101), Now);
        film.RemoveTmdbData(Now.AddMonths(7));
        var collection = FilmCollection.Read(new CollectionReference(7790, "Brassfield Collection", [new CollectionPart(7703, "Brassfield", null)]), Now);
        collection.SetIgnored(true);
        collection.RemoveTmdbData(Now.AddMonths(7));

        await using (var db = CreateContext())
        {
            db.Libraries.Add(series);
            db.TrackedShows.AddRange(waiting, removed);
            new TrackedFilmRepository(db).Add(film);
            new FilmCollectionRepository(db).Add(collection);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var shows = await new TrackedShowRepository(db).GetAllAsync(ct);
            var ashgrove = shows.Single(s => s.ShowTitle == "Ashgrove");
            (ashgrove.SearchedAtUtc, ashgrove.TmdbDataObtainedAtUtc, ashgrove.TmdbDataRemovedAtUtc).ShouldBe(((DateTime?)Now, (DateTime?)Now, (DateTime?)null));
            ashgrove.SearchedAtUtc!.Value.Kind.ShouldBe(DateTimeKind.Utc);
            var marrowby = shows.Single(s => s.ShowTitle == "Marrowby");
            (marrowby.TmdbDataRemovedAtUtc, marrowby.ExternalId, marrowby.HoldsTmdbData, marrowby.Ignores.Count).ShouldBe(((DateTime?)Now.AddMonths(7), (int?)1718, false, 1));

            var storedFilm = (await new TrackedFilmRepository(db).GetAllAsync(ct)).ShouldHaveSingleItem();
            (storedFilm.TmdbDataRemovedAtUtc, storedFilm.ExternalId, storedFilm.CollectionId, storedFilm.RuntimeMinutes, storedFilm.ExternalTitle)
                .ShouldBe(((DateTime?)Now.AddMonths(7), (int?)7703, (int?)7790, (int?)null, (string?)null));
            var storedCollection = (await new FilmCollectionRepository(db).GetAllAsync(ct)).ShouldHaveSingleItem();
            (storedCollection.Name, storedCollection.Parts.Count, storedCollection.IsIgnored, storedCollection.TmdbDataRemovedAtUtc)
                .ShouldBe((string.Empty, 0, true, (DateTime?)Now.AddMonths(7)));
        }
    }

    [Fact]
    public async Task File_health_records_round_trip_with_findings_and_the_user_s_ignores()
    {
        // one row per media file, findings and ignores as JSON; the TMDB runtime of a film.
        var ct = TestContext.Current.CancellationToken;
        var fileId = MediaFileId.New();
        var record = Domain.Health.FileHealthRecord.Start(fileId, MediaItemId.New());
        record.Record(
        [
            new Domain.Health.HealthFinding(Domain.Health.HealthFindingKind.ZeroFilled, Domain.Health.HealthSeverity.Problem, 90, 0.67, 0.015),
            new Domain.Health.HealthFinding(Domain.Health.HealthFindingKind.WrongExtension, Domain.Health.HealthSeverity.Note, Detail: "mkv"),
        ], 730_759_168, Now, Domain.Health.HealthCheckLevel.Quick, Now);
        record.SetIgnored(Domain.Health.HealthFindingKind.WrongExtension, true);
        var film = TrackedFilm.Track("Quarrytown", 2008, Now);
        film.ApplyServerMatch(8931, "Quarrytown", "tmdb:8931", Now);
        film.ApplyDetails(new FilmReference(8931, "Quarrytown", new DateOnly(2008, 6, 27), null, null, 110), Now);

        await using (var db = CreateContext())
        {
            new FileHealthRepository(db).Add(record);
            new TrackedFilmRepository(db).Add(film);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var stored = (await new FileHealthRepository(db).GetAllAsync(ct)).ShouldHaveSingleItem();
            (stored.FileId, stored.CheckedSizeBytes, stored.Level, stored.Verdict).ShouldBe((fileId, 730_759_168L, Domain.Health.HealthCheckLevel.Quick, (Domain.Health.HealthSeverity?)Domain.Health.HealthSeverity.Problem));
            stored.Findings.ShouldBe(record.Findings);
            stored.Ignored.ShouldBe([Domain.Health.HealthFindingKind.WrongExtension]);
            (await new TrackedFilmRepository(db).GetAllAsync(ct)).ShouldHaveSingleItem().RuntimeMinutes.ShouldBe(110);
        }
    }

    private static MediaItemCandidate Candidate()
    {
        var written = new DateTime(2014, 3, 30, 0, 0, 0, DateTimeKind.Utc);
        var listing = new LibraryListing(
            [
                new ScannedFile(@"Across the Tidewater (2004)\Across the Tidewater (2004) CD1.avi", 700_000_000, written),
                new ScannedFile(@"Across the Tidewater (2004)\Across the Tidewater (2004) CD2.avi", 700_000_000, written),
                new ScannedFile(@"Across the Tidewater (2004)\Across the Tidewater (2004) CD1 MK.srt", 40_000, written),
            ],
            [],
            []);
        return LibraryLayoutInterpreter.Interpret(listing, LibraryKind.Movies, ScanOptions.Default).Single();
    }

    private static TechnicalProfile Profile() => new(
        "avi",
        TimeSpan.FromSeconds(3500),
        826_923,
        new VideoStreamInfo("mpeg4", "Advanced Simple Profile", 720, 288, 25, 8, "yuv420p", null, null, HdrFormat.Sdr, null, null, "5:2", "progressive", 693_075),
        [new AudioStreamInfo("mp3", 2, null)],
        0);

    [Fact]
    public async Task Size_records_and_replaced_films_round_trip_and_outlive_the_removed_item()
    {
        var ct = TestContext.Current.CancellationToken;
        var library = Library.Create("Movies HD", @"D:\Movies HD", LibraryKind.Movies, ScoringProfile.HighDefinition, Now);
        static MediaItemCandidate Copy(string name, long size) => LibraryLayoutInterpreter.Interpret(
            new LibraryListing([new ScannedFile($@"Salt Meridian (2023)\{name}", size, Now)], [], []), LibraryKind.Movies, ScanOptions.Default).Single();
        var item = MediaItem.Discover(library.Id, Copy("Salt Meridian (2023).mkv", 8_490_000_000), Now);
        var before = ItemFiles.Of(item);
        item.ApplyScan(Copy("Salt Meridian (2023) [x265].mkv", 4_958_432_883), Now.AddDays(1));
        var change = ReplacementPolicy.Compare(library.Id, before, ItemFiles.Of(item), Now.AddDays(1)).ShouldNotBeNull();
        change.RecordNewCodec("hevc");

        await using (var db = CreateContext())
        {
            db.Libraries.Add(library);
            db.MediaItems.Add(item);
            var history = new LibraryHistoryRepository(db);
            history.Add(LibrarySizeSnapshot.Record(library.Id, Now, SizeRecordSource.Baseline, [item], null));
            history.Add(LibrarySizeSnapshot.Record(library.Id, Now.AddDays(1), SizeRecordSource.Scan, [item], new DriveSpace(@"F:\", 10_000_000_000_000, 366_231_567_117)));
            history.Add(change);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateContext())
        {
            var history = new LibraryHistoryRepository(db);
            (await history.HasSnapshotsAsync(library.Id, ct)).ShouldBeTrue();
            var records = await history.GetSnapshotsAsync(ct);
            records.Select(r => r.Source).ShouldBe([SizeRecordSource.Baseline, SizeRecordSource.Scan], "oldest first");
            records[0].Drive.ShouldBeNull();
            records[1].Drive.ShouldBe(new DriveSpace(@"F:\", 10_000_000_000_000, 366_231_567_117));
            var loaded = (await history.GetChangesAsync(ct)).ShouldHaveSingleItem();
            (loaded.Kind, loaded.OldBytes, loaded.NewBytes, loaded.NewCodec).ShouldBe((FileChangeKind.OtherFiles, 8_490_000_000L, 4_958_432_883L, "hevc"));
            loaded.NewPaths.ShouldBe([@"Salt Meridian (2023)\Salt Meridian (2023) [x265].mkv"]);
            loaded.OldItemId.ShouldBe(item.Id);

            // The user removes the film from the catalogue: the record stays with its title, the link is gone.
            var tracked = (await new MediaItemRepository(db).GetAsync(item.Id, ct)).ShouldNotBeNull();
            tracked.MarkMissing(Now.AddDays(2));
            await db.SaveChangesAsync(ct);
            (await new MediaItemRepository(db).DeleteMissingAsync([item.Id], ct)).ShouldBe(1);
        }

        await using (var db = CreateContext())
        {
            var kept = (await new LibraryHistoryRepository(db).GetChangesAsync(ct)).ShouldHaveSingleItem();
            (kept.OldItemId, kept.NewItemId, kept.Title).ShouldBe((null, null, "Salt Meridian (2023)"));
        }
    }

    private KinorascopeDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<KinorascopeDbContext>()
            .UseSqlite(global::Kinorascope.Infrastructure.Persistence.DependencyInjection.BuildConnectionString(_databasePath))
            .UseSnakeCaseNamingConvention()
            .Options);
}
