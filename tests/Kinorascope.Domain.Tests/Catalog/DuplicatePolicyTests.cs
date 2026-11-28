using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Catalog;

/// <summary>Duplicates in the catalogue — the cases of a real catalogue.</summary>
public sealed class DuplicatePolicyTests
{
    private static DuplicateCandidate Film(
        string library, string title, int? year, double? score = null, int height = 1080, string codec = "h264", long bytes = 5_000_000_000,
        string? edition = null, UserVerdictKind? verdict = null) =>
        new(MediaItemId.New(), library, MediaItemKind.Movie, title, year, edition, null, null, null, $@"F:\{library}\{title} ({year})", [$"{title}.mkv"], bytes,
            height * 16 / 9, height, null, codec, score is { } value ? QualityScore.From(value) : null, null, verdict);

    private static DuplicateCandidate Episode(string show, int season, int episode, int? end = null, double? score = null, string file = "e.mkv", long bytes = 400_000_000) =>
        new(MediaItemId.New(), "Series", MediaItemKind.Episode, show, 2015, null, season, episode, end, $@"E:\Series\{show}\Season {season:00}", [file], bytes,
            1280, 720, null, "h264", score is { } value ? QualityScore.From(value) : null, null, null);

    [Fact]
    public void The_same_film_in_divx_and_hd_keeps_the_better_copy_and_the_other_could_go()
    {
        var divx = Film("Movies DivX", "Crooked Errands", 2005, 3.6, 272, "mpeg4", 430_000_000);
        var hd = Film("Movies HD", "Crooked Errands", 2005, 6.5, 1080, "h264", 5_980_000_000);

        var group = DuplicatePolicy.Find([divx, hd]).ShouldHaveSingleItem();

        group.Match.ShouldBe(DuplicateMatch.SameFilm);
        group.Copies.Select(copy => (copy.Item, copy.Role)).ShouldBe([(hd, DuplicateRole.Keep), (divx, DuplicateRole.CouldGo)]);
        group.FreeableBytes.ShouldBe(430_000_000);
        group.Key.ShouldBe("film|crooked errands|2005");
    }

    [Fact]
    public void Different_editions_and_titles_a_year_apart_get_no_recommendation_and_remakes_are_no_duplicates()
    {
        var concert = Film("Movies HD", "Aria Vantell - Live in Lisbon", 2017, 8.0, 2160, "hevc", 83_000_000_000, edition: "4k");
        var concert1080 = Film("Movies HD", "Aria Vantell - Live in Lisbon", 2017, 8.0, 1080, "hevc", 6_450_000_000);
        var kestrelRun2008 = Film("Movies DivX", "Kestrel Run", 2008);
        var kestrelRun2009 = Film("Movies DivX", "Kestrel Run", 2009);
        var lampwick = Film("Movies DivX", "Lampwick", 1992);
        var lampwick2019 = Film("Movies HD", "Lampwick", 2019);

        var groups = DuplicatePolicy.Find([concert, concert1080, kestrelRun2008, kestrelRun2009, lampwick, lampwick2019]);

        groups.Select(group => group.Match).ShouldBe([DuplicateMatch.DifferentEditions, DuplicateMatch.Possible]);
        groups.SelectMany(group => group.Copies).ShouldAllBe(copy => copy.Role == DuplicateRole.None);
        groups[0].FreeableBytes.ShouldBe(0);
        groups[1].Copies.Select(copy => copy.Item).ShouldBe([kestrelRun2008, kestrelRun2009]);
        groups[1].Key.ShouldBe("possible|kestrel run|2008|2009");
    }

    [Fact]
    public void Episodes_twice_in_a_season_are_grouped_also_a_double_episode_with_its_second_half()
    {
        // One show: S03E04 as .avi and .mp4; a double episode E05-E06 next to a single E06.
        var avi = Episode("Cartelia", 3, 4, score: 4.1, file: "S3E04 - Long Shadows.avi", bytes: 650_000_000);
        var mp4 = Episode("Cartelia", 3, 4, score: 6.2, file: "S3E04 - Long Shadows.mp4", bytes: 370_000_000);
        var single = Episode("Cartelia", 3, 3);
        var doubleEpisode = Episode("Cartelia", 3, 5, end: 6, score: 5.0);
        var second = Episode("Cartelia", 3, 6, score: 6.0);
        var otherSeason = Episode("Cartelia", 2, 4);

        var groups = DuplicatePolicy.Find([avi, mp4, single, doubleEpisode, second, otherSeason]);

        groups.Count.ShouldBe(2);
        groups.ShouldAllBe(group => group.Match == DuplicateMatch.SameEpisode);
        var longShadows = groups.Single(group => group.Key == "episode|cartelia|3|4");
        longShadows.Copies.Select(copy => (copy.Item, copy.Role)).ShouldBe([(mp4, DuplicateRole.Keep), (avi, DuplicateRole.CouldGo)]);
        var overlap = groups.Single(group => group.Key == "episode|cartelia|3|5");
        overlap.Copies.Select(copy => copy.Item).ShouldBe([doubleEpisode, second], ignoreOrder: true);
        overlap.Copies.ShouldAllBe(copy => copy.Role == DuplicateRole.None); // the double episode alone holds E05: no recommendation
        groups[0].FreeableBytes.ShouldBeGreaterThanOrEqualTo(groups[1].FreeableBytes); // the most space first
    }

