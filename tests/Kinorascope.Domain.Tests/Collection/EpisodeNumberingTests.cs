using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Collection;

/// <summary>Episode numbering: season table, titles, order and folders sharing one TMDB show — cases met in real libraries.</summary>
public sealed class EpisodeNumberingTests
{
    private static readonly DateOnly Today = new(2026, 10, 17);
    private static readonly DateTime Now = new(2026, 10, 17, 12, 0, 0, DateTimeKind.Utc);

    private static ReferenceEpisode Ep(int season, int number, string? name = null) => new(season, number, new DateOnly(2020, 1, 1), 45, name ?? $"Episode {number}");

    private static OwnedEpisode Own(int season, int number, string? title = null) => new(season, number, number, 2700, title);

    /// <summary>Reference seasons with the given episode counts.</summary>
    private static List<ReferenceEpisode> Reference(params int[] counts) =>
        [.. counts.SelectMany((count, i) => Enumerable.Range(1, count).Select(e => Ep(i + 1, e)))];

    /// <summary>Owned seasons with the given file counts.</summary>
    private static List<OwnedEpisode> Files(params int[] counts) =>
        [.. counts.SelectMany((count, i) => Enumerable.Range(1, count).Select(e => Own(i + 1, e)))];

    private static SeriesGaps Gaps(EpisodeNumberingMode mode, IReadOnlyList<SeasonMapping> table, List<OwnedEpisode> owned, List<ReferenceEpisode> reference) =>
        SeriesGapPolicy.Evaluate(EpisodeNumberingPolicy.Apply(mode, table, owned, reference).Episodes, reference, [], Today);

    [Fact]
    public void A_folder_holding_another_tmdb_season_is_mapped_by_the_season_table()
    {
        // A follow-up series in a folder of its own: its S1E01–E13 = season 2 of the show on TMDB.
        var numbered = EpisodeNumberingPolicy.Apply(EpisodeNumberingMode.SeasonTable, [new SeasonMapping(1, 1, 2, 1)], Files(13), Reference(13, 13));

        numbered.Episodes.Select(e => (e.Season, e.FirstNumber)).ShouldBe(Enumerable.Range(1, 13).Select(n => (2, n)));
        numbered.UnplacedFiles.ShouldBe(0);
    }

    [Fact]
    public void A_season_split_in_two_by_tmdb_is_mapped_from_an_episode_on()
    {
        // A show whose S06 has 19 files; TMDB has S06 (10) + S07 (9).
        var owned = Files(13, 16, 15, 15, 22, 19);
        var reference = Reference(13, 16, 15, 15, 22, 10, 9);

        Gaps(EpisodeNumberingMode.FileNumbers, [], owned, reference).NewSeasons.Select(s => s.Season).ShouldBe([7]);
        var gaps = Gaps(EpisodeNumberingMode.SeasonTable, [new SeasonMapping(6, 11, 7, 1)], owned, reference);
        gaps.IsComplete.ShouldBeTrue();
        gaps.OwnedAiredEpisodes.ShouldBe(100);
    }

    [Fact]
    public void Two_owned_seasons_per_tmdb_season_are_mapped_row_by_row()
    {
        // A show released in halves: 9 + 6, 8 + 8, 10 files = TMDB's 15, 16, 10.
        SeasonMapping[] table = [new(2, 1, 1, 10), new(3, 1, 2, 1), new(4, 1, 2, 9), new(5, 1, 3, 1)];

        Gaps(EpisodeNumberingMode.SeasonTable, table, Files(9, 6, 8, 8, 10), Reference(15, 16, 10)).IsComplete.ShouldBeTrue();
    }

