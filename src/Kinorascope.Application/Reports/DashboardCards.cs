using System.Globalization;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Reports;

/// <summary>One group of an own dashboard card.</summary>
/// <param name="Key">The group's key: an enum name, a library or codec name, a decade (<c>1990</c>), a score band (<c>7</c>), or
/// <see cref="DashboardCards.NoValue"/> for titles without the value, <see cref="DashboardCards.Other"/> for the folded rest.</param>
/// <param name="Titles">Titles in the group.</param>
/// <param name="Value">The measure of the group.</param>
public sealed record DashboardGroup(string Key, int Titles, double Value);

/// <summary>
/// The numbers of the dashboard's cards, computed from the catalogue's present titles. Pure; the
/// page turns the keys into words and colours.
/// </summary>
public static class DashboardCards
{
    /// <summary>The key of the titles without the grouped value (not scored, no year, not assessed …).</summary>
    public const string NoValue = "-";

    /// <summary>The key of the groups folded together after the card's top groups.</summary>
    public const string Other = "+";

    /// <summary>Returns the layout of a dashboard the user has not changed: the cards of the page before it could be changed.</summary>
    /// <returns>The cards.</returns>
    public static List<DashboardCardSettings> DefaultLayout() =>
    [
        new() { Id = "items", Kind = DashboardCardKind.Items, Size = DashboardCardSize.Quarter },
        new() { Id = "analysed", Kind = DashboardCardKind.Analysed, Size = DashboardCardSize.Quarter },
        new() { Id = "suspects", Kind = DashboardCardKind.CamSuspects, Size = DashboardCardSize.Quarter },
        new() { Id = "replace", Kind = DashboardCardKind.ToReplace, Size = DashboardCardSize.Quarter },
        new() { Id = "libraries", Kind = DashboardCardKind.Libraries, Size = DashboardCardSize.Full },
        new() { Id = "distribution", Kind = DashboardCardKind.ScoreDistribution, Size = DashboardCardSize.Full },
        new() { Id = "sources", Kind = DashboardCardKind.SourceTypes, Size = DashboardCardSize.Third },
        new() { Id = "quota", Kind = DashboardCardKind.Quota, Size = DashboardCardSize.Third },
        new() { Id = "seasons", Kind = DashboardCardKind.WorstSeasons, Size = DashboardCardSize.Third, Top = GetDashboardHandler.WorstSeasonCount },
        new() { Id = "job", Kind = DashboardCardKind.LastJob, Size = DashboardCardSize.Third },
    ];

