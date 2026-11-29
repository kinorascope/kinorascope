using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Collection;

/// <summary>Series completeness: gap policy, title matching, refresh policy and the user's decisions.</summary>
public sealed class CollectionTests
{
    private static readonly DateOnly Today = new(2026, 10, 6);
    private static readonly DateTime Now = new(2026, 10, 6, 12, 0, 0, DateTimeKind.Utc);

    private static ReferenceEpisode Ep(int season, int number, string? airDate = "2020-01-01", int? runtime = 45) =>
        new(season, number, airDate is null ? null : DateOnly.Parse(airDate, System.Globalization.CultureInfo.InvariantCulture), runtime, $"Episode {number}");

    private static OwnedEpisode Own(int season, int number, double minutes = 45, int? last = null) => new(season, number, last ?? number, minutes * 60);

    private static List<ReferenceEpisode> Seasons(int seasons, int episodes) =>
        [.. Enumerable.Range(1, seasons).SelectMany(s => Enumerable.Range(1, episodes).Select(e => Ep(s, e)))];

    [Fact]
    public void Complete_show_has_no_gaps()
    {
        var gaps = SeriesGapPolicy.Evaluate([.. Enumerable.Range(1, 4).Select(e => Own(1, e))], Seasons(1, 4), [], Today);

        gaps.IsComplete.ShouldBeTrue();
        (gaps.AiredEpisodes, gaps.OwnedAiredEpisodes).ShouldBe((4, 4));
    }

    [Fact]
    public void Seasons_after_the_last_owned_one_are_new_and_earlier_ones_missing()
    {
        // Owner has seasons 1 and 3 of a show with 4 aired seasons: S02 missing, S04 new.
        var owned = new[] { 1, 3 }.SelectMany(s => Enumerable.Range(1, 3).Select(e => Own(s, e))).ToList();

        var gaps = SeriesGapPolicy.Evaluate(owned, Seasons(4, 3), [], Today);

        gaps.MissingSeasons.Select(s => s.Season).ShouldBe([2]);
        gaps.NewSeasons.Select(s => s.Season).ShouldBe([4]);
        gaps.NewSeasons[0].AiredEpisodes.ShouldBe(3);
        gaps.MissingEpisodeCount.ShouldBe(6);
        gaps.IsComplete.ShouldBeFalse();
    }

    [Fact]
    public void Missing_episodes_inside_a_season_and_at_its_end_are_listed()
    {
        var gaps = SeriesGapPolicy.Evaluate([Own(1, 1), Own(1, 3)], Seasons(1, 5), [], Today);

        gaps.MissingEpisodes.Select(e => e.Code).ShouldBe(["S01E02", "S01E04", "S01E05"]);
    }

    [Fact]
    public void Unaired_and_undated_episodes_are_announced_not_missing()
    {
        List<ReferenceEpisode> reference = [Ep(1, 1), Ep(1, 2, "2026-12-01"), Ep(1, 3, null)];

        var gaps = SeriesGapPolicy.Evaluate([Own(1, 1)], reference, [], Today);

        gaps.IsComplete.ShouldBeTrue();
        gaps.AnnouncedEpisodes.ShouldBe(2);
    }

    [Fact]
    public void A_multi_episode_file_covers_its_range()
    {
        var gaps = SeriesGapPolicy.Evaluate([Own(1, 1, 90, last: 2), Own(1, 3)], Seasons(1, 3), [], Today);

        gaps.IsComplete.ShouldBeTrue();
        gaps.ProbablyInDoubleFile.ShouldBeEmpty();
    }

    [Fact]
    public void An_episode_after_a_double_length_file_is_probably_inside_it()
    {
        // A two-part pilot named E01 (90 min) — E02 is not missing; E04 after a normal E03 is.
        var gaps = SeriesGapPolicy.Evaluate([Own(1, 1, 88), Own(1, 3, 44), Own(1, 5, 44)], Seasons(1, 5), [], Today);

        gaps.ProbablyInDoubleFile.Select(e => e.Code).ShouldBe(["S01E02"]);
        gaps.MissingEpisodes.Select(e => e.Code).ShouldBe(["S01E04"]);
        gaps.OwnedAiredEpisodes.ShouldBe(4);
    }

    [Fact]
    public void A_double_length_runtime_recorded_on_the_first_part_does_not_hide_the_double()
    {
        // Real TMDB data: a sitcom's S06E15 has runtime 45 in a 22-minute season, the file of that episode lasts 45.6 min.
        List<ReferenceEpisode> reference = [.. Enumerable.Range(1, 17).Select(n => Ep(1, n, runtime: n == 15 ? 45 : 22))];
        List<OwnedEpisode> owned = [.. Enumerable.Range(1, 17).Where(n => n != 16).Select(n => Own(1, n, n == 15 ? 45.6 : 22))];

        var gaps = SeriesGapPolicy.Evaluate(owned, reference, [], Today);

        gaps.ProbablyInDoubleFile.Select(e => e.Code).ShouldBe(["S01E16"]);
        gaps.MissingEpisodes.ShouldBeEmpty();
    }

