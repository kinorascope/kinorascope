using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Jobs;
using Kinorascope.Application.Reports;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Catalog.Scanning;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>Dashboard statistics, exports and storage purges.</summary>
public sealed class ReportTests
{
    private static readonly LibraryId DivX = LibraryId.New();
    private static readonly LibraryId Hd = LibraryId.New();
    private readonly FakeClock _clock = new();
    private readonly DatasetExportTests.MemoryExportWriter _writer = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Distribution_buckets_scores_per_library()
    {
        IReadOnlyList<LibrarySummary> libraries = [Summary(DivX, "Movies DivX"), Summary(Hd, "Movies HD")];
        var facts = new[]
        {
            new QualityFact(DivX, QualityScore.From(2.4), SourceType.Telesync, true),
            new QualityFact(DivX, QualityScore.From(2.9), SourceType.Cam, true),
            new QualityFact(DivX, QualityScore.From(10.0), SourceType.BluRay, true),
            new QualityFact(DivX, null, null, false),
            new QualityFact(Hd, QualityScore.From(7.7), null, false),
        };

        var distributions = GetDashboardHandler.Distribute(libraries, facts);

        distributions[0].Buckets.ShouldBe([0, 0, 2, 0, 0, 0, 0, 0, 0, 1], "10.0 belongs to the last band");
        distributions[0].Unscored.ShouldBe(1);
        distributions[0].Scored.ShouldBe(3);
        distributions[1].Buckets[7].ShouldBe(1);
    }

    [Fact]
    public async Task Dashboard_combines_libraries_source_types_last_job_and_worst_seasons()
    {
        var catalog = new StubCatalog([Row("Fox & Fennel", verdict: UserVerdictKind.ToReplace)], [Summary(DivX, "Movies DivX")]);
        var reports = new StubReports
        {
            Facts = [new QualityFact(DivX, QualityScore.From(2.4), SourceType.Telesync, true), new QualityFact(DivX, QualityScore.From(5.4), SourceType.DvdRip, true),
                new QualityFact(DivX, QualityScore.From(5.5), SourceType.DvdRip, true)],
            Episodes = [new EpisodeScore(MediaItemId.New(), "Elmwood Lane", 1994, 2, QualityScore.From(3.1))],
        };
        var jobs = new FakeStore();

        var stats = await new GetDashboardHandler(catalog, reports, jobs).HandleAsync(Ct);

        stats.ToReplace.ShouldBe(1);
        stats.SourceTypes.ShouldBe([(SourceType.DvdRip, 2), (SourceType.Telesync, 1)]);
        stats.LastJob.ShouldBeNull();
        stats.WorstSeasons.ShouldHaveSingleItem().Season.ShouldBe(2);
    }

    [Fact]
    public async Task Replace_report_lists_the_three_sections_with_thumbnails_and_encoded_titles()
    {
        var catalog = new StubCatalog(
        [
            Row("Fox & Fennel <1>", verdict: UserVerdictKind.ToReplace, thumbnail: @"I:\f\thumbs\a.jpg"),
            Row("Bad One", verdict: UserVerdictKind.ConfirmedBad),
            Row("Ironclad Abbot", camSuspect: true),
            Row("Decided Suspect", camSuspect: true, verdict: UserVerdictKind.ConfirmedOk),
        ], []);

        var result = await new ExportReplaceReportHandler(catalog, _writer, _clock, NullLogger<ExportReplaceReportHandler>.Instance).HandleAsync(Ct);

        result.Rows.ShouldBe(3);
        var html = _writer.Files[ExportReplaceReportHandler.FileName];
        html.ShouldContain("Fox &amp; Fennel &lt;1&gt;");
        html.ShouldContain("Ironclad Abbot");
        html.ShouldNotContain("Decided Suspect", customMessage: "a user decision moves a suspect out of the unreviewed list");
        html.ShouldContain("<img src=\"thumbs/");
        _writer.Copies.ShouldHaveSingleItem().Source.ShouldBe(@"I:\f\thumbs\a.jpg");
    }

