using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Collection;
using Kinorascope.Application.Health;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Health;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>TMDB data no older than six months: the background refresh, the removal of what expired, the gate with the checks and the run.</summary>
public sealed class TmdbDataAgeHandlerTests
{
    private static readonly DateTime First = new(2026, 4, 1, 10, 0, 0, DateTimeKind.Utc);
    private static readonly LibraryId Series = LibraryId.New();
    private readonly FakeClock _clock = new() { UtcNow = First };
    private readonly TmdbCheckGate _gate = new();
    private readonly FakeSettings _settings = new();
    private readonly CollectionHandlerTests.FakeSeriesSource _shows = new();
    private readonly CollectionHandlerTests.FakeOwnedEpisodes _owned = new();
    private readonly CollectionHandlerTests.FakeTrackedShows _tracked = new();
    private readonly FakeStore _store = new();
    private readonly FilmSeriesHandlerTests.FakeFilmSource _films = new();
    private readonly FilmSeriesHandlerTests.FakeFilms _trackedFilms = new();
    private readonly FilmSeriesHandlerTests.FakeCollections _collections = new();
    private readonly FakeCatalog _catalog;

    public TmdbDataAgeHandlerTests()
    {
        _catalog = new FakeCatalog(_store);
        _owned.Add(Key("Vael", 2022), [new OwnedEpisode(1, 1, 1, 2700), new OwnedEpisode(1, 2, 2, 2700)]);
        _owned.Add(Key("Quillon", 2002), [new OwnedEpisode(1, 1, 1, 2700)]);
        _owned.Add(Key("Ashgrove", 2004), [new OwnedEpisode(1, 1, 1, 2700)]);
        _shows.Hits["Vael"] = [new ShowSearchHit(1, "Vael", null, new DateOnly(2022, 2, 20))];
        _shows.Hits["Quillon"] = [new ShowSearchHit(5, "Quillon", null, new DateOnly(2002, 7, 12))];
        _shows.Hits["Ashgrove"] = [new ShowSearchHit(123, "Ashgrove", null, new DateOnly(2004, 9, 22))];
        _shows.Shows[1] = Reference(1, "Vael", 2);
        _shows.Shows[5] = Reference(5, "Quillon", 1);
        _shows.Shows[123] = Reference(123, "Ashgrove", 1);

        _catalog.Duplicates.AddRange([Film("Kestrel Point", 1988), Film("Kestrel Point 2", 1990), Film("Wolvenmoor", 2008)]);
        _films.Hits["Kestrel Point|1988"] = [new FilmSearchHit(640101, "Kestrel Point", null, new DateOnly(1988, 7, 15))];
        _films.Hits["Kestrel Point 2|1990"] = [new FilmSearchHit(640102, "Kestrel Point 2", null, new DateOnly(1990, 7, 3))];
        _films.Hits["Wolvenmoor|2008"] = [new FilmSearchHit(731008, "Wolvenmoor", null, new DateOnly(2008, 6, 19))];
        _films.Films[640101] = new FilmReference(640101, "Kestrel Point", new DateOnly(1988, 7, 15), 640100, "Kestrel Point Collection", 132);
        _films.Films[640102] = new FilmReference(640102, "Kestrel Point 2", new DateOnly(1990, 7, 3), 640100, "Kestrel Point Collection", 124);
        _films.Films[731008] = new FilmReference(731008, "Wolvenmoor", new DateOnly(2008, 6, 19), null, null, 110);
        _films.Collections[640100] = new CollectionReference(640100, "Kestrel Point Collection",
        [
            new CollectionPart(640101, "Kestrel Point", new DateOnly(1988, 7, 15)),
            new CollectionPart(640102, "Kestrel Point 2", new DateOnly(1990, 7, 3)),
            new CollectionPart(640103, "Kestrel Point: Last Light", new DateOnly(1995, 5, 19)),
        ]);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ShowKey Key(string title, int year) => new(Series, title, year);

    private static ShowReference Reference(int id, string name, int episodes) =>
        new(id, name, $"tt{id:0000000}", ShowStatus.Ended, new DateOnly(2002, 1, 1), new DateOnly(2006, 1, 1), null,
            [.. Enumerable.Range(1, episodes).Select(e => new ReferenceEpisode(1, e, new DateOnly(2002, 1, e), 45, $"Episode {e}"))]);

    private static DuplicateCandidate Film(string title, int year) =>
        new(MediaItemId.New(), "Movies HD", MediaItemKind.Movie, title, year, null, null, null, null, $@"D:\Movies HD\{title} ({year})",
            [$@"D:\Movies HD\{title} ({year})\{title} ({year}).mkv"], 1_000_000_000, 1920, 1080, "1080p", "h264", null, null, null);

    private MetadataSources Sources() => TestServices.Sources(_shows, _films, _settings);

    private CheckSeriesHandler CheckSeries() => new(Sources(), _owned, _tracked, _tracked, _clock, _gate, NullLogger<CheckSeriesHandler>.Instance);

    private RefreshShowTmdbDataHandler RefreshShows() => new(Sources(), _owned, _tracked, _tracked, _clock, NullLogger<RefreshShowTmdbDataHandler>.Instance);

    private CheckFilmSeriesHandler CheckFilms() =>
        new(Sources(), new NoServer(), _catalog, _trackedFilms, _collections, _store, _clock, _gate, NullLogger<CheckFilmSeriesHandler>.Instance);

    private RefreshFilmTmdbDataHandler RefreshFilms() => new(Sources(), _catalog, _trackedFilms, _collections, _store, _clock, NullLogger<RefreshFilmTmdbDataHandler>.Instance);

    private RemoveExpiredTmdbDataHandler Remove() => new(_tracked, _trackedFilms, _collections, _store, _clock, NullLogger<RemoveExpiredTmdbDataHandler>.Instance);

    private GetSeriesCompletenessHandler SeriesPage() => new(_owned, _tracked, Sources(), _clock);

    private GetFilmSeriesHandler FilmsPage() => new(_catalog, _trackedFilms, _collections, Sources(), _clock);

    private TrackedShow Show(string title) => _tracked.Items.Single(show => show.ShowTitle == title);

    private TrackedFilm FilmNamed(string title) => _trackedFilms.Records.Single(film => film.Title == title);

    [Fact]
    public async Task Only_data_six_months_old_is_read_again_the_oldest_first_and_nothing_else_is_called()
    {
        (await CheckSeries().HandleAsync(new CheckSeriesCommand(), null, Ct)).IsSuccess.ShouldBeTrue();
        _clock.UtcNow = First.AddMonths(3);
        (await CheckSeries().HandleAsync(new CheckSeriesCommand(OnlyShow: Key("Quillon", 2002)), null, Ct)).IsSuccess.ShouldBeTrue();
        _shows.ShowCalls.Clear();
        _shows.SearchCalls = 0;

        _clock.UtcNow = TmdbDataAgePolicy.RefreshDueAtUtc(First).AddHours(1);
        var report = await RefreshShows().HandleAsync(Ct);

        report.ShouldBe(new TmdbRefreshReport(Due: 2, Refreshed: 2, Failed: 0));
        _shows.ShowCalls.ShouldBe([123, 1], ignoreOrder: true);
        _shows.SearchCalls.ShouldBe(0, "a linked show is read by its id");
        Show("Vael").CheckedAtUtc.ShouldBe(_clock.UtcNow);
        Show("Quillon").CheckedAtUtc.ShouldBe(First.AddMonths(3), "three months old: fresh");

        _shows.ShowCalls.Clear();
        (await RefreshShows().HandleAsync(Ct)).ShouldBe(TmdbRefreshReport.Nothing);
        _shows.ShowCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Without_a_key_nothing_is_read_and_fourteen_days_later_only_the_tmdb_data_goes_and_the_show_reads_as_needing_a_check()
    {
        await CheckSeries().HandleAsync(new CheckSeriesCommand(), null, Ct);
        var ignore = new SetSeriesIgnoreHandler(_tracked, _tracked, _clock, NullLogger<SetSeriesIgnoreHandler>.Instance);
        await ignore.HandleAsync(new SetSeriesIgnoreCommand(Key("Vael", 2022), Ignore: true, Season: 1, Episode: 2, Note: "not wanted"), Ct);
        _shows.Configured = false;
        _shows.ShowCalls.Clear();

        _clock.UtcNow = TmdbDataAgePolicy.RefreshDueAtUtc(First).AddDays(13);
        (await RefreshShows().HandleAsync(Ct)).Stop.ShouldBe(TmdbRefreshStop.NoKey);
        _shows.ShowCalls.ShouldBeEmpty();
        (await Remove().HandleAsync(TmdbLane.Series, Ct)).ShouldBe(0, "still within the fourteen days");

        _clock.UtcNow = TmdbDataAgePolicy.RefreshDueAtUtc(First).AddDays(14);
        (await Remove().HandleAsync(TmdbLane.Series, Ct)).ShouldBe(3);
        (await Remove().HandleAsync(TmdbLane.Series, Ct)).ShouldBe(0, "idempotent");

        var vael = Show("Vael");
        (vael.ExternalId, vael.MatchState, vael.Episodes.Count, vael.ExternalName, vael.ImdbId).ShouldBe(((int?)1, ShowMatchState.Matched, 0, (string?)null, (string?)null));
        vael.Ignores.ShouldHaveSingleItem().Episode.ShouldBe(2);
        var page = await SeriesPage().HandleAsync(Ct);
        page.Summary.ToCheckAgain.ShouldBe(3);
        var row = page.Shows.Single(r => r.Key.ShowTitle == "Vael");
        (row.NeedsNewCheck, row.HasReference, row.Gaps.IsLocalOnly).ShouldBe((true, false, true));

        // With a key again, Check series reads the removed shows at once.
        _shows.Configured = true;
        (await CheckSeries().HandleAsync(new CheckSeriesCommand(), null, Ct)).Value.Updated.ShouldBe(3);
        (await SeriesPage().HandleAsync(Ct)).Summary.ToCheckAgain.ShouldBe(0);
    }

    [Fact]
    public async Task With_tmdb_turned_off_nothing_is_read_and_its_data_is_still_removed_when_due()
    {
        await CheckSeries().HandleAsync(new CheckSeriesCommand(), null, Ct);
        _settings.Current.Services.Off.Add("tmdb");
        _shows.ShowCalls.Clear();
        _shows.SearchCalls = 0;

        _clock.UtcNow = TmdbDataAgePolicy.RefreshDueAtUtc(First).AddHours(1);
        (await RefreshShows().HandleAsync(Ct)).Stop.ShouldBe(TmdbRefreshStop.TurnedOff);
        _shows.ShowCalls.ShouldBeEmpty();
        _shows.SearchCalls.ShouldBe(0);

        _clock.UtcNow = TmdbDataAgePolicy.RefreshDueAtUtc(First).AddDays(14);
        (await Remove().HandleAsync(TmdbLane.Series, Ct)).ShouldBeGreaterThan(0, "TMDB's terms: no data older than six months, on or off");
        Show("Vael").LinkAt(ServiceId.Tmdb)!.HoldsData.ShouldBeFalse();
    }

    [Fact]
    public async Task A_show_gone_from_tmdb_is_tried_every_run_for_fourteen_days_and_keeps_its_data_until_then()
    {
        await CheckSeries().HandleAsync(new CheckSeriesCommand(), null, Ct);
        _shows.Failures[1] = new MetadataSourceException(MetadataFailureKind.NotFound, "TMDB has no entry for tv/1 (HTTP 404).");

        _clock.UtcNow = TmdbDataAgePolicy.RefreshDueAtUtc(First).AddDays(1);
        var report = await RefreshShows().HandleAsync(Ct);

        report.ShouldBe(new TmdbRefreshReport(Due: 3, Refreshed: 2, Failed: 1));
        Show("Vael").LastError.ShouldBe("TMDB has no entry for tv/1 (HTTP 404).");
        Show("Vael").Episodes.Count.ShouldBe(2, "kept until the grace ends");
        (await Remove().HandleAsync(TmdbLane.Series, Ct)).ShouldBe(0);

        _clock.UtcNow = TmdbDataAgePolicy.RefreshDueAtUtc(First).AddDays(14);
        (await RefreshShows().HandleAsync(Ct)).Failed.ShouldBe(1, "tried again");
        (await Remove().HandleAsync(TmdbLane.Series, Ct)).ShouldBe(1, "only the show that could not be refreshed");
        (Show("Vael").Episodes.Count, Show("Vael").LastError).ShouldBe((0, "TMDB has no entry for tv/1 (HTTP 404)."));
        Show("Quillon").Episodes.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_rejected_key_or_tmdb_out_of_reach_ends_the_run_early()
    {
        await CheckSeries().HandleAsync(new CheckSeriesCommand(), null, Ct);
        _clock.UtcNow = First.AddMonths(7);
        foreach (var id in new[] { 1, 5, 123 })
        {
            _shows.Failures[id] = new MetadataSourceException(MetadataFailureKind.Unavailable, "timeout");
        }

        (await RefreshShows().HandleAsync(Ct)).ShouldBe(new TmdbRefreshReport(Due: 3, Refreshed: 0, Failed: 3, TmdbRefreshStop.Unreachable));

        _shows.Failures[5] = new MetadataSourceException(MetadataFailureKind.Unauthorized, "Invalid API key");
        _shows.Failures.Remove(1);
        _shows.Failures.Remove(123);
        _shows.ShowCalls.Clear();
        var report = await RefreshShows().HandleAsync(Ct);
        report.Stop.ShouldBe(TmdbRefreshStop.KeyRejected);
        _shows.ShowCalls.Count.ShouldBeLessThan(3, "the rest is left after a rejected key");
    }

    [Fact]
    public async Task A_show_waiting_for_the_users_confirmation_is_searched_again_and_the_users_choice_is_never_touched()
    {
        _shows.Hits["Ashgrove"] = [new ShowSearchHit(123, "Ashgrove", null, new DateOnly(2004, 9, 22)), new ShowSearchHit(124, "Ashgrove", null, new DateOnly(2004, 3, 1))];
        await CheckSeries().HandleAsync(new CheckSeriesCommand(), null, Ct);
        Show("Ashgrove").MatchState.ShouldBe(ShowMatchState.NeedsConfirmation);
        var decide = new DecideShowMatchHandler(Sources(), _tracked, _tracked, _clock, _gate, NullLogger<DecideShowMatchHandler>.Instance);
        (await decide.HandleAsync(new DecideShowMatchCommand(Key("Quillon", 2002), ShowMatchChoice.NotListed), Ct)).IsSuccess.ShouldBeTrue();

        _shows.Hits["Ashgrove"] = [new ShowSearchHit(123, "Ashgrove", null, new DateOnly(2004, 9, 22))];
        _clock.UtcNow = TmdbDataAgePolicy.RefreshDueAtUtc(First).AddDays(2);
        await RefreshShows().HandleAsync(Ct);

        (Show("Ashgrove").MatchState, Show("Ashgrove").Episodes.Count).ShouldBe((ShowMatchState.Matched, 1));
        Show("Quillon").MatchState.ShouldBe(ShowMatchState.NotListed);
        (await Remove().HandleAsync(TmdbLane.Series, Ct)).ShouldBe(0);
    }

    [Fact]
    public async Task Films_and_their_series_are_read_again_and_a_film_that_cannot_be_loses_only_its_tmdb_data()
    {
        (await CheckFilms().HandleAsync(new CheckFilmSeriesCommand(), null, Ct)).IsSuccess.ShouldBeTrue();
        _collections.Records.ShouldHaveSingleItem().Parts.Count.ShouldBe(3);
        _films.Films.Remove(640102); // gone from TMDB
        _films.Calls.Clear();

        _clock.UtcNow = TmdbDataAgePolicy.RefreshDueAtUtc(First).AddDays(1);
        var report = await RefreshFilms().HandleAsync(Ct);

        report.ShouldBe(new TmdbRefreshReport(Due: 4, Refreshed: 3, Failed: 1));
        _films.Calls.ShouldBe(["movie/640101", "movie/640102", "movie/731008", "collection/640100"], ignoreOrder: true);
        _films.Calls.Last().ShouldBe("collection/640100", "the series after its films");
        FilmNamed("Kestrel Point 2").LastError.ShouldNotBeNull();

        _clock.UtcNow = TmdbDataAgePolicy.RefreshDueAtUtc(First).AddDays(14);
        await RefreshFilms().HandleAsync(Ct);
        (await Remove().HandleAsync(TmdbLane.Films, Ct)).ShouldBe(1);
        var gone = FilmNamed("Kestrel Point 2");
        (gone.ExternalId, gone.CollectionId, gone.MatchState, gone.RuntimeMinutes, gone.ExternalTitle, gone.CollectionName)
            .ShouldBe(((int?)640102, (int?)640100, ShowMatchState.Matched, (int?)null, (string?)null, (string?)null));
        FilmNamed("Kestrel Point").RuntimeMinutes.ShouldBe(132);
        var page = await FilmsPage().HandleAsync(Ct);
        (page.Summary.FilmsToCheckAgain, page.Summary.SeriesToCheckAgain).ShouldBe((1, 0));
        page.Series.ShouldHaveSingleItem().Parts.Single(part => part.Part.Id == "640102").State.ShouldBe(FilmPartState.Owned, "the link (its TMDB id) is kept");
    }

    [Fact]
    public async Task Without_a_key_the_films_and_series_lose_their_tmdb_data_but_the_users_ignores_stay()
    {
        await CheckFilms().HandleAsync(new CheckFilmSeriesCommand(), null, Ct);
        var ignore = new SetFilmSeriesIgnoreHandler(_collections, _store, NullLogger<SetFilmSeriesIgnoreHandler>.Instance);
        (await ignore.HandleAsync(new SetFilmSeriesIgnoreCommand(ServiceId.Tmdb, "640100", Ignore: true, PartId: "640103"), Ct)).IsSuccess.ShouldBeTrue();
        _films.Configured = false;
        _films.Calls.Clear();

        _clock.UtcNow = TmdbDataAgePolicy.RefreshDueAtUtc(First).AddDays(14);
        (await RefreshFilms().HandleAsync(Ct)).Stop.ShouldBe(TmdbRefreshStop.NoKey);
        (await Remove().HandleAsync(TmdbLane.Films, Ct)).ShouldBe(4, "three films and their series");
        _films.Calls.ShouldBeEmpty();

        var collection = _collections.Records.Single();
        (collection.ExternalId, collection.Parts.Count, collection.IgnoredParts.Single()).ShouldBe(("640100", 0, "640103"));
        var page = await FilmsPage().HandleAsync(Ct);
        page.Series.ShouldBeEmpty();
        (page.Summary.FilmsToCheckAgain, page.Summary.SeriesToCheckAgain, page.Summary.Matched).ShouldBe((3, 1, 3));

        // The next Check films reads them again, the series with it.
        _films.Configured = true;
        await CheckFilms().HandleAsync(new CheckFilmSeriesCommand(), null, Ct);
        page = await FilmsPage().HandleAsync(Ct);
        (page.Summary.FilmsToCheckAgain, page.Summary.SeriesToCheckAgain).ShouldBe((0, 0));
        page.Series.ShouldHaveSingleItem().Parts.Single(part => part.Part.Id == "640103").State.ShouldBe(FilmPartState.Ignored);
    }

    [Fact]
    public async Task A_check_of_the_page_makes_the_background_give_way_and_a_running_check_keeps_it_out()
    {
        using (var lease = _gate.TryEnterBackground(TmdbLane.Series, Ct).ShouldNotBeNull())
        {
            _gate.TryEnterBackground(TmdbLane.Series, Ct).ShouldBeNull("one holder at a time");
            _gate.TryEnterBackground(TmdbLane.Films, Ct).ShouldNotBeNull().Dispose();

            var check = _gate.EnterCheckAsync(TmdbLane.Series, Ct);
            lease.Token.IsCancellationRequested.ShouldBeTrue("the background is told to stop");
            check.IsCompleted.ShouldBeFalse("the check waits until the background let go");
            lease.Dispose();
            using var held = await check;
            _gate.IsCheckRunning(TmdbLane.Series).ShouldBeTrue();
            _gate.TryEnterBackground(TmdbLane.Series, Ct).ShouldBeNull("never while a check of the page runs");
        }

        _gate.IsCheckRunning(TmdbLane.Series).ShouldBeFalse();
        var background = _gate.TryEnterBackground(TmdbLane.Series, Ct).ShouldNotBeNull();
        var pause = _gate.PauseBackgroundAsync(TmdbLane.Series, Ct);
        background.Token.IsCancellationRequested.ShouldBeTrue();
        pause.IsCompleted.ShouldBeFalse();
        background.Dispose();
        await pause;
        await _gate.PauseBackgroundAsync(TmdbLane.Series, Ct); // nothing to stop
    }

    [Fact]
    public async Task The_run_keeps_both_pages_and_leaves_a_page_whose_check_runs_for_later()
    {
        await CheckSeries().HandleAsync(new CheckSeriesCommand(), null, Ct);
        await CheckFilms().HandleAsync(new CheckFilmSeriesCommand(), null, Ct);
        _films.Films.Remove(731008);
        await using var provider = Services();
        var runner = provider.GetRequiredService<TmdbDataAgeRunner>();

        _clock.UtcNow = TmdbDataAgePolicy.RefreshDueAtUtc(First).AddDays(14);
        TmdbAgeRunReport report;
        using (await _gate.EnterCheckAsync(TmdbLane.Films, Ct))
        {
            report = await runner.RunOnceAsync(Ct);
        }

        (report.Series.Outcome, report.Series.Refresh!.Refreshed, report.Films.Outcome, report.Complete, report.Changed)
            .ShouldBe((TmdbLaneOutcome.Done, 3, TmdbLaneOutcome.Busy, false, true));

        report = await runner.RunOnceAsync(Ct);
        (report.Films.Outcome, report.Films.Refresh!.Refreshed, report.Films.Refresh.Failed, report.Films.Removed, report.Complete)
            .ShouldBe((TmdbLaneOutcome.Done, 3, 1, 1, true));
        FilmNamed("Wolvenmoor").TmdbDataRemovedAtUtc.ShouldBe(_clock.UtcNow);
    }

    [Fact]
    public async Task A_length_finding_follows_tmdbs_runtime_and_goes_when_the_films_data_is_removed()
    {
        await CheckFilms().HandleAsync(new CheckFilmSeriesCommand(), null, Ct);
        var files = new HealthFiles();
        var records = new HealthRecords();
        var kestrel = FileOf("Kestrel Point", 1988);
        var wolvenmoor = FileOf("Wolvenmoor", 2008);
        files.Files.AddRange([kestrel, wolvenmoor]);
        records.Records.AddRange([Record(kestrel, 90, 132), Record(wolvenmoor, 61, 110)]);
        var sync = new SyncHealthRuntimesHandler(files, records, _trackedFilms, _tracked, TestServices.Registry(_settings), records, NullLogger<SyncHealthRuntimesHandler>.Instance);

        (await sync.HandleAsync(Ct)).ShouldBe(0, "the runtimes did not change");

        _films.Films[640101] = _films.Films[640101] with { RuntimeMinutes = 95 }; // TMDB corrected it
        _films.Films.Remove(731008);
        _clock.UtcNow = TmdbDataAgePolicy.RefreshDueAtUtc(First).AddDays(14);
        await RefreshFilms().HandleAsync(Ct);
        await Remove().HandleAsync(TmdbLane.Films, Ct);

        (await sync.HandleAsync(Ct)).ShouldBe(2);
        records.Records[0].Findings.ShouldBeEmpty("90 minutes is within 10 % of 95");
        records.Records[1].Findings.ShouldBeEmpty("TMDB's runtime went with the film's TMDB data");
        (await sync.HandleAsync(Ct)).ShouldBe(0);
    }

    private static HealthFile FileOf(string title, int year) =>
        new(MediaFileId.New(), MediaItemId.New(), LibraryId.New(), "Movies HD", MediaItemKind.Movie, $"{title} ({year})", title, year, null, null, null,
            $@"D:\Movies HD\{title} ({year})\{title} ({year}).mkv", $"{title} ({year}).mkv", 700_000_000, First, "h264");

    private static FileHealthRecord Record(HealthFile file, double minutes, double expected)
    {
        var record = FileHealthRecord.Start(file.FileId, file.ItemId);
        record.Record([new HealthFinding(HealthFindingKind.LengthDiffers, HealthSeverity.Warning, Value: minutes, Expected: expected)], file.SizeBytes, file.LastWriteUtc,
            HealthCheckLevel.Quick, First);
        return record;
    }

    private ServiceProvider Services()
    {
        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IClock>(_clock);
        services.AddSingleton(_gate);
        services.AddSingleton<ISeriesMetadataSource>(_shows);
        services.AddSingleton<IOwnedEpisodeReadModel>(_owned);
        services.AddSingleton<ITrackedShowRepository>(_tracked);
        services.AddSingleton<IFilmMetadataSource>(_films);
        services.AddSingleton(TestServices.Registry(_settings));
        services.AddSingleton<MetadataSources>();
        services.AddSingleton<ICatalogReadModel>(_catalog);
        services.AddSingleton<ITrackedFilmRepository>(_trackedFilms);
        services.AddSingleton<IFilmCollectionRepository>(_collections);
        services.AddSingleton<IUnitOfWork>(_store);
        services.AddSingleton<IHealthFileReadModel>(new HealthFiles());
        services.AddSingleton<IFileHealthRepository>(new HealthRecords());
        services.AddSingleton<TmdbDataAgeRunner>();
        services.AddScoped<RefreshShowTmdbDataHandler>();
        services.AddScoped<RefreshFilmTmdbDataHandler>();
        services.AddScoped<RemoveExpiredTmdbDataHandler>();
        services.AddScoped<SyncHealthRuntimesHandler>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private sealed class NoServer : IMediaServerLibrary
    {
        public string Name => "Plex";

        public Task<MediaServerRead> ReadFilmsAsync(CancellationToken cancellationToken) => Task.FromResult(new MediaServerRead(MediaServerReadStatus.Off, null, []));

        public Task<MediaServerRead> ReadFilmsAsync(string? databasePath, CancellationToken cancellationToken) => ReadFilmsAsync(cancellationToken);
    }

    private sealed class HealthFiles : IHealthFileReadModel
    {
        public List<HealthFile> Files { get; } = [];

        public Task<IReadOnlyList<HealthFile>> GetFilesAsync(CancellationToken cancellationToken, MediaItemId? item = null) =>
            Task.FromResult<IReadOnlyList<HealthFile>>([.. Files.Where(file => item is null || file.ItemId == item)]);
    }

    private sealed class HealthRecords : IFileHealthRepository, IUnitOfWork
    {
        public List<FileHealthRecord> Records { get; } = [];

        public Task<IReadOnlyList<FileHealthRecord>> GetAllAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<FileHealthRecord>>([.. Records]);

        public void Add(FileHealthRecord record) => Records.Add(record);

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken) => Task.FromResult(0);

        public void ClearTracking()
        {
        }
    }
}
