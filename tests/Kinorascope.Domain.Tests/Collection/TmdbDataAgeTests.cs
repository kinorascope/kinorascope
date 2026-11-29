using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Health;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Collection;

/// <summary>TMDB data no older than six months: the age policy, what a removal takes and what it keeps, and the health length findings.</summary>
public sealed class TmdbDataAgeTests
{
    private static readonly DateTime Created = new(2026, 3, 1, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Read = new(2026, 5, 31, 12, 0, 0, DateTimeKind.Utc);
    private static readonly LibraryId Series = LibraryId.New();

    private static ShowReference Reference(int id) =>
        new(id, "Driftwood Isle", "tt7700042", ShowStatus.Ended, new DateOnly(2004, 9, 22), new DateOnly(2010, 5, 23), new NextEpisodeInfo(7, 1, null, null),
            [new ReferenceEpisode(1, 1, new DateOnly(2004, 9, 22), 85, "Pilot"), new ReferenceEpisode(1, 2, new DateOnly(2004, 9, 29), 42, "Second")]);

    private static TrackedShow LinkedShow()
    {
        var show = TrackedShow.Track(Series, "Driftwood Isle", 2004, Created);
        show.ApplyAutomaticMatch(new ShowMatchDecision(ShowMatchState.Matched, new ShowCandidate(4607, "Driftwood Isle", 2004, 1), []), Created);
        show.ApplyReference(Reference(4607), Read);
        return show;
    }

    [Theory]
    [InlineData("2026-11-15T11:59:59", TmdbDataAge.Fresh)]
    [InlineData("2026-11-15T12:00:00", TmdbDataAge.RefreshDue)] // five calendar months and 15 days after 31 May
    [InlineData("2026-11-29T11:59:59", TmdbDataAge.RefreshDue)] // tried again for 14 days
    [InlineData("2026-11-29T12:00:00", TmdbDataAge.RemovalDue)] // removed before six months (30 November)
    [InlineData("2027-08-01T00:00:00", TmdbDataAge.RemovalDue)]
    public void Data_is_fresh_for_five_and_a_half_months_then_refreshed_then_removed_within_six(string now, TmdbDataAge expected)
    {
        var at = DateTime.SpecifyKind(DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);

        TmdbDataAgePolicy.Evaluate(Read, at).ShouldBe(expected);
        TmdbDataAgePolicy.IsRefreshDue(expected).ShouldBe(expected is TmdbDataAge.RefreshDue or TmdbDataAge.RemovalDue);
    }

    [Fact]
    public void No_data_has_no_age_and_a_time_in_the_future_is_fresh()
    {
        TmdbDataAgePolicy.Evaluate((DateTime?)null, Read).ShouldBe(TmdbDataAge.None);
        TmdbDataAgePolicy.Evaluate(Read.AddDays(3), Read).ShouldBe(TmdbDataAge.Fresh);
        // 31 August: five months → 31 January, + 15 days → 15 February; + 14 days would be 1 March, past six months (28 February) — the
        // removal comes a day before the limit instead.
        TmdbDataAgePolicy.RefreshDueAtUtc(new DateTime(2026, 8, 31, 0, 0, 0, DateTimeKind.Utc)).ShouldBe(new DateTime(2027, 2, 15, 0, 0, 0, DateTimeKind.Utc));
        TmdbDataAgePolicy.RemovalDueAtUtc(new DateTime(2026, 8, 31, 0, 0, 0, DateTimeKind.Utc)).ShouldBe(new DateTime(2027, 2, 27, 0, 0, 0, DateTimeKind.Utc));
        TmdbDataAgePolicy.RefreshDueAtUtc(DateTime.MaxValue).ShouldBe(DateTime.MaxValue);
    }

    [Fact]
    public void A_linked_show_counts_from_its_last_read_and_a_read_renews_everything()
    {
        var show = LinkedShow();

        show.HoldsTmdbData.ShouldBeTrue();
        show.TmdbDataObtainedAtUtc.ShouldBe(Read);
        TmdbDataAgePolicy.RefreshWay(show.Tmdb).ShouldBe(TmdbRefreshWay.Read);

        var later = Read.AddMonths(7);
        TmdbDataAgePolicy.Evaluate(show.Tmdb, later).ShouldBe(TmdbDataAge.RemovalDue);
        show.ApplyReference(Reference(4607), later);
        TmdbDataAgePolicy.Evaluate(show.Tmdb, later).ShouldBe(TmdbDataAge.Fresh);
    }

    [Fact]
    public void A_show_waiting_for_confirmation_counts_from_its_search_and_a_row_without_one_from_its_creation()
    {
        var show = TrackedShow.Track(Series, "Ashgrove", 2004, Created);
        show.HoldsTmdbData.ShouldBeFalse();
        show.TmdbDataObtainedAtUtc.ShouldBeNull();
        TmdbDataAgePolicy.RefreshWay(show.Tmdb).ShouldBe(TmdbRefreshWay.None);

        show.ApplyAutomaticMatch(new ShowMatchDecision(ShowMatchState.NeedsConfirmation, null,
            [new ShowCandidate(10, "Ashgrove", 2004, 0.9), new ShowCandidate(11, "Ashgrove Bay", 2004, 0.8)]), Read);

        (show.SearchedAtUtc, show.TmdbDataObtainedAtUtc).ShouldBe(((DateTime?)Read, (DateTime?)Read));
        TmdbDataAgePolicy.RefreshWay(show.Tmdb).ShouldBe(TmdbRefreshWay.Search);

        // Not found: nothing of TMDB is kept.
        show.ApplyAutomaticMatch(new ShowMatchDecision(ShowMatchState.NotFound, null, []), Read);
        (show.HoldsTmdbData, show.SearchedAtUtc).ShouldBe((false, (DateTime?)null));
    }

    [Fact]
    public void Removing_a_shows_data_keeps_the_link_and_every_decision_and_reads_as_needing_a_check()
    {
        var show = LinkedShow();
        show.IgnoreGap(1, 2, "not wanted", Read);
        show.SetNumbering(EpisodeNumberingMode.SeasonTable, [new SeasonMapping(1, 1, 1, 1)], Read);
        show.SetOwnerImdbId("tt0000042", Read);
        show.RecordCheckFailure("TMDB has no entry for tv/4607 (HTTP 404).", Read.AddMonths(6));
        var removedAt = Read.AddMonths(6).AddDays(15);

        show.RemoveTmdbData(removedAt).ShouldBeTrue();

        (show.ExternalName, show.ImdbId, show.Status, show.FirstAirDate, show.LastAirDate, show.NextEpisode, show.Episodes.Count, show.Candidates.Count, show.CheckedAtUtc)
            .ShouldBe(((string?)null, (string?)null, ShowStatus.Unknown, (DateOnly?)null, (DateOnly?)null, (NextEpisodeInfo?)null, 0, 0, (DateTime?)null));
        (show.ExternalId, show.MatchState, show.IsLinked).ShouldBe(((int?)4607, ShowMatchState.Matched, true));
        show.Ignores.ShouldHaveSingleItem().Note.ShouldBe("not wanted");
        (show.NumberingMode, show.SeasonTable.Count, show.OwnerImdbId).ShouldBe((EpisodeNumberingMode.SeasonTable, 1, "tt0000042"));
        show.LastError.ShouldNotBeNull("why the refresh failed stays");
        show.TmdbDataRemovedAtUtc.ShouldBe(removedAt);
        (show.HoldsTmdbData, show.TmdbDataObtainedAtUtc, TmdbDataAgePolicy.Evaluate(show.Tmdb, removedAt)).ShouldBe((false, (DateTime?)null, TmdbDataAge.None));
        ShowRefreshPolicy.IsDue(show, show.Tmdb, checkAll: false, removedAt).ShouldBeTrue("the next Check series reads it again");

        show.RemoveTmdbData(removedAt.AddDays(1)).ShouldBeFalse("idempotent");
        show.TmdbDataRemovedAtUtc.ShouldBe(removedAt);

        show.ApplyReference(Reference(4607), removedAt.AddDays(2));
        show.TmdbDataRemovedAtUtc.ShouldBeNull();
    }

    [Fact]
    public void A_show_waiting_for_confirmation_loses_its_candidates_and_is_searched_again_but_a_confirmed_show_stays_confirmed()
    {
        var waiting = TrackedShow.Track(Series, "Ashgrove", 2004, Created);
        waiting.ApplyAutomaticMatch(new ShowMatchDecision(ShowMatchState.NeedsConfirmation, null, [new ShowCandidate(10, "Ashgrove", 2004, 0.9)]), Read);
        waiting.RemoveTmdbData(Read.AddYears(1)).ShouldBeTrue();
        (waiting.MatchState, waiting.Candidates.Count).ShouldBe((ShowMatchState.Unchecked, 0));

        var confirmed = LinkedShow();
        confirmed.Confirm(4607, "Driftwood Isle", Read);
        confirmed.RemoveTmdbData(Read.AddYears(1)).ShouldBeTrue();
        (confirmed.MatchState, confirmed.ExternalId).ShouldBe((ShowMatchState.Confirmed, (int?)4607));
    }

    [Fact]
    public void A_linked_film_counts_from_its_details_and_removing_them_keeps_the_ids_the_match_and_plex()
    {
        var film = TrackedFilm.Track("Kestrel Point", 1988, Created);
        film.ApplyServerMatch(640101, "Kestrel Point", "tmdb:640101", Created);
        film.ApplyDetails(new FilmReference(640101, "Kestrel Point", new DateOnly(1988, 7, 15), 640100, "Kestrel Point Collection", 132), Read);

        film.TmdbDataObtainedAtUtc.ShouldBe(Read);
        TmdbDataAgePolicy.RefreshWay(film.Tmdb).ShouldBe(TmdbRefreshWay.Read);
        var removedAt = Read.AddMonths(8);
        TmdbDataAgePolicy.Evaluate(film.Tmdb, removedAt).ShouldBe(TmdbDataAge.RemovalDue);

        film.RemoveTmdbData(removedAt).ShouldBeTrue();

        (film.ExternalTitle, film.CollectionName, film.RuntimeMinutes, film.CheckedAtUtc).ShouldBe(((string?)null, (string?)null, (int?)null, (DateTime?)null));
        (film.ExternalId, film.CollectionId, film.MatchState, film.MatchSource, film.MediaServerId)
            .ShouldBe(((int?)640101, (int?)640100, ShowMatchState.Matched, LinkSource.MediaServer, "tmdb:640101"));
        film.TmdbDataRemovedAtUtc.ShouldBe(removedAt);
        FilmSeriesPolicy.IsDue(film.Tmdb, checkAll: false).ShouldBeTrue("the next Check films reads it again");
        film.RemoveTmdbData(removedAt).ShouldBeFalse("idempotent");

        film.ApplyDetails(new FilmReference(640101, "Kestrel Point", new DateOnly(1988, 7, 15), 640100, "Kestrel Point Collection", 132), removedAt);
        (film.TmdbDataRemovedAtUtc, TmdbDataAgePolicy.Evaluate(film.Tmdb, removedAt)).ShouldBe(((DateTime?)null, TmdbDataAge.Fresh));
    }

    [Fact]
    public void A_film_the_user_rejected_keeps_waiting_for_the_user_and_one_waiting_after_a_search_is_searched_again()
    {
        var searched = TrackedFilm.Track("The Ninth Bell", 2013, Created);
        searched.ApplyAutomaticMatch(new ShowMatchDecision(ShowMatchState.NeedsConfirmation, null,
            [new ShowCandidate(752011, "The Ninth Bell", 2013, 1), new ShowCandidate(752012, "The Ninth Bell", 2013, 1)]), Read);
        TmdbDataAgePolicy.RefreshWay(searched.Tmdb).ShouldBe(TmdbRefreshWay.Search);
        searched.TmdbDataObtainedAtUtc.ShouldBe(Read);
        searched.RemoveTmdbData(Read.AddYears(1)).ShouldBeTrue();
        (searched.MatchState, searched.Candidates.Count).ShouldBe((ShowMatchState.Unchecked, 0));

        var rejected = TrackedFilm.Track("Wolvenmoor", 2008, Created);
        rejected.ApplyAutomaticMatch(new ShowMatchDecision(ShowMatchState.Matched, new ShowCandidate(731008, "Wolvenmoor", 2008, 1), []), Created);
        rejected.Reject(Read);
        (rejected.HoldsTmdbData, TmdbDataAgePolicy.RefreshWay(rejected.Tmdb)).ShouldBe((false, TmdbRefreshWay.None));
        rejected.RemoveTmdbData(Read.AddYears(1)).ShouldBeFalse();
        (rejected.MatchState, rejected.MatchSource).ShouldBe((ShowMatchState.NeedsConfirmation, LinkSource.Owner));
    }

    [Fact]
    public void Unlinking_a_film_drops_its_runtime_with_its_series()
    {
        var film = TrackedFilm.Track("Kestrel Point", 1988, Created);
        film.ApplyAutomaticMatch(new ShowMatchDecision(ShowMatchState.Matched, new ShowCandidate(640101, "Kestrel Point", 1988, 1), []), Created);
        film.ApplyDetails(new FilmReference(640101, "Kestrel Point", null, 640100, "Kestrel Point Collection", 132), Read);

        film.MarkNotListed(Read);

        (film.RuntimeMinutes, film.CollectionId, film.CollectionName).ShouldBe(((int?)null, (int?)null, (string?)null));
    }

    [Fact]
    public void Removing_a_series_data_keeps_its_id_and_the_users_ignores_and_a_new_read_brings_it_back()
    {
        var collection = FilmCollection.Read(new CollectionReference(640100, "Kestrel Point Collection",
            [new CollectionPart(640101, "Kestrel Point", new DateOnly(1988, 7, 15)), new CollectionPart(640103, "Kestrel Point: Last Light", new DateOnly(1995, 5, 19))]), Read);
        collection.SetPartIgnored(640103, ignored: true);
        collection.TmdbDataObtainedAtUtc.ShouldBe(Read);

        collection.RemoveTmdbData(Read.AddMonths(7)).ShouldBeTrue();

        (collection.Name, collection.Parts.Count, collection.ExternalId, collection.IgnoredParts.Single()).ShouldBe((string.Empty, 0, "640100", "640103"));
        (collection.HoldsTmdbData, collection.TmdbDataRemovedAtUtc).ShouldBe((false, (DateTime?)Read.AddMonths(7)));
        FilmSeriesPolicy.IsStale(collection, checkAll: false, Read.AddMonths(7)).ShouldBeTrue("read again at the next check");
        collection.RemoveTmdbData(Read.AddMonths(8)).ShouldBeFalse();

        collection.Apply(new CollectionReference(640100, "Kestrel Point Collection", [new CollectionPart(640101, "Kestrel Point", null)]), Read.AddMonths(8));
        (collection.Name, collection.TmdbDataRemovedAtUtc).ShouldBe(("Kestrel Point Collection", (DateTime?)null));
    }

    [Theory]
    [InlineData(80.0, 100.0, false, 100.0)] // still 20 % short of the new runtime
    [InlineData(80.0, 85.0, false, null)] // TMDB's runtime changed: the length no longer differs
    [InlineData(20.0, 45.0, true, 45.0)] // an episode under 70 %
    [InlineData(40.0, 45.0, true, null)]
    public void A_length_finding_is_judged_again_with_the_new_runtime(double minutes, double runtime, bool episode, double? expected)
    {
        var finding = new HealthFinding(HealthFindingKind.LengthDiffers, HealthSeverity.Warning, Value: minutes, Expected: 120);

        FileHealthPolicy.ReviseLength(finding, runtime, episode)?.Expected.ShouldBe(expected);
        (FileHealthPolicy.ReviseLength(finding, runtime, episode) is null).ShouldBe(expected is null);
        FileHealthPolicy.ReviseLength(finding, null, episode).ShouldBeNull("gone with TMDB's data");
        var other = new HealthFinding(HealthFindingKind.NoSeekIndex, HealthSeverity.Warning);
        FileHealthPolicy.ReviseLength(other, null, episode).ShouldBe(other);
    }

    [Fact]
    public void A_health_record_drops_or_updates_only_its_length_finding_and_keeps_the_rest()
    {
        var record = FileHealthRecord.Start(MediaFileId.New(), MediaItemId.New());
        var checkedAt = new DateTime(2026, 10, 20, 9, 0, 0, DateTimeKind.Utc);
        record.Record(
            [new HealthFinding(HealthFindingKind.LengthDiffers, HealthSeverity.Warning, Value: 61.5, Expected: 92), new HealthFinding(HealthFindingKind.NoSeekIndex, HealthSeverity.Warning)],
            1_000, checkedAt, HealthCheckLevel.Quick, checkedAt);
        record.SetIgnored(HealthFindingKind.LengthDiffers, ignore: true);

        record.ReviseLength(92, isEpisode: false).ShouldBeFalse("the same runtime changes nothing");
        record.ReviseLength(95, isEpisode: false).ShouldBeTrue();
        record.Findings.Single(f => f.Kind == HealthFindingKind.LengthDiffers).Expected.ShouldBe(95);

        record.ReviseLength(null, isEpisode: false).ShouldBeTrue();
        record.Findings.ShouldHaveSingleItem().Kind.ShouldBe(HealthFindingKind.NoSeekIndex);
        record.Ignored.ShouldBe([HealthFindingKind.LengthDiffers], "the user's ignore stays");
        record.CheckedAtUtc.ShouldBe(checkedAt);
        record.ReviseLength(null, isEpisode: false).ShouldBeFalse();
    }
}