    [Fact]
    public async Task Catalogue_csv_has_a_header_and_one_line_per_row()
    {
        var catalog = new StubCatalog([Row("A, the movie"), Row("B")], []);

        var result = await new ExportCatalogCsvHandler(catalog, _writer, _clock, NullLogger<ExportCatalogCsvHandler>.Instance)
            .HandleAsync(new CatalogQuery(), Ct);

        result.Rows.ShouldBe(2);
        var lines = _writer.Lines(ExportCatalogCsvHandler.FileName);
        lines.Count.ShouldBe(3);
        lines[0].ShouldStartWith("library,title,year");
        lines[1].ShouldContain("\"A, the movie\"");
    }

    [Fact]
    public void User_facing_csv_uses_the_culture_separator_and_decimals()
    {
        var serbian = Kinorascope.Application.Analysis.Dataset.CsvFormat.ForCulture(new System.Globalization.CultureInfo("sr-Latn-RS"));
        Kinorascope.Application.Analysis.Dataset.Csv.Line(serbian, 5.4, "a;b", "plain").ShouldBe("5,4;\"a;b\";plain");
        Kinorascope.Application.Analysis.Dataset.Csv.Line(5.4, "a,b").ShouldBe("5.4,\"a,b\"");
    }

    [Fact]
    public async Task Series_rollup_csv_marks_the_worst_season()
    {
        var reports = new StubReports
        {
            Episodes =
            [
                new EpisodeScore(MediaItemId.New(), "Elmwood Lane", 1994, 1, QualityScore.From(6.0)),
                new EpisodeScore(MediaItemId.New(), "Elmwood Lane", 1994, 2, QualityScore.From(3.0)),
            ],
        };

        var result = await new ExportSeriesRollupHandler(reports, _writer, _clock, NullLogger<ExportSeriesRollupHandler>.Instance).HandleAsync(null, Ct);

        result.Rows.ShouldBe(2);
        var lines = _writer.Lines(ExportSeriesRollupHandler.FileName);
        lines[1].ShouldEndWith("false");
        lines[2].ShouldEndWith("true");
    }

    [Fact]
    public async Task Purges_delete_superseded_and_orphaned_frames_and_missing_items_only()
    {
        var store = new FakeStore();
        var frames = new FakeFrameStore { UsageBytes = 10_000, TrackFrames = true };
        var present = TestItem(ItemPresence.Present);
        var missing = TestItem(ItemPresence.Missing);
        store.Items.AddRange([present, missing]);
        var superseded = new AnalysisLocation(DivX, present.Id, QualityAnalysisId.New());
        var alreadyPurged = new AnalysisLocation(DivX, present.Id, QualityAnalysisId.New());
        var current = QualityAnalysisId.New();
        var orphan = QualityAnalysisId.New();
        var missingAnalysis = new AnalysisLocation(DivX, missing.Id, QualityAnalysisId.New());
        frames.StoredAnalyses.UnionWith([superseded.AnalysisId, current, orphan, missingAnalysis.AnalysisId]);
        frames.Folders.AddRange([(present.Id, superseded.AnalysisId), (present.Id, current), (present.Id, orphan), (missing.Id, missingAnalysis.AnalysisId)]);
        var reports = new StubReports
        {
            Superseded = [superseded, alreadyPurged],
            MissingAnalyses = [missingAnalysis],
            MissingItems = [Line(missing.Id)],
            AnalysisIds = [superseded.AnalysisId, alreadyPurged.AnalysisId, current, missingAnalysis.AnalysisId],
            Store = store,
        };
        var catalog = new StubCatalog([], [Summary(DivX, "Movies DivX")]);

        (await new GetStorageUsageHandler(catalog, reports, frames).HandleAsync(Ct)).Single().SupersededAnalyses.ShouldBe(1,
            "an analysis whose frames are already gone is not counted");

        var framesReport = await new PurgeSupersededFramesHandler(reports, catalog, frames, new FakePipelineGate(), NullLogger<PurgeSupersededFramesHandler>.Instance)
            .HandleAsync(Ct);
        framesReport.Analyses.ShouldBe(2, "one superseded analysis with frames + one folder no record points to");
        frames.DeletedAnalyses.ShouldBe([superseded.AnalysisId, orphan], ignoreOrder: true);
        store.Items.Count.ShouldBe(2, "purging frames keeps every item");
        (await new GetStorageUsageHandler(catalog, reports, frames).HandleAsync(Ct)).Single().SupersededAnalyses.ShouldBe(0);

        var itemsReport = await new PurgeMissingItemsHandler(reports, store, frames, new FakePipelineGate(), NullLogger<PurgeMissingItemsHandler>.Instance)
            .HandleAsync(new PurgeMissingItemsCommand([missing.Id]), Ct);
        itemsReport.Items.ShouldBe(1);
        itemsReport.Analyses.ShouldBe(1);
        store.Items.ShouldBe([present]);
        frames.DeletedItems.ShouldBe([missing.Id]);
    }