    [Fact]
    public void Double_length_rule_falls_back_to_the_owned_median_without_runtimes()
    {
        List<ReferenceEpisode> reference = [.. Enumerable.Range(1, 6).Select(n => Ep(1, n, runtime: null))];
        List<OwnedEpisode> owned = [Own(1, 1, 22), Own(1, 2, 44), Own(1, 4, 22), Own(1, 5, 22), Own(1, 6, 22)];

        SeriesGapPolicy.Evaluate(owned, reference, [], Today).ProbablyInDoubleFile.Select(e => e.Code).ShouldBe(["S01E03"]);
    }

    [Fact]
    public void Ignored_seasons_and_episodes_are_left_out()
    {
        List<GapIgnore> ignores =
        [
            new(GapIgnoreScope.Season, 3, null, "not interested", Now),
            new(GapIgnoreScope.Episode, 1, 2, null, Now),
        ];

        var gaps = SeriesGapPolicy.Evaluate([Own(1, 1), Own(1, 3)], Seasons(3, 3), ignores, Today);

        gaps.MissingEpisodes.ShouldBeEmpty();
        gaps.NewSeasons.Select(s => s.Season).ShouldBe([2]);
        gaps.IgnoredCount.ShouldBe(4);
    }

    [Fact]
    public void No_reference_data_means_no_gaps()
    {
        SeriesGapPolicy.Evaluate([Own(1, 1)], [], [], Today).ShouldBeSameAs(SeriesGaps.None);
    }