    [Fact]
    public void Episodes_in_another_order_and_season_split_are_found_by_title()
    {
        // A variety show named by its guests: the user's files are in production order, TMDB in broadcast order.
        List<ReferenceEpisode> reference = [Ep(1, 1, "Ilsa Varnum"), Ep(1, 2, "Teodor Quill"), Ep(2, 1, "Marisol Penhale"), Ep(2, 2, "Barnaby Frost")];
        List<OwnedEpisode> owned = [Own(1, 1, "Teodor Quill"), Own(1, 2, "Marisol Penhale"), Own(2, 1, "Barnaby Frost"), Own(2, 2, "Ilsa Varnum")];

        Gaps(EpisodeNumberingMode.FileNumbers, [], owned, reference).IsComplete.ShouldBeTrue("same counts — the numbers alone cannot tell");
        var numbered = EpisodeNumberingPolicy.Apply(EpisodeNumberingMode.Titles, [], owned, reference);
        numbered.Episodes.Select(e => (e.Season, e.FirstNumber, e.Title)).ShouldBe(
            [(1, 2, "Teodor Quill"), (2, 1, "Marisol Penhale"), (2, 2, "Barnaby Frost"), (1, 1, "Ilsa Varnum")]);
    }

    [Theory]
    [InlineData("We Sail Again (Volvemos Al Mar)", "We Sail Again")]
    [InlineData("Tidal Lanterns", "The Tidal Lanterns")]
    [InlineData("Voyage of Meridann", "The Voyage of Meridan")]
    [InlineData("Bridge To The Harbour", "Bridge to the Harbour")]
    public void Titles_match_despite_case_brackets_articles_and_typos(string file, string tmdb)
    {
        List<ReferenceEpisode> reference = [Ep(2, 5, tmdb), Ep(2, 6, "The Keeper of a Thousand Tides")];

        var numbered = EpisodeNumberingPolicy.Apply(EpisodeNumberingMode.Titles, [], [Own(1, 1, file)], reference);

        numbered.Episodes.ShouldHaveSingleItem().ShouldBe(Own(1, 1, file) with { Season = 2, FirstNumber = 5, LastNumber = 5 });
    }

    [Fact]
    public void Generic_repeated_and_unknown_titles_place_nothing()
    {
        List<ReferenceEpisode> reference = [Ep(1, 1, "Episode 1"), Ep(1, 2, "Pilot"), Ep(2, 1, "Pilot"), Ep(2, 2, "Finale")];
        List<OwnedEpisode> owned = [Own(1, 1, "Episode 1"), Own(1, 2, "Pilot"), Own(1, 3, "Snowdrift"), Own(1, 4, null), Own(2, 2, "Finale")];

        var numbered = EpisodeNumberingPolicy.Apply(EpisodeNumberingMode.Titles, [], owned, reference);

        numbered.Episodes.ShouldHaveSingleItem().FirstNumber.ShouldBe(2, "only Finale is unique");
        numbered.UnplacedFiles.ShouldBe(4);
    }

    [Fact]
    public void Everything_there_but_cut_into_other_seasons_is_complete_in_order()
    {
        // A children's series: 4 × 24 + 8 files = TMDB's nine seasons of 104 episodes.
        var owned = Files(24, 24, 24, 24, 8);
        var reference = Reference(4, 19, 24, 12, 15, 5, 8, 12, 5);

        Gaps(EpisodeNumberingMode.FileNumbers, [], owned, reference).IsComplete.ShouldBeFalse();
        var gaps = Gaps(EpisodeNumberingMode.Order, [], owned, reference);
        gaps.IsComplete.ShouldBeTrue();
        gaps.OwnedAiredEpisodes.ShouldBe(104);
        EpisodeNumberingPolicy.Apply(EpisodeNumberingMode.Order, [], Files(24, 24, 24, 24, 10), reference).UnplacedFiles.ShouldBe(2, "more files than episodes");
    }

    [Fact]
    public void Order_mode_spreads_a_multi_episode_file_over_its_episodes()
    {
        List<OwnedEpisode> owned = [new OwnedEpisode(1, 1, 2, 5400), Own(1, 3)];

        var numbered = EpisodeNumberingPolicy.Apply(EpisodeNumberingMode.Order, [], owned, Reference(2, 1));

        numbered.Episodes.Select(e => (e.Season, e.FirstNumber, e.DurationSeconds)).ShouldBe([(1, 1, 2700.0), (1, 2, 2700.0), (2, 1, 2700.0)]);
    }