    [Fact]
    public async Task Removing_missing_items_removes_only_the_confirmed_items_that_are_still_missing()
    {
        // The user confirms a list; an item that went missing later, or one that came back, is never removed.
        var store = new FakeStore();
        var frames = new FakeFrameStore();
        var confirmed = TestItem(ItemPresence.Missing);
        var notInList = TestItem(ItemPresence.Missing);
        var foundAgain = TestItem(ItemPresence.Present);
        store.Items.AddRange([confirmed, notInList, foundAgain]);
        var reports = new StubReports { MissingItems = [Line(confirmed.Id), Line(notInList.Id)], Store = store };
        var handler = new PurgeMissingItemsHandler(reports, store, frames, new FakePipelineGate(), NullLogger<PurgeMissingItemsHandler>.Instance);

        var report = await handler.HandleAsync(new PurgeMissingItemsCommand([confirmed.Id, foundAgain.Id]), Ct);

        report.Items.ShouldBe(1);
        store.Items.ShouldBe([notInList, foundAgain], ignoreOrder: true);
        frames.DeletedItems.ShouldBe([confirmed.Id]);
        (await handler.HandleAsync(new PurgeMissingItemsCommand([]), Ct)).Items.ShouldBe(0, "an empty confirmation removes nothing");
        (await new ListMissingItemsHandler(reports).HandleAsync(Ct)).Select(l => l.ItemId).ShouldBe([notInList.Id], "the unconfirmed item stays listed");
    }

    [Fact]
    public async Task Purges_are_refused_while_another_process_runs_the_job_pipeline()
    {
        var reports = new StubReports();
        var catalog = new StubCatalog([], []);
        await Should.ThrowAsync<InvalidOperationException>(() =>
            new PurgeSupersededFramesHandler(reports, catalog, new FakeFrameStore(), new BusyGate(), NullLogger<PurgeSupersededFramesHandler>.Instance).HandleAsync(Ct));
        await Should.ThrowAsync<InvalidOperationException>(() =>
            new PurgeMissingItemsHandler(reports, new FakeStore(), new FakeFrameStore(), new BusyGate(), NullLogger<PurgeMissingItemsHandler>.Instance)
                .HandleAsync(new PurgeMissingItemsCommand([MediaItemId.New()]), Ct));
    }

    private static MediaItem TestItem(ItemPresence presence)
    {
        var candidate = LibraryLayoutInterpreter.Interpret(
            new LibraryListing([new ScannedFile($@"M{Guid.NewGuid():N} (2001)\M (2001).avi", 1, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc))], [], []),
            LibraryKind.Movies, ScanOptions.Default).Single();
        var item = MediaItem.Discover(DivX, candidate, new DateTime(2026, 10, 4, 12, 0, 0, DateTimeKind.Utc));
        if (presence == ItemPresence.Missing)
        {
            item.MarkMissing(new DateTime(2026, 10, 4, 12, 0, 0, DateTimeKind.Utc));
        }

