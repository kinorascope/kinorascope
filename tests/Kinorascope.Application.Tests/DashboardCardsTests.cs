using Kinorascope.Application.Catalog;
using Kinorascope.Application.Reports;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

public sealed class DashboardCardsTests
{
    private static readonly LibraryId DivX = LibraryId.New();
    private static readonly LibraryId Hd = LibraryId.New();

    private static readonly CatalogRow[] Rows =
    [
        Row(DivX, "Movies DivX", "Amberline", 1979, 4.2, SourceType.DvdRip, "mpeg4", 700_000_000),
        Row(DivX, "Movies DivX", "Wirecrawl", 1995, 2.1, SourceType.Cam, "mpeg4", 690_000_000),
        Row(DivX, "Movies DivX", "Sunscald", 1995, null, null, "msmpeg4v3", 710_000_000),
        Row(Hd, "Movies HD", "Dunmarrow", 2021, 8.7, SourceType.BluRay, "hevc", 9_000_000_000),
        Row(Hd, "Movies HD", "Redline Hollow", 2023, 7.9, SourceType.WebDl, "h264", 6_000_000_000),
        Row(Hd, "Movies HD", "Sunscald", 1995, 8.1, SourceType.BluRay, "h264", 8_000_000_000, MediaItemKind.Episode),
    ];

    [Fact]
    public void An_own_card_groups_the_titles_largest_first_folds_the_rest_and_keeps_a_natural_order_where_there_is_one()
    {
        // Size by codec of all titles, the two largest and the rest folded.
        var codecs = DashboardCards.Group(Rows, DashboardGrouping.VideoCodec, DashboardMeasure.Size, 2);
        codecs.Select(group => (group.Key, group.Titles, group.Value)).ShouldBe(
            [("h264", 2, 14_000_000_000d), ("hevc", 1, 9_000_000_000d), (DashboardCards.Other, 3, 2_100_000_000d)]);

        // Decades oldest first (a natural order is never folded); no year would come last.
        DashboardCards.Group(Rows, DashboardGrouping.Decade, DashboardMeasure.Count, 2).Select(group => group.Key).ShouldBe(["1970", "1990", "2020"]);

        // Score bands 0–1 … 9–10 with the unscored last; an average knows only scored titles.
        DashboardCards.Group(Rows, DashboardGrouping.ScoreBand, DashboardMeasure.Count, 8).Select(group => group.Key).ShouldBe(["2", "4", "7", "8", DashboardCards.NoValue]);
        var average = DashboardCards.Group(Rows, DashboardGrouping.SourceType, DashboardMeasure.AverageScore, 8);
        average.ShouldNotContain(group => group.Key == DashboardCards.NoValue);
        average.Single(group => group.Key == "BluRay").Value.ShouldBe(8.4, 1e-9);

        // Tiers worst to best.
        DashboardCards.Group(Rows, DashboardGrouping.Tier, DashboardMeasure.Count, 8).Select(group => group.Key).ShouldBe(["Bad", "Poor", "Good", "Excellent", DashboardCards.NoValue]);
    }

    [Fact]
    public void A_card_counts_its_library_and_its_kind_of_titles_and_the_top_lists_rank_the_scored_ones()
    {
        var hdFilms = new DashboardCardSettings { LibraryId = Hd.ToString(), ItemKind = MediaItemKind.Movie };
        DashboardCards.Filter(Rows, hdFilms).Select(row => row.Title).ShouldBe(["Dunmarrow", "Redline Hollow"]);
        DashboardCards.Measure([.. DashboardCards.Filter(Rows, hdFilms)], DashboardMeasure.AverageScore)!.Value.ShouldBe(8.3, 1e-9);
        DashboardCards.Measure([], DashboardMeasure.AverageScore).ShouldBeNull();

        DashboardCards.Ranked(Rows, 2, best: false).Select(row => row.Title).ShouldBe(["Wirecrawl", "Amberline"]);
        DashboardCards.Ranked(Rows, 1, best: true).Single().Title.ShouldBe("Dunmarrow");
    }

    [Fact]
    public void The_default_layout_is_the_page_before_it_could_be_changed()
    {
        var layout = DashboardCards.DefaultLayout();
        layout.Select(card => card.Kind).ShouldBe([DashboardCardKind.Items, DashboardCardKind.Analysed, DashboardCardKind.CamSuspects, DashboardCardKind.ToReplace,
            DashboardCardKind.Libraries, DashboardCardKind.ScoreDistribution, DashboardCardKind.SourceTypes, DashboardCardKind.Quota, DashboardCardKind.WorstSeasons,
            DashboardCardKind.LastJob]);
        layout.Take(4).ShouldAllBe(card => card.Size == DashboardCardSize.Quarter);
        layout.Select(card => card.Id).Distinct().Count().ShouldBe(layout.Count);
    }

    private static CatalogRow Row(LibraryId library, string libraryName, string title, int year, double? score, SourceType? source, string codec, long bytes,
        MediaItemKind kind = MediaItemKind.Movie) => new()
    {
        Id = MediaItemId.New(),
        LibraryId = library,
        LibraryName = libraryName,
        Kind = kind,
        DisplayTitle = $"{title} ({year})",
        Title = title,
        Year = year,
        VideoCodec = codec,
        TotalSizeBytes = bytes,
        FinalScore = score is { } value ? QualityScore.FromTenths((int)Math.Round(value * 10)) : null,
        Tier = score switch
        {
            null => null,
            < 3 => QualityTier.Bad,
            < 5 => QualityTier.Poor,
            < 8 => QualityTier.Good,
            _ => QualityTier.Excellent,
        },
        SourceType = source,
        AbsoluteFolder = $@"F:\{title}",
    };
}
