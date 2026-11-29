using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Collection;

/// <summary>Film series gaps from TMDB collections.</summary>
public sealed class FilmSeriesTests
{
    private static readonly DateTime Now = new(2026, 10, 19, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = DateOnly.FromDateTime(Now);

    private static FilmSearchHit Hit(int id, string title, int year) => new(id, title, title, new DateOnly(year, 7, 1));

    private static OwnedPartFilm Owned(string title, int year, string library) =>
        new(FilmSeriesPolicy.Key(title, year), title, year, [library], LinkSource.Search);

    [Fact]
    public void A_film_is_known_by_its_title_key_and_year()
    {
        FilmSeriesPolicy.Key("The Glass Orchard", 1984).ShouldBe(FilmSeriesPolicy.Key("Glass Orchard, The", 1984));
        FilmSeriesPolicy.Key("The Glass Orchard", 1984).ShouldNotBe(FilmSeriesPolicy.Key("The Glass Orchard", 1985));
        FilmSeriesPolicy.Key("Thornvale", 1988).ShouldBe("thornvale|1988");
    }

    [Fact]
    public void A_certain_hit_is_matched_and_a_hit_of_the_exact_year_wins_over_a_namesake_a_year_off()
    {
        var first = FilmSeriesPolicy.Decide("Thornvale", 1988, [Hit(81562, "Thornvale", 1988), Hit(81573, "Thornvale 2", 1990), Hit(81571, "Long Live Thornvale", 2007)]);
        (first.State, first.Match?.ExternalId).ShouldBe((ShowMatchState.Matched, 81562));

        // Two films of the same title a year apart (2008 and 2009, from two countries): the exact year decides.
        var namesake = FilmSeriesPolicy.Decide("Saltmarsh", 2008, [Hit(18909, "Saltmarsh", 2008), Hit(32165, "Saltmarsh", 2009)]);
        (namesake.State, namesake.Match?.ExternalId).ShouldBe((ShowMatchState.Matched, 18909));

        // Two hits of the exact year with the same title: the user decides.
        var twice = FilmSeriesPolicy.Decide("The Larkspur Call", 2013, [Hit(258011, "The Larkspur Call", 2013), Hit(999001, "The Larkspur Call", 2013)]);
        twice.State.ShouldBe(ShowMatchState.NeedsConfirmation);
        twice.Candidates.Count.ShouldBe(2);

        // Listed a year later on TMDB: still matched (year ±1).
        var late = FilmSeriesPolicy.Decide("Far Pennant", 2017, [Hit(469972, "Far Pennant", 2018)]);
        (late.State, late.Match?.ExternalId).ShouldBe((ShowMatchState.Matched, 469972));

        FilmSeriesPolicy.Decide("Unknown Film", 2001, []).State.ShouldBe(ShowMatchState.NotFound);

        // Initials with dots (in the sample run 300 K.P.H was 0.78 like 300 KPH).
        var kph = FilmSeriesPolicy.Decide("300 K.P.H", 2011, [Hit(73297, "300 KPH", 2011)]);
        (kph.State, kph.Match?.ExternalId).ShouldBe((ShowMatchState.Matched, 73297));
    }

    [Theory]
    [InlineData("300 K.P.H", "300 KPH")]
    [InlineData("K.C. Undertow", "KC. Undertow")]
    [InlineData("Q.U.I.L.L.", "QUILL.")]
    [InlineData("Dr. Vell", "Dr. Vell")]
    [InlineData("Mr. & Mrs. Penhallow", "Mr. & Mrs. Penhallow")]
    [InlineData("J.B. the Sky-Wanderer", "JB. the Sky-Wanderer")]
    public void Initials_with_dots_become_one_word(string title, string expected) =>
        FilmSeriesPolicy.CompactInitials(title).ShouldBe(expected);

    [Fact]
    public void A_tracked_film_is_checked_until_its_collection_is_read_and_the_user_s_decision_stays()
    {
        var film = TrackedFilm.Track("Thornvale", 1988, Now);
        FilmSeriesPolicy.IsDue(film.Tmdb, checkAll: false).ShouldBeTrue();

        film.ApplyAutomaticMatch(FilmSeriesPolicy.Decide("Thornvale", 1988, [Hit(81562, "Thornvale", 1988)]), Now);
        film.IsLinked.ShouldBeTrue();
        FilmSeriesPolicy.IsDue(film.Tmdb, checkAll: false).ShouldBeTrue(); // matched, its collection not read yet

        film.ApplyDetails(new FilmReference(81562, "Thornvale", new DateOnly(1988, 7, 15), 81570, "Thornvale Collection"), Now);
        (film.CollectionId, film.CollectionName).ShouldBe((81570, "Thornvale Collection"));
        FilmSeriesPolicy.IsDue(film.Tmdb, checkAll: false).ShouldBeFalse();
        FilmSeriesPolicy.IsDue(film.Tmdb, checkAll: true).ShouldBeTrue();

        var unsure = TrackedFilm.Track("The Larkspur Call", 2013, Now);
        unsure.ApplyAutomaticMatch(FilmSeriesPolicy.Decide("The Larkspur Call", 2013, [Hit(1, "The Larkspur Call", 2013), Hit(2, "The Larkspur Call", 2013)]), Now);
        FilmSeriesPolicy.IsDue(unsure.Tmdb, checkAll: false).ShouldBeFalse(); // waits for the user
        FilmSeriesPolicy.IsDue(unsure.Tmdb, checkAll: true).ShouldBeTrue(); // Check all searches it again
        unsure.Confirm(1, "The Larkspur Call", Now);
        unsure.ApplyAutomaticMatch(FilmSeriesPolicy.Decide("The Larkspur Call", 2013, [Hit(2, "The Larkspur Call", 2013)]), Now).ShouldBeFalse();
        unsure.ExternalId.ShouldBe(1);
        FilmSeriesPolicy.IsDue(unsure.Tmdb, checkAll: false).ShouldBeTrue(); // confirmed, its collection not read yet

        unsure.MarkNotListed(Now);
        FilmSeriesPolicy.IsDue(unsure.Tmdb, checkAll: true).ShouldBeFalse();
    }

    [Fact]
    public void A_series_has_owned_missing_upcoming_and_ignored_films()
    {
        var collection = FilmCollection.Read(new CollectionReference(81570, "Thornvale Collection",
        [
            new CollectionPart(81571, "Long Live Thornvale", new DateOnly(2007, 6, 20)),
            new CollectionPart(81562, "Thornvale", new DateOnly(1988, 7, 15)),
            new CollectionPart(81573, "Thornvale 2", new DateOnly(1990, 7, 2)),
            new CollectionPart(81572, "Thornvale: With a Grudge", new DateOnly(1995, 5, 19)),
            new CollectionPart(147964, "A Good Day for Thornvale", new DateOnly(2013, 2, 6)),
            new CollectionPart(999999, "Thornvale 6", null),
        ]), Now);
        var owned = new Dictionary<string, IReadOnlyList<OwnedPartFilm>>
        {
            ["81562"] = [Owned("Thornvale", 1988, "Movies HD")],
            ["81573"] = [Owned("Thornvale 2", 1990, "Movies HD"), Owned("Thornvale 2 - Thornier", 1990, "Movies DivX")],
        };

        var line = FilmSeriesPolicy.Evaluate(collection, owned, Today);

        line.Parts.Select(part => part.Part.Title).ShouldBe(["Thornvale", "Thornvale 2", "Thornvale: With a Grudge", "Long Live Thornvale", "A Good Day for Thornvale", "Thornvale 6"]);
        (line.Owned, line.Missing, line.Upcoming, line.Counted, line.HasGaps).ShouldBe((2, 3, 1, 5, true));
        line.Parts[1].Libraries.ShouldBe(["Movies DivX", "Movies HD"]);

        collection.SetPartIgnored(147964, true);
        line = FilmSeriesPolicy.Evaluate(collection, owned, Today);
        (line.Missing, line.Parts.Single(part => part.Part.Id == "147964").State).ShouldBe((2, FilmPartState.Ignored));

        collection.SetIgnored(true);
        FilmSeriesPolicy.Evaluate(collection, owned, Today).HasGaps.ShouldBeFalse();

        FilmSeriesPolicy.IsStale(collection, checkAll: false, Now.AddDays(5)).ShouldBeFalse();
        FilmSeriesPolicy.IsStale(collection, checkAll: false, Now.AddDays(31)).ShouldBeTrue();
        FilmSeriesPolicy.IsStale(collection, checkAll: true, Now).ShouldBeTrue();
    }

    [Theory]
    [InlineData("[Murk] 1", "[Murk] 1|[Murk]")]
    [InlineData("Gorse I", "Gorse I|Gorse")]
    [InlineData("Gallowmere The 9th Part 1", "Gallowmere The 9th Part 1|Gallowmere The 9th 1|Gallowmere The 9th")]
    [InlineData("Venture K - Part 1", "Venture K - Part 1|Venture K - 1|Venture K")]
    [InlineData("A Fright On Birch Lane Part 3 - Night Wardens", "A Fright On Birch Lane Part 3 - Night Wardens|A Fright On Birch Lane 3 - Night Wardens")]
    [InlineData("Assignment - Unlikely - Cold Reckoning Part One", "Assignment - Unlikely - Cold Reckoning Part One|Assignment - Unlikely - Cold Reckoning 1|Assignment - Unlikely - Cold Reckoning")]
    [InlineData("Corwin II", "Corwin II")]
    [InlineData("Vagrant One", "Vagrant One")]
    [InlineData("Upheaval Now", "Upheaval Now")]
    public void A_title_has_its_forms_a_first_part_without_its_number_and_part_n_as_n(string title, string forms) =>
        FilmSeriesPolicy.TitleForms(title).ShouldBe(forms.Split('|'));

    [Theory]
    [InlineData("[Murk] 1", "[Murk]")]
    [InlineData("Ashfall Planet - A Chronicle Of The Year 3000", "Ashfall Planet|A Chronicle Of The Year 3000")]
    [InlineData("Velmorski Dani, IV Deo - Tarnik Ovelan Brask", "Velmorski Dani, IV Deo|Tarnik Ovelan Brask")]
    [InlineData("A Fright On Birch Lane Part 3 - Night Wardens", "A Fright On Birch Lane 3 - Night Wardens|A Fright On Birch Lane 3|Night Wardens")]
    [InlineData("Thornvale", "")]
    public void A_film_not_found_for_certain_is_searched_by_its_other_forms_and_the_parts_around_a_dash(string title, string searches) =>
        FilmSeriesPolicy.FurtherSearches(title).ShouldBe(searches.Length == 0 ? [] : searches.Split('|'));

    [Fact]
    public void The_user_s_naming_of_first_parts_superscripts_and_parts_matches_tmdb()
    {
        // A real run: a first part named "1" found only the film's remake, a third part written with 3 was 0.846 against its ³.
        var murk = FilmSeriesPolicy.Decide("[Murk] 1", 2007, [Hit(18329, "[MURK]", 2007), Hit(23812, "Hushfold", 2008)]);
        (murk.State, murk.Match?.ExternalId, murk.Match?.Similarity).ShouldBe((ShowMatchState.Matched, (int?)18329, (double?)1.0));
        var origins = FilmSeriesPolicy.Decide("[MURK]3 Origins", 2012, [Hit(90280, "[MURK]³ Origins", 2012)]);
        (origins.State, origins.Match?.ExternalId, origins.Match?.Similarity).ShouldBe((ShowMatchState.Matched, (int?)90280, (double?)1.0));
        ShowMatchPolicy.Normalize("[MURK]³ Origins").ShouldBe("murk 3 origins");

        var fright = FilmSeriesPolicy.Decide("A Fright On Birch Lane Part 3 - Night Wardens", 1987, [Hit(20072, "A Fright on Birch Lane 3: Night Wardens", 1987)]);
        (fright.State, fright.Match?.ExternalId).ShouldBe((ShowMatchState.Matched, (int?)20072));
        var fourth = FilmSeriesPolicy.Decide("Velmorski Dani, IV Deo - Tarnik Ovelan Brask", 1983, [Hit(65116, "Tarnik ovelan, brask", 1983)]);
        (fourth.State, fourth.Match?.ExternalId).ShouldBe((ShowMatchState.Matched, (int?)65116));

        // A first part's number never turns a weak title into a match (You, Yourself & I is not You, Yourself & Ingrid).
        FilmSeriesPolicy.Decide("You, Yourself & I", 2000, [Hit(12123, "You, Yourself & Ingrid", 2000)]).State.ShouldBe(ShowMatchState.NeedsConfirmation);
        FilmSeriesPolicy.Decide("Corwin I", 1976, [Hit(21366, "Corwin", 1976), Hit(21246, "Corwin II", 1979)]).Match?.ExternalId.ShouldBe(21366);
    }

    [Fact]
    public void The_exact_year_wins_first_only_with_an_equal_title()
    {
        // A film of 2009 was taken as a longer title of 2009 starting with its name, not as itself (TMDB dates it 2010) — Plex knew better.
        var wardline = FilmSeriesPolicy.Decide("Wardline", 2009, [Hit(261161, "Wardline of Terror", 2009), Hit(32894, "Wardline", 2010)]);
        (wardline.State, wardline.Match?.ExternalId).ShouldBe((ShowMatchState.Matched, (int?)32894));
        var gulpmaw = FilmSeriesPolicy.Decide("Gulpmaw", 2002, [Hit(28015, "Reef Terror 3: Gulpmaw", 2002), Hit(43645, "Gulpmaw", 2003)]);
        (gulpmaw.State, gulpmaw.Match?.ExternalId).ShouldBe((ShowMatchState.Matched, (int?)43645));

        // The evaluation against Plex: 5½ = 5 1-2; TMDB's Pellham I is not Pellham; a series' first film is not its Part II.
        FilmSeriesPolicy.Decide("Locker 5 1-2", 1963, [Hit(5422, "Locker 5½", 1963)]).Match?.ExternalId.ShouldBe(5422);
        var pellham = FilmSeriesPolicy.Decide("Pellham", 2005, [Hit(20064, "Pellham", 2005), Hit(1213469, "Pellham I", 2005), Hit(1343598, "Pellham II", 2005)]);
        (pellham.State, pellham.Match?.ExternalId).ShouldBe((ShowMatchState.Matched, (int?)20064));
        var morwenna = FilmSeriesPolicy.Decide("The Four Lanterns - Part II - Morwenna", 2023,
            [Hit(1173140, "The Four Lanterns", 2023), Hit(945111, "The Four Lanterns: Morwenna", 2023)]);
        morwenna.State.ShouldBe(ShowMatchState.NeedsConfirmation);
        FilmSeriesPolicy.Decide("Velmorski Dani, IV Deo - Tarnik Ovelan Brask", 1983, [Hit(65111, "Velmorski dani", 1983)]).State.ShouldBe(ShowMatchState.NeedsConfirmation);
        FilmSeriesPolicy.Decide("The Harrow Deception - The Veil Comes Off", 2009, [Hit(26986, "The Harrow Deception", 2009)]).Match?.ExternalId.ShouldBe(26986);
        FilmSeriesPolicy.Decide("Krugg 4 - Brother Krugg", 2008, [Hit(17555, "Krugg", 2008)]).Match?.ExternalId.ShouldBe(17555);
        FilmSeriesPolicy.Decide("Starlane - Episode IV - A Bright Comet", 1977, [Hit(1011, "Starlane", 1977)]).Match?.ExternalId.ShouldBe(1011);
        FilmSeriesPolicy.Decide("Gorse 3D - The Last Chapter", 2010, [Hit(51439, "Gorse 3D", 2010)]).Match?.ExternalId.ShouldBe(51439);
        FilmSeriesPolicy.Decide("Z9 - Z-Squad United", 2003, [Hit(46658, "Z9", 2003)]).Match?.ExternalId.ShouldBe(46658);

        // Only the containment exists: still matched (year ±1), as before.
        var only = FilmSeriesPolicy.Decide("Ashfall Planet - A Chronicle Of The Year 3000", 2000, [Hit(15491, "Ashfall Planet", 2000)]);
        (only.State, only.Match?.ExternalId).ShouldBe((ShowMatchState.Matched, (int?)15491));
    }

    [Fact]
    public void A_film_s_server_id_is_the_one_every_known_copy_has()
    {
        const string Murk1 = @"D:\Movies DivX\[Murk] 1 (2007)\[Murk] 1 (2007).avi";
        const string MurkHd = @"D:\Movies HD\[Murk] (2007)\[Murk] (2007).mkv";
        const string Other = @"D:\Movies HD\Other (2007)\Other (2007).mkv";
        const string Old = @"D:\Movies DivX\Old (1991)\Old (1991).avi";
        var server = new Dictionary<string, MediaServerFilm>(StringComparer.OrdinalIgnoreCase)
        {
            [Murk1] = new(Murk1, 18329, "tt1099517", "[MURK]", 2007),
            [MurkHd] = new(MurkHd, 18329, null, "[MURK]", 2007),
            [Other] = new(Other, 999, null, "Other", 2007),
            [Old] = new(Old, null, "tt0187311", "Old", 1991),
        };

        FilmSeriesPolicy.ServerId([Murk1.ToLowerInvariant(), MurkHd, @"F:\Unknown.avi"], server).ShouldBe(new ServerFilmId(18329, "tt1099517"));
        FilmSeriesPolicy.ServerId([Murk1, Other], server).ShouldBeNull(); // the copies disagree
        FilmSeriesPolicy.ServerId([Old], server).ShouldBe(new ServerFilmId(null, "tt0187311"));
        FilmSeriesPolicy.ServerId([@"F:\Unknown.avi"], server).ShouldBeNull();
    }

    [Fact]
    public void The_user_wins_over_plex_and_plex_over_the_search()
    {
        var film = TrackedFilm.Track("Wardline", 2009, Now);
        film.ApplyAutomaticMatch(FilmSeriesPolicy.Decide("Wardline", 2009, [Hit(261161, "Wardline of Terror", 2009)]), Now);
        film.ApplyDetails(new FilmReference(261161, "Wardline of Terror", new DateOnly(2009, 1, 1), null, null), Now);
        (film.ExternalId, film.MatchSource).ShouldBe((261161, LinkSource.Search));

        // Plex knows another film: re-linked, its details read at the check.
        film.ApplyServerMatch(32894, "Wardline", "tmdb:32894", Now).ShouldBeTrue();
        (film.ExternalId, film.ExternalTitle, film.MatchState, film.MatchSource, film.CheckedAtUtc)
            .ShouldBe((32894, "Wardline", ShowMatchState.Matched, LinkSource.MediaServer, (DateTime?)null));
        FilmSeriesPolicy.IsDue(film.Tmdb, checkAll: false).ShouldBeTrue();
        film.ApplyDetails(new FilmReference(32894, "Wardline", new DateOnly(2010, 1, 22), null, null), Now);

        // The same film again: only the source, nothing to read; due again only when Plex's id changes.
        film.ApplyServerMatch(32894, null, "tmdb:32894", Now).ShouldBeTrue();
        (film.ExternalTitle, film.CheckedAtUtc, film.MediaServerId).ShouldBe(("Wardline", (DateTime?)Now, "tmdb:32894"));
        FilmSeriesPolicy.IsServerDue(film, ServiceId.Tmdb, new ServerFilmId(32894, null)).ShouldBeFalse();
        FilmSeriesPolicy.IsServerDue(film, ServiceId.Tmdb, new ServerFilmId(32895, null)).ShouldBeTrue();
        FilmSeriesPolicy.IsServerDue(film, ServiceId.Tmdb, null).ShouldBeFalse();
        film.NoteServerIdTried("tmdb:32895", Now);
        FilmSeriesPolicy.IsServerDue(film, ServiceId.Tmdb, new ServerFilmId(32895, null)).ShouldBeFalse(); // removed from TMDB: not tried at every check

        // Not this film: the user's choice — neither the search nor Plex matches it again until Search again.
        film.Reject(Now);
        (film.MatchState, film.MatchSource, film.ExternalId, film.IsOwnerDecision)
            .ShouldBe((ShowMatchState.NeedsConfirmation, LinkSource.Owner, (int?)null, true));
        film.ApplyServerMatch(32894, "Wardline", "tmdb:32894", Now).ShouldBeFalse();
        film.ApplyAutomaticMatch(FilmSeriesPolicy.Decide("Wardline", 2009, [Hit(32894, "Wardline", 2009)]), Now).ShouldBeFalse();
        FilmSeriesPolicy.IsDue(film.Tmdb, checkAll: true).ShouldBeFalse();

        film.Confirm(32894, "Wardline", Now);
        film.MatchSource.ShouldBe(LinkSource.Owner);
        film.ApplyServerMatch(1, "Other", "tmdb:1", Now).ShouldBeFalse();

        film.ResetMatch(Now);
        (film.MatchState, film.MatchSource, film.IsOwnerDecision).ShouldBe((ShowMatchState.Unchecked, LinkSource.Search, false));
    }
}
