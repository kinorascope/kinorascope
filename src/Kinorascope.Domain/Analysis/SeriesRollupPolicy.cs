using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Analysis;

/// <summary>The final score of one episode as seen by the series roll-up.</summary>
/// <param name="ItemId">The episode item.</param>
/// <param name="Show">Show title.</param>
/// <param name="ShowYear">Show year, if known.</param>
/// <param name="Season">Season number (0 when unknown).</param>
/// <param name="FinalScore">Final score, or <see langword="null"/> when the episode is not analysed (e.g. not sampled).</param>
public sealed record EpisodeScore(MediaItemId ItemId, string Show, int? ShowYear, int Season, QualityScore? FinalScore);

/// <summary>Roll-up of one season.</summary>
/// <param name="Show">Show title.</param>
/// <param name="ShowYear">Show year.</param>
/// <param name="Season">Season number.</param>
/// <param name="Episodes">Episodes in the catalogue.</param>
/// <param name="Analysed">Analysed (scored) episodes.</param>
/// <param name="Minimum">Lowest final score of the analysed episodes.</param>
/// <param name="Average">Average final score of the analysed episodes.</param>
public sealed record SeasonRollup(string Show, int? ShowYear, int Season, int Episodes, int Analysed, QualityScore? Minimum, QualityScore? Average);

/// <summary>Roll-up of one show.</summary>
/// <param name="Show">Show title.</param>
/// <param name="ShowYear">Show year.</param>
/// <param name="Seasons">Seasons in order.</param>
/// <param name="Average">Average of the season averages.</param>
/// <param name="WorstSeason">The season with the lowest minimum (then the lowest average).</param>
public sealed record SeriesRollup(string Show, int? ShowYear, IReadOnlyList<SeasonRollup> Seasons, QualityScore? Average, SeasonRollup? WorstSeason);

/// <summary>
/// Series roll-up: season score = minimum and average of its analysed episodes; series score = average of the
/// seasons; the worst season is highlighted. Episodes left out by sampling do not count. Pure.
/// </summary>
public static class SeriesRollupPolicy
{
    /// <summary>Computes the roll-ups of every show.</summary>
    /// <param name="episodes">The episodes.</param>
    /// <returns>The roll-ups ordered by show.</returns>
    public static IReadOnlyList<SeriesRollup> Compute(IEnumerable<EpisodeScore> episodes)
    {
        ArgumentNullException.ThrowIfNull(episodes);
        return episodes
            .GroupBy(e => (Show: e.Show, e.ShowYear))
            .Select(show =>
            {
                var seasons = show
                    .GroupBy(e => e.Season)
                    .OrderBy(g => g.Key)
                    .Select(season =>
                    {
                        var scores = season.Where(e => e.FinalScore is not null).Select(e => e.FinalScore!.Value).ToList();
                        return new SeasonRollup(
                            show.Key.Show, show.Key.ShowYear, season.Key, season.Count(), scores.Count,
                            scores.Count == 0 ? null : scores.Min(),
                            scores.Count == 0 ? null : AverageOf(scores));
                    })
                    .ToList();
                var analysed = seasons.Where(s => s.Average is not null).ToList();
                var average = analysed.Count == 0 ? (QualityScore?)null : AverageOf(analysed.Select(s => s.Average!.Value).ToList());
                var worst = analysed.OrderBy(s => s.Minimum!.Value).ThenBy(s => s.Average!.Value).FirstOrDefault();
                return new SeriesRollup(show.Key.Show, show.Key.ShowYear, seasons, average, worst);
            })
            .OrderBy(s => s.Show, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Average in whole tenths, rounded half away from zero (3.1 and 4.0 → 3.6; no binary floating-point drift).</summary>
    private static QualityScore AverageOf(IReadOnlyList<QualityScore> scores) =>
        QualityScore.FromTenths((int)Math.Round(scores.Average(s => (double)s.Tenths), MidpointRounding.AwayFromZero));
}