    [Theory]
    [InlineData("The Quillwright", "Quillwright, The")]
    [InlineData("The Quillwright", "Quillwright")]
    [InlineData("Rosélie", "Roselie")]
    [InlineData("Salt & Cinder", "Salt and Cinder")]
    [InlineData("Elev3n Doors: Director's Cut", "Elev3n Doors - Director's Cut")]
    public void Spellings_of_one_title_give_one_key(string a, string b) =>
        DuplicatePolicy.TitleKey(a).ShouldBe(DuplicatePolicy.TitleKey(b));

    [Fact]
    public void The_user_s_verdict_counts_before_the_score_then_picture_codec_and_size()
    {
        var toReplace = Film("Movies HD", "Emberfall", 1995, 8.0, verdict: UserVerdictKind.ToReplace);
        var worse = Film("Movies DivX", "Emberfall", 1995, 5.0, 480, "mpeg4");
        DuplicatePolicy.Find([toReplace, worse]).Single().First.ShouldBe(worse);

        var small = Film("Movies DivX", "Emberfall", 1995, 7.0, 720);
        var large = Film("Movies HD", "Emberfall", 1995, 7.0, 1080);
        DuplicatePolicy.Find([small, large]).Single().First.ShouldBe(large);

        var h264 = Film("Movies HD", "Emberfall", 1995, 7.0, 1080, "h264", 9_000_000_000);
        var hevc = Film("Movies HD", "Emberfall", 1995, 7.0, 1080, "hevc", 3_000_000_000);
        DuplicatePolicy.Find([h264, hevc]).Single().First.ShouldBe(hevc);

        var unscored = Film("Movies HD", "Emberfall", 1995, null, 2160);
        var scored = Film("Movies DivX", "Emberfall", 1995, 3.0, 480);
        DuplicatePolicy.Find([unscored, scored]).Single().First.ShouldBe(scored);
    }

    [Fact]
    public void A_kept_group_stays_hidden_only_while_the_same_copies_exist()
    {
        var a = Film("Movies HD", "Aria Vantell - Live in Lisbon", 2017, edition: "4k");
        var b = Film("Movies HD", "Aria Vantell - Live in Lisbon", 2017);
        var group = DuplicatePolicy.Find([a, b]).Single();
        var kept = DuplicateIgnore.Keep(group, new DateTime(2026, 10, 19, 12, 0, 0, DateTimeKind.Utc));

        kept.Covers(group).ShouldBeTrue();
        kept.Covers(DuplicatePolicy.Find([b, a]).Single()).ShouldBeTrue(); // order does not matter
        var c = Film("Movies DivX", "Aria Vantell - Live in Lisbon", 2017);
        kept.Covers(DuplicatePolicy.Find([a, b, c]).Single()).ShouldBeFalse();
        DuplicatePolicy.CodecGeneration("hevc").ShouldBeGreaterThan(DuplicatePolicy.CodecGeneration("h264"));
    }

    [Fact]
    public void Two_shows_of_the_same_title_and_different_years_are_no_duplicates()
    {
        var original = Episode("Harbour Street", 1, 1) with { Year = 1990 };
        var remake = Episode("Harbour Street", 1, 1) with { Year = 2019 };
        var remakeCopy = Episode("Harbour Street", 1, 1, file: "e.mp4") with { Year = 2019 };

        var groups = DuplicatePolicy.Find([original, remake, remakeCopy]);

        groups.Single().Copies.Select(copy => copy.Item).ShouldBe([remake, remakeCopy], ignoreOrder: true);
        groups.Single().Key.ShouldEndWith("|2019");
    }
}