    [Fact]
    public void Specials_are_never_compared_and_file_numbers_are_kept_as_they_are()
    {
        List<OwnedEpisode> owned = [Own(0, 1), Own(1, 1)];

        EpisodeNumberingPolicy.Apply(EpisodeNumberingMode.FileNumbers, [], owned, Reference(1)).Episodes.ShouldBe(owned);
        EpisodeNumberingPolicy.Apply(EpisodeNumberingMode.Order, [], owned, Reference(1)).Episodes.ShouldHaveSingleItem().Season.ShouldBe(1);
    }

    [Fact]
    public void Invalid_season_tables_and_imdb_ids_are_refused()
    {
        var show = TrackedShow.Track(LibraryId.New(), "Orrery - Distant Shores", 2020, Now);

        Should.Throw<DomainException>(() => show.SetNumbering(EpisodeNumberingMode.SeasonTable, [], Now));
        Should.Throw<DomainException>(() => show.SetNumbering(EpisodeNumberingMode.SeasonTable, [new SeasonMapping(1, 1, 2, 1), new SeasonMapping(1, 1, 3, 1)], Now));
        Should.Throw<DomainException>(() => show.SetNumbering(EpisodeNumberingMode.SeasonTable, [new SeasonMapping(0, 1, 2, 1)], Now));
        Should.Throw<DomainException>(() => show.SetOwnerImdbId("11220486", Now));
        Should.Throw<DomainException>(() => show.SetOwnerImdbId("tt123", Now));

        show.SetNumbering(EpisodeNumberingMode.SeasonTable, [new SeasonMapping(1, 11, 2, 1), new SeasonMapping(1, 1, 1, 1)], Now);
        show.SetOwnerImdbId(" TT11220486 ", Now);
        show.SeasonTable.Select(r => r.LocalFromEpisode).ShouldBe([1, 11], "kept in order");
        show.OwnerImdbId.ShouldBe("tt11220486");

        show.SetNumbering(EpisodeNumberingMode.Titles, show.SeasonTable, Now);
        show.SetOwnerImdbId("  ", Now);
        show.SeasonTable.Count.ShouldBe(2, "the table is kept when another mode is chosen");
        show.OwnerImdbId.ShouldBeNull();
    }

    [Fact]
    public void User_numbering_survives_checks_and_a_new_link()
    {
        var show = TrackedShow.Track(LibraryId.New(), "Orrery - Distant Shores", 2020, Now);
        show.SetNumbering(EpisodeNumberingMode.SeasonTable, [new SeasonMapping(1, 1, 2, 1)], Now);
        show.SetOwnerImdbId("tt11220486", Now);

        show.Confirm(60117, "Orrery", Now);
        show.ApplyReference(new ShowReference(60117, "Orrery", "tt2400517", ShowStatus.Ended, null, null, null, Reference(13, 13)), Now);
        show.ResetMatch(Now);

        (show.NumberingMode, show.SeasonTable.Count, show.OwnerImdbId).ShouldBe((EpisodeNumberingMode.SeasonTable, 1, "tt11220486"));
    }

    [Fact]
    public void Folders_sharing_a_tmdb_show_split_its_seasons()
    {
        IReadOnlySet<int> first = new HashSet<int> { 1 };
        IReadOnlySet<int> second = new HashSet<int> { 2 };

        var split = SharedReferencePolicy.SplitSeasons([first, second], [1, 2, 3]);

        split[0].ShouldBe([1]);
        split[1].ShouldBe([2, 3], ignoreOrder: true, "a season nobody has belongs to the folder with the nearest earlier one");
        SharedReferencePolicy.SplitSeasons([second, new HashSet<int> { 3 }], [1, 2, 3])[0].ShouldBe([1, 2], ignoreOrder: true, "before the first owned season");
        SharedReferencePolicy.SplitSeasons([first, first], [1, 2]).ShouldAllBe(s => s.Count == 2, "the same seasons twice (two copies)");
        SharedReferencePolicy.SplitSeasons([first], [1, 2])[0].ShouldBe([1, 2], ignoreOrder: true);
    }
}