        return item;
    }

    private static MissingItemLine Line(MediaItemId id) =>
        new(DivX, id, "Movies DivX", "M (2001)", @"D:\Movies DivX\M (2001)", null, null, null, new DateTime(2026, 10, 4, 12, 0, 0, DateTimeKind.Utc), null);

    private static LibrarySummary Summary(LibraryId id, string name) =>
        new(id, name, @"F:\x\", LibraryKind.Movies, ScoringProfile.StandardDefinition, true, AiMode.AllItems, "sonnet", 5, 10, 0, 5, 3, 1, 5.0, null);

    private static CatalogRow Row(string title, UserVerdictKind? verdict = null, bool camSuspect = false, string? thumbnail = null) => new()
    {
        Id = MediaItemId.New(),
        LibraryId = DivX,
        LibraryName = "Movies DivX",
        Kind = MediaItemKind.Movie,
        DisplayTitle = title,
        Title = title,
        UserVerdict = verdict,
        IsCamSuspect = camSuspect,
        FinalScore = QualityScore.From(2.5),
        Tier = QualityTier.Bad,
        ThumbnailPath = thumbnail,
        AbsoluteFolder = @"D:\Movies DivX\" + title,
    };

    private sealed class StubCatalog(IReadOnlyList<CatalogRow> rows, IReadOnlyList<LibrarySummary> libraries) : ICatalogReadModel
    {
        public Task<IReadOnlyList<LibrarySummary>> GetLibrarySummariesAsync(CancellationToken cancellationToken) => Task.FromResult(libraries);

        public Task<IReadOnlyList<CatalogRow>> QueryAsync(CatalogQuery query, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CatalogRow>>(rows
                .Where(r => query.UserVerdict is null || r.UserVerdict == query.UserVerdict)
                .Where(r => !query.CamSuspectsOnly || r.IsCamSuspect)
                .Where(r => !query.WithoutUserVerdict || r.UserVerdict is null)
                .ToList());

        public Task<IReadOnlyList<string>> GetCollectionNamesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<DuplicateCandidate>> GetDuplicateCandidatesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DuplicateCandidate>>([]);
    }

    private sealed class StubReports : IReportReadModel
    {
        public IReadOnlyList<QualityFact> Facts { get; init; } = [];

        public IReadOnlyList<EpisodeScore> Episodes { get; init; } = [];

        public IReadOnlyList<AnalysisLocation> Superseded { get; init; } = [];

        public IReadOnlyList<AnalysisLocation> MissingAnalyses { get; init; } = [];

        public IReadOnlyList<MissingItemLine> MissingItems { get; init; } = [];

        public HashSet<QualityAnalysisId> AnalysisIds { get; init; } = [];

        public FakeStore? Store { get; init; }

        public Task<IReadOnlyList<QualityFact>> GetQualityFactsAsync(CancellationToken cancellationToken) => Task.FromResult(Facts);

        public Task<IReadOnlyList<EpisodeScore>> GetEpisodeScoresAsync(LibraryId? libraryId, CancellationToken cancellationToken) => Task.FromResult(Episodes);

        public Task<IReadOnlyList<AnalysisLocation>> GetSupersededAnalysesAsync(CancellationToken cancellationToken) => Task.FromResult(Superseded);

        public Task<IReadOnlyList<AnalysisLocation>> GetMissingItemAnalysesAsync(CancellationToken cancellationToken) => Task.FromResult(MissingAnalyses);

        public Task<IReadOnlyList<MissingItemLine>> GetMissingItemsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<MissingItemLine>>(MissingItems
                .Where(l => Store is null || Store.Items.Any(i => i.Id == l.ItemId && i.Presence == ItemPresence.Missing))
                .ToList());

        public Task<IReadOnlySet<QualityAnalysisId>> GetAnalysisIdsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<QualityAnalysisId>>(AnalysisIds);

        public Task<IReadOnlySet<MediaItemId>> GetExistingItemIdsAsync(IReadOnlyCollection<MediaItemId> itemIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<MediaItemId>>((Store?.Items ?? []).Select(i => i.Id).Where(itemIds.Contains).ToHashSet());
    }

    private sealed class BusyGate : IJobPipelineGate
    {
        public Task<IDisposable?> TryHoldExclusiveAsync(CancellationToken cancellationToken) => Task.FromResult<IDisposable?>(null);

        public Task<IDisposable?> SuspendAndHoldExclusiveAsync(CancellationToken cancellationToken) => Task.FromResult<IDisposable?>(null);

        public Task<IDisposable> SuspendForTranscodeAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