    /// <summary>Returns the titles a card counts: its library and its kind of titles.</summary>
    /// <param name="rows">The present titles.</param>
    /// <param name="card">The card.</param>
    /// <returns>The titles.</returns>
    public static IEnumerable<CatalogRow> Filter(IEnumerable<CatalogRow> rows, DashboardCardSettings card)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(card);
        return rows.Where(row => (card.LibraryId is null || row.LibraryId.ToString() == card.LibraryId) && (card.ItemKind is null || row.Kind == card.ItemKind));
    }

    /// <summary>Returns the measure of a set of titles (the average score of the scored ones, <see langword="null"/> without one).</summary>
    /// <param name="rows">The titles.</param>
    /// <param name="measure">The measure.</param>
    /// <returns>The value.</returns>
    public static double? Measure(IReadOnlyCollection<CatalogRow> rows, DashboardMeasure measure)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return measure switch
        {
            DashboardMeasure.Size => rows.Sum(row => (double)row.TotalSizeBytes),
            DashboardMeasure.AverageScore => rows.Any(row => row.FinalScore is not null) ? rows.Where(row => row.FinalScore is not null).Average(row => row.FinalScore!.Value.Value) : null,
            _ => rows.Count,
        };
    }

    /// <summary>
    /// Groups the titles and measures each group: groups in their natural order where there is one (score bands, resolutions,
    /// decades, tiers), otherwise the largest first; after <paramref name="top"/> groups the rest is folded into
    /// <see cref="Other"/> (counts and sizes; averages are not folded). Titles without the value are a group of their own, except
    /// for the average score, which only knows scored titles.
    /// </summary>
    /// <param name="rows">The titles.</param>
    /// <param name="grouping">The grouping.</param>
    /// <param name="measure">The measure.</param>
    /// <param name="top">Most groups listed.</param>
    /// <returns>The groups.</returns>
    public static IReadOnlyList<DashboardGroup> Group(IEnumerable<CatalogRow> rows, DashboardGrouping grouping, DashboardMeasure measure, int top)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var groups = rows.GroupBy(row => Key(row, grouping))
            .Select(group => (Key: group.Key, Rows: group.ToList()))
            .Select(group => (group.Key, group.Rows.Count, Value: Measure(group.Rows, measure)))
            .Where(group => group.Value is not null)
            .Select(group => new DashboardGroup(group.Key, group.Count, group.Value!.Value))
            .ToList();
        if (measure == DashboardMeasure.AverageScore)
        {
            groups.RemoveAll(group => group.Key == NoValue);
        }

        var ordered = NaturalOrder(grouping)
            ? [.. groups.OrderBy(group => group.Key == NoValue).ThenBy(group => SortKey(group.Key, grouping))]
            : groups.OrderByDescending(group => group.Value).ThenBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase).ToList();
        top = Math.Clamp(top, 1, DashboardCardSettings.MaximumTop);
        if (ordered.Count <= top || NaturalOrder(grouping))
        {
            return ordered;
        }

        var kept = ordered.Take(top).ToList();
        if (measure != DashboardMeasure.AverageScore)
        {
            var rest = ordered.Skip(top).ToList();
            kept.Add(new DashboardGroup(Other, rest.Sum(group => group.Titles), rest.Sum(group => group.Value)));
        }

        return kept;
    }

    /// <summary>Returns the lowest (or highest) scored titles of a card, worst first (best first).</summary>
    /// <param name="rows">The titles.</param>
    /// <param name="top">How many.</param>
    /// <param name="best">The best instead of the worst.</param>
    /// <returns>The titles.</returns>
    public static IReadOnlyList<CatalogRow> Ranked(IEnumerable<CatalogRow> rows, int top, bool best)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var scored = rows.Where(row => row.FinalScore is not null);
        var ordered = best
            ? scored.OrderByDescending(row => row.FinalScore!.Value.Tenths).ThenBy(row => row.DisplayTitle, StringComparer.CurrentCultureIgnoreCase)
            : scored.OrderBy(row => row.FinalScore!.Value.Tenths).ThenBy(row => row.DisplayTitle, StringComparer.CurrentCultureIgnoreCase);
        return [.. ordered.Take(Math.Clamp(top, 1, DashboardCardSettings.MaximumTop))];
    }

    private static bool NaturalOrder(DashboardGrouping grouping) =>
        grouping is DashboardGrouping.ScoreBand or DashboardGrouping.Resolution or DashboardGrouping.Decade or DashboardGrouping.Tier;

    private static string Key(CatalogRow row, DashboardGrouping grouping) => grouping switch
    {
        DashboardGrouping.Library => row.LibraryName,
        DashboardGrouping.SourceType => row.SourceType?.ToString() ?? NoValue,
        DashboardGrouping.Tier => row.Tier?.ToString() ?? NoValue,
        DashboardGrouping.ScoreBand => row.FinalScore is { } score ? Math.Min(9, score.Tenths / 10).ToString(CultureInfo.InvariantCulture) : NoValue,
        DashboardGrouping.Resolution => row.ResolutionClass?.ToString() ?? NoValue,
        DashboardGrouping.Hdr => (row.HdrFormat ?? HdrFormat.Sdr).ToString(),
        DashboardGrouping.VideoCodec => string.IsNullOrWhiteSpace(row.VideoCodec) ? NoValue : row.VideoCodec.ToLowerInvariant(),
        DashboardGrouping.Decade => row.Year is { } year ? (year / 10 * 10).ToString(CultureInfo.InvariantCulture) : NoValue,
        DashboardGrouping.Verdict => row.UserVerdict?.ToString() ?? NoValue,
        _ => row.Kind.ToString(),
    };

    private static int SortKey(string key, DashboardGrouping grouping) => grouping switch
    {
        DashboardGrouping.Resolution => Enum.TryParse<ResolutionClass>(key, out var resolution) ? (int)resolution : int.MaxValue,
        DashboardGrouping.Tier => Enum.TryParse<QualityTier>(key, out var tier) ? (int)tier : int.MaxValue,
        _ => int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : int.MaxValue,
    };
}
