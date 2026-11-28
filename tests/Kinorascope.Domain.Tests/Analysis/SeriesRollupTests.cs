using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Analysis;

public sealed class SeriesRollupTests
{
    [Fact]
    public void Season_is_min_and_average_of_analysed_episodes_and_series_is_average_of_seasons()
    {
        var episodes = new[]
        {
            Episode("Maple Court", 1, 6.0), Episode("Maple Court", 1, 5.0), Episode("Maple Court", 1, null), // not sampled
            Episode("Maple Court", 2, 3.1), Episode("Maple Court", 2, 4.0),
            Episode("Maple Court", 3, null),
            Episode("Cobalt Cipher", 1, 7.4),
        };

        var rollups = SeriesRollupPolicy.Compute(episodes);

        rollups.Select(r => r.Show).ShouldBe(["Cobalt Cipher", "Maple Court"]);
        var mapleCourt = rollups[1];
        mapleCourt.Seasons.Count.ShouldBe(3);
        var s1 = mapleCourt.Seasons[0];
        (s1.Episodes, s1.Analysed, s1.Minimum, s1.Average).ShouldBe((3, 2, QualityScore.From(5.0), QualityScore.From(5.5)));
        var s2 = mapleCourt.Seasons[1];
        (s2.Minimum, s2.Average).ShouldBe((QualityScore.From(3.1), QualityScore.From(3.6)));
        mapleCourt.Seasons[2].Average.ShouldBeNull();
        mapleCourt.Average.ShouldBe(QualityScore.From(4.6), "average of 5.5 and 3.6 → 4.55 → 4.6 (unanalysed season 3 ignored)");
        mapleCourt.WorstSeason.ShouldBe(s2);
    }

    [Fact]
    public void A_show_without_analysed_episodes_has_no_scores()
    {
        var rollup = SeriesRollupPolicy.Compute([Episode("X", 1, null)]).Single();

        rollup.Average.ShouldBeNull();
        rollup.WorstSeason.ShouldBeNull();
        rollup.Seasons.Single().Analysed.ShouldBe(0);
    }

    private static EpisodeScore Episode(string show, int season, double? score) =>
        new(MediaItemId.New(), show, 1994, season, score is { } s ? QualityScore.From(s) : null);
}