    [Fact]
    public void Local_check_finds_gaps_between_owned_seasons_and_episodes_only()
    {
        // A show not listed in TMDB (e.g. an old local children's series): S02 missing between S01 and S03, S01E03 missing before E04; nothing after.
        List<OwnedEpisode> owned = [Own(1, 1), Own(1, 2), Own(1, 4), Own(3, 1)];

        var gaps = SeriesGapPolicy.EvaluateLocal(owned, []);

        gaps.IsLocalOnly.ShouldBeTrue();
        gaps.MissingSeasons.Select(s => s.Season).ShouldBe([2]);
        gaps.MissingEpisodes.Select(e => e.Code).ShouldBe(["S01E03"]);
        gaps.MissingEpisodes[0].AirDate.ShouldBeNull("no invented air dates");
        gaps.NewSeasons.ShouldBeEmpty();
        SeriesGapPolicy.EvaluateLocal(owned, [new GapIgnore(GapIgnoreScope.Season, 2, null, null, Now)]).MissingSeasons.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Starlane - Harbour Nine", "Starlane: Harbour Nine", 1.0)]
    [InlineData("Copper Lantern", "The Copper Lantern", 1.0)]
    [InlineData("Bors Ulmatek", "Borś Ulmątek", 1.0)]
    [InlineData("Mira & Tobias - The Odd Voyages Of Captain Fern", "Mira and Tobias: The Odd Voyages of Captain Fern", 1.0)]
    public void Titles_are_normalised_before_comparing(string catalogue, string reference, double expected)
    {
        ShowMatchPolicy.Similarity(catalogue, reference).ShouldBe(expected);
    }

    [Fact]
    public void A_clear_title_and_year_match_is_accepted()
    {
        List<ShowSearchHit> hits = [Hit(1, "Brackwater", 2022), Hit(2, "Brackwater Nights: The Series", 2014)];

        var decision = ShowMatchPolicy.Decide("Brackwater", 2022, hits);

        decision.State.ShouldBe(ShowMatchState.Matched);
        decision.Match!.ExternalId.ShouldBe(1);
    }

    [Fact]
    public void A_renamed_show_contained_in_the_folder_title_is_accepted()
    {
        ShowMatchPolicy.Decide("Fenwick M.D", 2004, [Hit(1408, "Fenwick", 2004)]).State.ShouldBe(ShowMatchState.Matched);
    }

    [Fact]
    public void A_same_year_companion_series_makes_the_match_ambiguous()
    {
        // The TVmaze probe matched a show to its web companion series "… Kino" of the same year — the user decides instead.
        List<ShowSearchHit> hits = [Hit(10, "XRQ Starlane Drift Kino", 2009), Hit(11, "Starlane Drift", 2009)];

        var decision = ShowMatchPolicy.Decide("XRQ Starlane Drift", 2009, hits);

        decision.State.ShouldBe(ShowMatchState.NeedsConfirmation);
        decision.Candidates.Select(c => c.ExternalId).ShouldBe([10, 11], ignoreOrder: true);
    }

    [Fact]
    public void A_wrong_year_or_no_hit_is_never_accepted()
    {
        ShowMatchPolicy.Decide("Marrowgate", 2017, [Hit(5, "Marrowgate", 2002)]).State.ShouldBe(ShowMatchState.NeedsConfirmation);
        ShowMatchPolicy.Decide("Tumblewick", 1982, []).State.ShouldBe(ShowMatchState.NotFound);
        ShowMatchPolicy.Decide("Vellmoor - Inside The Flood", 2026, [Hit(7, "Disaster: The Vellmoor Flood", 2026)]).State
            .ShouldBe(ShowMatchState.NeedsConfirmation, "a weak title similarity waits for the user");
    }

    [Fact]
    public void User_decisions_survive_automatic_checks()
    {
        var show = TrackedShow.Track(LibraryId.New(), "XRQ Starlane Drift", 2009, Now);
        show.Confirm(11, "Starlane Drift", Now);

        show.ApplyAutomaticMatch(new ShowMatchDecision(ShowMatchState.Matched, new ShowCandidate(10, "Kino", 2009, 0.9), []), Now).ShouldBeFalse();

        show.MatchState.ShouldBe(ShowMatchState.Confirmed);
        show.ExternalId.ShouldBe(11);
        show.MarkNotListed(Now);
        show.ApplyAutomaticMatch(new ShowMatchDecision(ShowMatchState.Matched, new ShowCandidate(10, "Kino", 2009, 0.9), []), Now).ShouldBeFalse();
        show.MatchState.ShouldBe(ShowMatchState.NotListed);
    }

    [Fact]
    public void Reference_data_is_replaced_on_refresh_and_cleared_when_the_link_changes()
    {
        var show = TrackedShow.Track(LibraryId.New(), "Brackwater", 2022, Now);
        show.ApplyAutomaticMatch(new ShowMatchDecision(ShowMatchState.Matched, new ShowCandidate(1, "Brackwater", 2022, 1), []), Now);
        show.ApplyReference(new ShowReference(1, "BRACKWATER", "tt9300417", ShowStatus.Running, null, null, new NextEpisodeInfo(5, 1, null, null),
            [Ep(1, 1), Ep(0, 1), Ep(1, 2)]), Now);

        show.Episodes.Count.ShouldBe(2, "specials are not stored");
        show.Status.ShouldBe(ShowStatus.Running);
        Should.Throw<DomainException>(() => show.ApplyReference(new ShowReference(2, "Other", null, ShowStatus.Ended, null, null, null, []), Now));

        show.Confirm(2, "Other", Now);
        show.Episodes.ShouldBeEmpty();
        show.CheckedAtUtc.ShouldBeNull("a new link needs a new check");
    }

    [Fact]
    public void Gap_ignores_can_be_added_and_withdrawn()
    {
        var show = TrackedShow.Track(LibraryId.New(), "Quillby", 2004, Now);
        show.IgnoreGap(3, null, "never aired", Now);
        show.IgnoreGap(2, 13, null, Now);
        show.IgnoreGap(2, 13, "again", Now);

        show.Ignores.Count.ShouldBe(2, "the same entry is replaced, not duplicated");
        show.RemoveGapIgnore(3, null, Now);
        show.Ignores.ShouldHaveSingleItem().Episode.ShouldBe(13);
    }

    [Fact]
    public void Running_shows_are_checked_every_time_and_ended_ones_after_half_a_year()
    {
        var running = Linked(ShowStatus.Running, Now.AddDays(-1));
        var ended = Linked(ShowStatus.Ended, Now.AddDays(-30));
        var oldEnded = Linked(ShowStatus.Ended, Now.AddDays(-200));
        var waiting = TrackedShow.Track(LibraryId.New(), "XRQ", 2009, Now);
        waiting.ApplyAutomaticMatch(new ShowMatchDecision(ShowMatchState.NeedsConfirmation, null, []), Now);

        ShowRefreshPolicy.IsDue(TrackedShow.Track(LibraryId.New(), "New", 2020, Now), null, false, Now).ShouldBeTrue();
        ShowRefreshPolicy.IsDue(running, running.Tmdb, false, Now).ShouldBeTrue();
        ShowRefreshPolicy.IsDue(ended, ended.Tmdb, false, Now).ShouldBeFalse();
        ShowRefreshPolicy.IsDue(ended, ended.Tmdb, true, Now).ShouldBeTrue();
        ShowRefreshPolicy.IsDue(oldEnded, oldEnded.Tmdb, false, Now).ShouldBeTrue();
        ShowRefreshPolicy.IsDue(waiting, waiting.Tmdb, true, Now).ShouldBeFalse("it waits for the user");
        running.SetIgnored(true, null, Now);
        ShowRefreshPolicy.IsDue(running, running.Tmdb, true, Now).ShouldBeFalse();
    }

    private static TrackedShow Linked(ShowStatus status, DateTime checkedAt)
    {
        var show = TrackedShow.Track(LibraryId.New(), "Show", 2020, checkedAt);
        show.ApplyAutomaticMatch(new ShowMatchDecision(ShowMatchState.Matched, new ShowCandidate(1, "Show", 2020, 1), []), checkedAt);
        show.ApplyReference(new ShowReference(1, "Show", null, status, null, null, null, [Ep(1, 1)]), checkedAt);
        return show;
    }

    private static ShowSearchHit Hit(int id, string name, int year) => new(id, name, null, new DateOnly(year, 1, 1));
}
