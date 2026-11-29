using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Collection;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>Film series gaps over a fake TMDB and in-memory repositories.</summary>
public sealed class FilmSeriesHandlerTests
{
    private readonly FakeStore _store = new();
    private readonly FakeClock _clock = new() { UtcNow = new DateTime(2026, 10, 19, 12, 0, 0, DateTimeKind.Utc) };
    private readonly FakeFilms _films = new();
    private readonly FakeCollections _collections = new();
    private readonly FakeFilmSource _source = new();
    private readonly FakeMediaServer _server = new();
    private readonly TmdbCheckGate _gate = new();
    private readonly FakeSettings _settings = new();
    private readonly FakeCatalog _catalog;

    public FilmSeriesHandlerTests()
    {
        _catalog = new FakeCatalog(_store);
        _catalog.Duplicates.AddRange(
        [
            Film("Movies DivX", "Kestrel Point", 1988),
            Film("Movies HD", "Kestrel Point", 1988), // the same film in both libraries: one film key
            Film("Movies HD", "Kestrel Point 2", 1990),
            Film("Movies DivX", "Wolvenmoor", 2008),
            Film("Movies DivX", "The Ninth Bell", 2013),
            Film("Movies DivX", "Unknown Film", 2001),
        ]);
        _source.Hits["Kestrel Point|1988"] = [Hit(640101, "Kestrel Point", 1988)];
        _source.Hits["Kestrel Point 2|1990"] = [Hit(640102, "Kestrel Point 2", 1990)];
        _source.Hits["Wolvenmoor|2008"] = [Hit(731008, "Wolvenmoor", 2008), Hit(731009, "Wolvenmoor", 2009)];
        _source.Hits["The Ninth Bell|2013"] = [Hit(752011, "The Ninth Bell", 2013), Hit(752012, "The Ninth Bell", 2013)];
        _source.Films[640101] = new FilmReference(640101, "Kestrel Point", new DateOnly(1988, 7, 15), 640100, "Kestrel Point Collection");
        _source.Films[640102] = new FilmReference(640102, "Kestrel Point 2", new DateOnly(1990, 7, 3), 640100, "Kestrel Point Collection");
        _source.Films[731008] = new FilmReference(731008, "Wolvenmoor", new DateOnly(2008, 6, 19), null, null);
        _source.Films[752011] = new FilmReference(752011, "The Ninth Bell", new DateOnly(2013, 3, 14), null, null);
        _source.Collections[640100] = new CollectionReference(640100, "Kestrel Point Collection",
        [
            new CollectionPart(640101, "Kestrel Point", new DateOnly(1988, 7, 15)),
            new CollectionPart(640102, "Kestrel Point 2", new DateOnly(1990, 7, 3)),
            new CollectionPart(640103, "Kestrel Point: Last Light", new DateOnly(1995, 5, 19)),
            new CollectionPart(999999, "Kestrel Point 6", null),
        ]);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DuplicateCandidate Film(string library, string title, int year) =>
        new(MediaItemId.New(), library, MediaItemKind.Movie, title, year, null, null, null, null, Folder(library, title, year), [File(library, title, year)],
            1_000_000_000, 1920, 1080, "1080p", "h264", null, null, null);

    private static string Folder(string library, string title, int year) => $@"F:\{library}\{title} ({year})";

    private static string File(string library, string title, int year) => $@"{Folder(library, title, year)}\{title} ({year}).mkv";

    private static MediaServerFilm Plex(string library, string title, int year, int? tmdb, string? imdb = null) =>
        new(File(library, title, year).ToUpperInvariant(), tmdb, imdb, title, year);

    private static FilmSearchHit Hit(int id, string title, int year) => new(id, title, title, new DateOnly(year, 6, 1));

    private CheckFilmSeriesHandler Check() =>
        new(Sources(), _server, _catalog, _films, _collections, _store, _clock, _gate, NullLogger<CheckFilmSeriesHandler>.Instance);

    private DecideFilmMatchHandler Decide() => new(Sources(), _films, _collections, _store, _clock, _gate, NullLogger<DecideFilmMatchHandler>.Instance);

    private GetFilmSeriesHandler Overview() => new(_catalog, _films, _collections, Sources(), _clock);

    private CheckFilmRuntimesHandler Runtimes(FakeCrosswalk wikidata) =>
        new([wikidata], TestServices.Registry(_settings), _server, _catalog, _films, _store, _clock, NullLogger<CheckFilmRuntimesHandler>.Instance);

    [Fact]
    public async Task The_films_running_times_come_from_wikidata_by_plexs_ids_and_only_ids_are_sent()
    {
        _settings.Current.Metadata.UsePlexIds = true;
        _settings.Current.Services.Off.Add("tmdb");
        _server.Read = new MediaServerRead(MediaServerReadStatus.Read, "x.db",
            [Plex("Movies DivX", "Kestrel Point", 1988, 640101), Plex("Movies HD", "Kestrel Point 2", 1990, null, "tt7700002"), Plex("Movies DivX", "Wolvenmoor", 2008, 731008)]);
        var wikidata = new FakeCrosswalk();
        wikidata.Answers["kestrel point|1988"] = new FilmCrosswalkAnswer("kestrel point|1988", "Q900001", 98);
        wikidata.Answers["kestrel point 2|1990"] = new FilmCrosswalkAnswer("kestrel point 2|1990", "Q900002", null);

        var report = await Runtimes(wikidata).HandleAsync(checkAll: false, Ct);

        report.ShouldBe(new FilmRuntimeReport(Films: 5, Asked: 3, Found: 2, WithRuntime: 1));
        wikidata.Asked.Select(ids => (ids.TmdbId, ids.ImdbId)).ShouldBe([(640101, (string?)null), (null, "tt7700002"), (731008, null)], ignoreOrder: true);
        var kestrel = _films.Records.Single(f => f.FilmKey == "kestrel point|1988");
        kestrel.LinkAt(ServiceId.Wikidata)!.RuntimeMinutes.ShouldBe(98);
        kestrel.LinkAt(ServiceId.Wikidata)!.Source.ShouldBe(LinkSource.Crosswalk);
        _films.Records.Single(f => f.FilmKey == "wolvenmoor|2008").LinkAt(ServiceId.Wikidata)!.State.ShouldBe(ShowMatchState.NotFound);

        wikidata.Asked.Clear();
        (await Runtimes(wikidata).HandleAsync(checkAll: false, Ct)).Asked.ShouldBe(0, "found and missed films wait for their time");
        _clock.UtcNow = _clock.UtcNow.AddDays(CheckFilmRuntimesHandler.RetryMissDays);
        (await Runtimes(wikidata).HandleAsync(checkAll: false, Ct)).Asked.ShouldBe(2, "the miss and the film without a runtime are asked again after 30 days");
    }

    [Fact]
    public async Task A_film_an_earlier_service_has_a_runtime_of_is_not_asked_and_wikidata_turned_off_asks_nothing()
    {
        _settings.Current.Metadata.UsePlexIds = true;
        _server.Read = new MediaServerRead(MediaServerReadStatus.Read, "x.db", [Plex("Movies DivX", "Wolvenmoor", 2008, 731008)]);
        _source.Films[731008] = new FilmReference(731008, "Wolvenmoor", new DateOnly(2008, 6, 19), null, null, 104);
        await Check().HandleAsync(new CheckFilmSeriesCommand(), null, Ct); // TMDB reads its runtime
        var wikidata = new FakeCrosswalk();

        await Runtimes(wikidata).HandleAsync(checkAll: false, Ct);
        wikidata.Asked.ShouldNotContain(ids => ids.Key == "wolvenmoor|2008", "TMDB answers first and has its runtime");
        wikidata.Asked.ShouldContain(ids => ids.Key == "kestrel point|1988", "TMDB has no runtime of it: Wikidata is asked by TMDB's id");
        wikidata.Asked.Clear();

        _settings.Current.Services.Off.Add("wikidata");
        (await Runtimes(wikidata).HandleAsync(checkAll: true, Ct)).ShouldBe(FilmRuntimeReport.Nothing);
        wikidata.Asked.ShouldBeEmpty();
    }

    private MetadataSources Sources() => TestServices.Sources(films: _source, settings: _settings);

    [Fact]
    public async Task The_check_matches_the_films_reads_their_series_and_the_page_shows_owned_missing_and_upcoming_films()
    {
        var progress = new List<FilmSeriesCheckProgress>();
        var report = (await Check().HandleAsync(new CheckFilmSeriesCommand(), new SyncProgress<FilmSeriesCheckProgress>(progress), Ct)).Value;

        report.ShouldBe(new FilmSeriesCheckReport(Films: 5, Checked: 5, Matched: 3, NeedsConfirmation: 1, NotFound: 1, Failed: 0, SeriesRead: 1));
        _source.Calls.Count(call => call.StartsWith("collection", StringComparison.Ordinal)).ShouldBe(1, "the collection is read once for both films");
        progress.ShouldContain(p => p.Step == FilmSeriesCheckStep.Series && p.Current == "Kestrel Point Collection");

        var overview = await Overview().HandleAsync(Ct);
        var series = overview.Series.ShouldHaveSingleItem();
        series.Parts.Select(part => (part.Part.Title, part.State)).ShouldBe(
        [
            ("Kestrel Point", FilmPartState.Owned), ("Kestrel Point 2", FilmPartState.Owned), ("Kestrel Point: Last Light", FilmPartState.Missing), ("Kestrel Point 6", FilmPartState.Upcoming),
        ]);
        series.Parts[0].Libraries.ShouldBe(["Movies DivX", "Movies HD"]);
        overview.Summary.ShouldBe(new FilmSeriesSummary(Films: 5, Checked: 5, Matched: 3, ToConfirm: 1, NotFound: 1, InSeries: 2, Series: 1, SeriesWithGaps: 1, MissingFilms: 1, UpcomingFilms: 1));
        overview.Unresolved.Select(film => (film.Title, film.State)).ShouldBe([("The Ninth Bell", ShowMatchState.NeedsConfirmation), ("Unknown Film", ShowMatchState.NotFound)]);

        // A second check has nothing to do; Check all reads everything again.
        _source.Calls.Clear();
        (await Check().HandleAsync(new CheckFilmSeriesCommand(), null, Ct)).Value.Checked.ShouldBe(0);
        _source.Calls.ShouldBeEmpty();
        (await Check().HandleAsync(new CheckFilmSeriesCommand(CheckAll: true), null, Ct)).Value.SeriesRead.ShouldBe(1);
    }

    [Fact]
    public async Task A_film_marked_not_on_tmdb_stays_at_the_end_of_the_list_to_be_searched_again()
    {
        await Check().HandleAsync(new CheckFilmSeriesCommand(), null, Ct);
        var key = FilmSeriesPolicy.Key("Unknown Film", 2001);
        (await Decide().HandleAsync(new DecideFilmMatchCommand(key, FilmMatchChoice.NotListed), Ct)).IsSuccess.ShouldBeTrue();

        var overview = await Overview().HandleAsync(Ct);
        overview.Unresolved.Select(film => (film.Title, film.State)).ShouldBe([("The Ninth Bell", ShowMatchState.NeedsConfirmation), ("Unknown Film", ShowMatchState.NotListed)]);

        // Search again: the choice is undone and the next check looks the film up.
        (await Decide().HandleAsync(new DecideFilmMatchCommand(key, FilmMatchChoice.Reset), Ct)).IsSuccess.ShouldBeTrue();
        _films.Records.Single(film => film.Title == "Unknown Film").MatchState.ShouldNotBe(ShowMatchState.NotListed);
    }

    [Fact]
    public async Task The_user_confirms_links_ignores_and_a_cancelled_check_keeps_what_it_found()
    {
        using (var cancel = new CancellationTokenSource())
        {
            _source.AfterCall = call => { if (call.StartsWith("movie/640102", StringComparison.Ordinal)) { cancel.Cancel(); } };
            await Should.ThrowAsync<OperationCanceledException>(() => Check().HandleAsync(new CheckFilmSeriesCommand(), null, cancel.Token));
        }

        _films.Records.Count(film => film.IsLinked).ShouldBe(2, "Kestrel Point and Kestrel Point 2 were matched before the cancel");
        _source.AfterCall = null;
        await Check().HandleAsync(new CheckFilmSeriesCommand(), null, Ct);

        var decide = Decide();
        (await decide.HandleAsync(new DecideFilmMatchCommand(FilmSeriesPolicy.Key("The Ninth Bell", 2013), FilmMatchChoice.Confirm, ExternalId: "752011"), Ct)).IsSuccess.ShouldBeTrue();
        _films.Records.Single(film => film.Title == "The Ninth Bell").MatchState.ShouldBe(ShowMatchState.Confirmed);

        _source.Films[777] = new FilmReference(777, "Unknown Film", new DateOnly(2001, 1, 1), 640100, "Kestrel Point Collection");
        (await decide.HandleAsync(new DecideFilmMatchCommand(FilmSeriesPolicy.Key("Unknown Film", 2001), FilmMatchChoice.UseLink, Link: "https://www.themoviedb.org/movie/777-unknown"), Ct)).IsSuccess.ShouldBeTrue();
        (await decide.HandleAsync(new DecideFilmMatchCommand(FilmSeriesPolicy.Key("Wolvenmoor", 2008), FilmMatchChoice.UseLink, Link: "no link"), Ct)).IsFailure.ShouldBeTrue();

        var ignore = new SetFilmSeriesIgnoreHandler(_collections, _store, NullLogger<SetFilmSeriesIgnoreHandler>.Instance);
        (await ignore.HandleAsync(new SetFilmSeriesIgnoreCommand(ServiceId.Tmdb, "640100", true, PartId: "640103"), Ct)).IsSuccess.ShouldBeTrue();
        var overview = await Overview().HandleAsync(Ct);
        overview.Summary.MissingFilms.ShouldBe(0);
        overview.Unresolved.ShouldBeEmpty();
        overview.Series.Single().Parts.Single(part => part.Part.Id == "640103").State.ShouldBe(FilmPartState.Ignored);

        (await ignore.HandleAsync(new SetFilmSeriesIgnoreCommand(ServiceId.Tmdb, "640100", true), Ct)).IsSuccess.ShouldBeTrue();
        (await Overview().HandleAsync(Ct)).Summary.Series.ShouldBe(0);

        _source.Configured = false;
        (await Check().HandleAsync(new CheckFilmSeriesCommand(), null, Ct)).Error.ShouldNotBeNull().Code.ShouldBe(CheckFilmSeriesHandler.NoKeyCode);
    }

    [Fact]
    public async Task Plex_ids_match_the_films_without_a_search_and_the_user_s_decision_stays()
    {
        // Plex knows Kestrel Point (both copies), the 2009 Wolvenmoor, the second The Ninth Bell, and Unknown Film by its IMDb id only.
        _server.Read = new MediaServerRead(MediaServerReadStatus.Read, @"F:\PlexData\x.db",
        [
            Plex("Movies DivX", "Kestrel Point", 1988, 640101), Plex("Movies HD", "Kestrel Point", 1988, 640101),
            Plex("Movies DivX", "Wolvenmoor", 2008, 731009), Plex("Movies DivX", "The Ninth Bell", 2013, 752012),
            Plex("Movies DivX", "Unknown Film", 2001, null, "tt0000777"),
            Plex("Movies HD", "Kestrel Point 2", 1990, 404404), // an id TMDB has removed: the search decides
        ]);
        _source.Imdb["tt0000777"] = 777;
        _source.Films[731009] = new FilmReference(731009, "Wolvenmoor", new DateOnly(2009, 9, 18), null, null);
        _source.Films[752012] = new FilmReference(752012, "The Ninth Bell", new DateOnly(2013, 1, 1), null, null);
        _source.Films[777] = new FilmReference(777, "Unknown Film", new DateOnly(2001, 1, 1), null, null);

        var report = (await Check().HandleAsync(new CheckFilmSeriesCommand(), null, Ct)).Value;

        (report.Matched, report.FromServer, report.NeedsConfirmation, report.NotFound, report.Server).ShouldBe((5, 4, 0, 0, MediaServerReadStatus.Read));
        _source.Calls.ShouldNotContain(call => call.StartsWith("search Kestrel Point|1988", StringComparison.Ordinal) || call.StartsWith("search Wolvenmoor", StringComparison.Ordinal));
        _source.Calls.ShouldContain("search Kestrel Point 2|1990"); // Plex does not know it: the search
        _films.Records.Single(film => film.Title == "Wolvenmoor").ExternalId.ShouldBe(731009);
        _films.Records.Single(film => film.Title == "Unknown Film").ExternalId.ShouldBe(777);
        report.Failed.ShouldBe(0);

        var overview = await Overview().HandleAsync(Ct);
        overview.Summary.FromServer.ShouldBe(4);
        var owned = overview.Series.Single().Parts[0].Films.ShouldHaveSingleItem();
        (owned.Title, owned.Libraries.Count, owned.Source).ShouldBe(("Kestrel Point", 2, LinkSource.MediaServer));
        overview.Films.ShouldNotBeNull().Count.ShouldBe(5);

        // Not this film (the user): never matched again, neither by Plex nor by the search.
        (await Decide().HandleAsync(new DecideFilmMatchCommand(FilmSeriesPolicy.Key("Wolvenmoor", 2008), FilmMatchChoice.Reject), Ct)).IsSuccess.ShouldBeTrue();
        _source.Calls.Clear();
        (await Check().HandleAsync(new CheckFilmSeriesCommand(CheckAll: true), null, Ct)).Value.NeedsConfirmation.ShouldBe(1);
        _films.Records.Single(film => film.Title == "Wolvenmoor").ExternalId.ShouldBeNull();
        _source.Calls.ShouldNotContain("movie/731009");
    }

    [Fact]
    public async Task Plex_relinks_the_search_s_other_film_records_the_same_one_and_the_user_maps_a_missing_film()
    {
        await Check().HandleAsync(new CheckFilmSeriesCommand(), null, Ct); // the search only (Plex off)
        _films.Records.Single(film => film.Title == "Wolvenmoor").ExternalId.ShouldBe(731008);

        _server.Read = new MediaServerRead(MediaServerReadStatus.Read, "x.db",
            [Plex("Movies DivX", "Kestrel Point", 1988, 640101), Plex("Movies DivX", "Wolvenmoor", 2008, 731009)]);
        _source.Films[731009] = new FilmReference(731009, "Wolvenmoor", new DateOnly(2009, 9, 18), null, null);
        _source.Calls.Clear();

        var report = (await Check().HandleAsync(new CheckFilmSeriesCommand(), null, Ct)).Value;

        (report.Checked, report.FromServer).ShouldBe((1, 2)); // Kestrel Point only recorded, Wolvenmoor re-linked
        _source.Calls.ShouldBe(["movie/731009"]);
        _films.Records.Single(film => film.Title == "Kestrel Point").MatchSource.ShouldBe(LinkSource.MediaServer);

        // I have it: the user says their Unknown Film is Kestrel Point: Last Light (the series is known — no collection call).
        _source.Films[640103] = new FilmReference(640103, "Kestrel Point: Last Light", new DateOnly(1995, 5, 19), 640100, "Kestrel Point Collection");
        _source.Calls.Clear();
        (await Decide().HandleAsync(new DecideFilmMatchCommand(FilmSeriesPolicy.Key("Unknown Film", 2001), FilmMatchChoice.Confirm, ExternalId: "640103"), Ct)).IsSuccess.ShouldBeTrue();
        _source.Calls.ShouldBe(["movie/640103"]);
        var lastLight = (await Overview().HandleAsync(Ct)).Series.Single().Parts.Single(part => part.Part.Id == "640103");
        (lastLight.State, lastLight.Films.Single().Title, lastLight.Films.Single().Source).ShouldBe((FilmPartState.Owned, "Unknown Film", LinkSource.Owner));

        // The user's choice stays when Plex says otherwise.
        _server.Read = _server.Read with { Films = [.. _server.Read.Films, Plex("Movies DivX", "Unknown Film", 2001, 640101)] };
        await Check().HandleAsync(new CheckFilmSeriesCommand(CheckAll: true), null, Ct);
        _films.Records.Single(film => film.Title == "Unknown Film").ExternalId.ShouldBe(640103);
    }

    [Fact]
    public async Task A_film_not_certain_by_its_title_is_searched_by_its_further_forms()
    {
        _catalog.Duplicates.Clear();
        _catalog.Duplicates.Add(Film("Movies DivX", "[Vek] 1", 2007));
        _source.Hits["[Vek] 1|2007"] = [Hit(766013, "Sealed Floor", 2008)];
        _source.Hits["[Vek]|2007"] = [Hit(766001, "[VEK]", 2007)];
        _source.Films[766001] = new FilmReference(766001, "[VEK]", new DateOnly(2007, 11, 23), 766000, "[VEK] Collection");
        _source.Collections[766000] = new CollectionReference(766000, "[VEK] Collection", [new CollectionPart(766001, "[VEK]", new DateOnly(2007, 11, 23))]);

        var report = (await Check().HandleAsync(new CheckFilmSeriesCommand(), null, Ct)).Value;

        (report.Matched, report.NeedsConfirmation).ShouldBe((1, 0));
        _source.Calls.Take(2).ShouldBe(["search [Vek] 1|2007", "search [Vek]|2007"]);
        _films.Records.Single().ExternalId.ShouldBe(766001);
    }

    [Fact]
    public void I_have_it_offers_the_nearest_title_and_year_first_and_filters_by_the_user_s_words()
    {
        static FilmChoice Choice(string title, int year, ShowMatchState state = ShowMatchState.NeedsConfirmation) =>
            new(FilmSeriesPolicy.Key(title, year), title, year, ["Movies DivX"], state, null, LinkSource.Search);
        FilmChoice[] films =
        [
            Choice("[Vek] 2", 2009, ShowMatchState.Matched), Choice("[VEK]3 Embrium", 2012), Choice("[Vek] 1", 2007), Choice("Vek Room", 2012),
            Choice("Embrium", 1998), Choice("Kestrel Point", 1988, ShowMatchState.Matched),
        ];

        FilmChoices.Rank(films, "[VEK]³ Embrium", 2012, null).Select(film => film.Title).Take(2).ShouldBe(["[VEK]3 Embrium", "Embrium"]); // an equal title, then one it contains
        FilmChoices.Rank(films, "[VEK]", 2007, null)[0].Title.ShouldBe("[Vek] 1");
        FilmChoices.Rank(films, "[VEK]", 2007, "vek").Select(film => film.Title).ShouldBe(["[Vek] 1", "[Vek] 2", "Vek Room", "[VEK]3 Embrium"], ignoreOrder: true);
        FilmChoices.Rank(films, "[VEK]", 2007, "kestrel point").ShouldHaveSingleItem().Title.ShouldBe("Kestrel Point");
        FilmChoices.Rank(films, "[VEK]", 2007, "nothing like it").ShouldBeEmpty();
        FilmChoices.Rank(films, "[VEK]", 2007, null, take: 3).Count.ShouldBe(3);
    }

    private sealed class FakeMediaServer : IMediaServerLibrary
    {
        public MediaServerRead Read { get; set; } = new(MediaServerReadStatus.Off, null, []);

        public string Name => "Plex";

        public Task<MediaServerRead> ReadFilmsAsync(CancellationToken cancellationToken) => Task.FromResult(Read);

        public Task<MediaServerRead> ReadFilmsAsync(string? databasePath, CancellationToken cancellationToken) => Task.FromResult(Read);
    }

    private sealed class SyncProgress<T>(List<T> reports) : IProgress<T>
    {
        public void Report(T value) => reports.Add(value);
    }

    internal sealed class FakeFilmSource : IFilmMetadataSource
    {
        public Dictionary<string, List<FilmSearchHit>> Hits { get; } = [];

        public Dictionary<int, FilmReference> Films { get; } = [];

        public Dictionary<int, CollectionReference> Collections { get; } = [];

        public Dictionary<string, int> Imdb { get; } = [];

        public List<string> Calls { get; } = [];

        public Action<string>? AfterCall { get; set; }

        public Func<string, MetadataSourceException?>? Fail { get; set; }

        public bool Configured { get; set; } = true;

        public ServiceId Service => ServiceId.Tmdb;

        public string Name => "TMDB";

        public bool IsConfigured => Configured;

        public Task<IReadOnlyList<FilmSearchHit>> SearchFilmsAsync(string title, int? year, CancellationToken cancellationToken) =>
            Call($"search {title}|{year}", () => (IReadOnlyList<FilmSearchHit>)(Hits.TryGetValue($"{title}|{year}", out var hits) ? hits : []), cancellationToken);

        public Task<FilmSearchHit?> FindFilmByImdbIdAsync(string imdbId, CancellationToken cancellationToken) =>
            Call($"find {imdbId}", () => Imdb.TryGetValue(imdbId, out var id) ? new FilmSearchHit(id, Films[id].Title, null, Films[id].ReleaseDate) : null, cancellationToken);

        public Task<FilmReference> GetFilmAsync(int externalId, CancellationToken cancellationToken) =>
            Call($"movie/{externalId}", () => Films.TryGetValue(externalId, out var film) ? film
                : throw new MetadataSourceException(MetadataFailureKind.NotFound, $"TMDB has no entry for movie/{externalId} (HTTP 404)."), cancellationToken);

        public Task<CollectionReference> GetCollectionAsync(int collectionId, CancellationToken cancellationToken) =>
            Call($"collection/{collectionId}", () => Collections.TryGetValue(collectionId, out var collection) ? collection
                : throw new MetadataSourceException(MetadataFailureKind.NotFound, $"TMDB has no entry for collection/{collectionId} (HTTP 404)."), cancellationToken);

        public Uri FilmPage(int externalId) => new($"https://www.themoviedb.org/movie/{externalId}");

        public Uri CollectionPage(int collectionId) => new($"https://www.themoviedb.org/collection/{collectionId}");

        private Task<T> Call<T>(string call, Func<T> answer, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add(call);
            if (Fail?.Invoke(call) is { } failure)
            {
                throw failure;
            }

            var result = answer();
            AfterCall?.Invoke(call);
            return Task.FromResult(result);
        }
    }

    internal sealed class FakeCrosswalk : IFilmCrosswalkSource
    {
        public Dictionary<string, FilmCrosswalkAnswer> Answers { get; } = [];

        public List<FilmIds> Asked { get; } = [];

        public ServiceId Service => ServiceId.Wikidata;

        public string Name => "Wikidata";

        public Task<IReadOnlyList<FilmCrosswalkAnswer>> LookUpAsync(IReadOnlyList<FilmIds> films, CancellationToken cancellationToken)
        {
            Asked.AddRange(films);
            return Task.FromResult<IReadOnlyList<FilmCrosswalkAnswer>>([.. films.Select(film => Answers.GetValueOrDefault(film.Key)).OfType<FilmCrosswalkAnswer>()]);
        }
    }

    internal sealed class FakeFilms : ITrackedFilmRepository
    {
        public List<TrackedFilm> Records { get; } = [];

        public Task<IReadOnlyList<TrackedFilm>> GetAllAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TrackedFilm>>([.. Records]);

        public void Add(TrackedFilm film) => Records.Add(film);
    }

    internal sealed class FakeCollections : IFilmCollectionRepository
    {
        public List<FilmCollection> Records { get; } = [];

        public Task<IReadOnlyList<FilmCollection>> GetAllAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<FilmCollection>>([.. Records]);

        public void Add(FilmCollection collection) => Records.Add(collection);
    }
}
