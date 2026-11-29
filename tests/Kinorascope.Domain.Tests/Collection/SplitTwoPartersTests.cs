using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Collection;

/// <summary>
/// A reference that numbers each half of a two-part episode on its own (TVmaze) against the user's files numbered as one (17 false
/// gaps on a real catalogue), and the link that answers for a show among several services.
/// </summary>
public sealed class SplitTwoPartersTests
{
    private static readonly DateOnly Today = new(2026, 11, 29);

    [Fact]
    public void A_double_length_file_covers_two_numbers_and_the_later_files_move_up()
    {
        var files = new NumberedEpisodes([File(1, 88), File(2, 44), File(3, 44), File(4, 44), File(5, 44)], 0);
        var reference = Season(6, runtime: 44);

        var numbered = EpisodeNumberingPolicy.FollowSplitTwoParters(files, reference);

        numbered.Episodes.Select(e => (e.FirstNumber, e.LastNumber)).ShouldBe([(1, 2), (3, 3), (4, 4), (5, 5), (6, 6)]);
        SeriesGapPolicy.Evaluate(numbered.Episodes, reference, [], Today).IsComplete.ShouldBeTrue();
        SeriesGapPolicy.Evaluate(files.Episodes, reference, [], Today).MissingEpisodes.Select(e => e.Code).ShouldBe(["S01E06"], "the false gap at the season's end");
    }

    [Fact]
    public void A_slot_runtime_does_not_hide_a_double_file_and_files_that_skip_the_second_half_do_not_move()
    {
        // TVmaze gives a sitcom's 30-minute slot; the files are 24 minutes, the double one 47.9 (< 1.6 × 30). The user numbered the halves as
        // two already (episode 16 double, then 18): 16 holds 17, nothing moves.
        var files = new NumberedEpisodes([File(15, 24), File(16, 47.9), File(18, 24), File(19, 24)], 0);
        var numbered = EpisodeNumberingPolicy.FollowSplitTwoParters(files, Season(19, runtime: 30));

        numbered.Episodes.Select(e => (e.FirstNumber, e.LastNumber)).ShouldBe([(15, 15), (16, 17), (18, 18), (19, 19)]);
    }

    [Fact]
    public void Nothing_moves_without_a_double_file_or_when_the_files_already_reach_the_seasons_end()
    {
        var single = new NumberedEpisodes([File(1, 44), File(2, 44), File(4, 44)], 0);
        EpisodeNumberingPolicy.FollowSplitTwoParters(single, Season(4, 44)).Episodes.Select(e => e.FirstNumber).ShouldBe([1, 2, 4], "a real gap stays");

        var full = new NumberedEpisodes([File(1, 88), File(2, 44), File(3, 44)], 0);
        EpisodeNumberingPolicy.FollowSplitTwoParters(full, Season(3, 44)).Episodes.Select(e => (e.FirstNumber, e.LastNumber))
            .ShouldBe([(1, 1), (2, 2), (3, 3)], "the files reach the last number: the long file is one episode");
    }

    [Fact]
    public void The_first_service_in_the_order_that_has_the_show_answers()
    {
        var now = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        var show = TrackedShow.Track(LibraryId.New(), "Example Show", 2019, now);
        show.ApplyAutomaticMatch(ServiceId.Tmdb, new ShowMatchDecision(ShowMatchState.NotFound, null, []), now);
        show.ApplyCrosswalk(ServiceId.TvMaze, new ShowSearchHit(4101, "Example Show", null, new DateOnly(2019, 3, 1)), now).ShouldBeTrue();

        show.AnsweringLink([ServiceId.Tmdb, ServiceId.TvMaze])!.Service.ShouldBe(ServiceId.TvMaze, "TMDB did not find it");
        show.AnsweringLink([ServiceId.Tmdb])!.Service.ShouldBe(ServiceId.Tmdb, "only TMDB on: its not-found link");
        show.LinkAt(ServiceId.TvMaze)!.Source.ShouldBe(LinkSource.Crosswalk);

        show.Confirm(ServiceId.TvMaze, 4102, "Example Show (2019)", now);
        show.ApplyCrosswalk(ServiceId.TvMaze, new ShowSearchHit(4101, "Example Show", null, null), now).ShouldBeFalse("the user's decision stays");
    }

    private static OwnedEpisode File(int number, double minutes) => new(1, number, number, minutes * 60.0);

    private static List<ReferenceEpisode> Season(int episodes, int runtime) =>
        [.. Enumerable.Range(1, episodes).Select(n => new ReferenceEpisode(1, n, new DateOnly(2019, 3, n), runtime, $"Episode {n}"))];
}
