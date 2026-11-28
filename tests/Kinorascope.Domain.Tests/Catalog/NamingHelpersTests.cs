using Kinorascope.Domain.Catalog.Naming;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Catalog;

public sealed class NamingHelpersTests
{
    [Theory]
    [InlineData("Tessaly Point (2004) CD1", "Tessaly Point (2004)", 1)]
    [InlineData("30,000 Fathoms Below The Ice (1997) CD2", "30,000 Fathoms Below The Ice (1997)", 2)]
    [InlineData("Movie (2000) CD 3", "Movie (2000)", 3)]
    [InlineData("Movie (2000).cd2", "Movie (2000)", 2)]
    [InlineData("Movie (2000) - Part 1", "Movie (2000)", 1)]
    [InlineData("Movie (2000) Disc2", "Movie (2000)", 2)]
    [InlineData("Movie (2000) DVD 2", "Movie (2000)", 2)]
    [InlineData("Velvetine (1962).part2", "Velvetine (1962)", 2)]
    public void Detects_part_suffixes(string baseName, string expectedBase, int expectedPart)
    {
        var (stem, part) = PartNumberParser.Split(baseName);

        stem.ShouldBe(expectedBase);
        part.ShouldBe(expectedPart);
    }

    [Theory]
    [InlineData("47 (1979)")]
    [InlineData("Ember Vow Vol. 1 (2003)")]
    [InlineData("Tobias Fenn And The Silent Lanterns Part 1 (2010)")]
    public void Names_without_part_suffix_are_unchanged(string baseName)
    {
        var (stem, part) = PartNumberParser.Split(baseName);

        stem.ShouldBe(baseName);
        part.ShouldBeNull();
    }

    [Theory]
    [InlineData("Hazelmere Rise (1979) HR", "Hazelmere Rise (1979)", "hr")]
    [InlineData("1907 (2019).sr", "1907 (2019)", "sr")]
    [InlineData("12 Quiet Tailors (1957) {edition-Color Version}.hr", "12 Quiet Tailors (1957) {edition-Color Version}", "hr")]
    [InlineData("Tessaly Point (2004) CD1 MK", "Tessaly Point (2004) CD1", "mk")]
    [InlineData("The Modest Charm Of The Lamplighters (1972) EN", "The Modest Charm Of The Lamplighters (1972)", "en")]
    [InlineData("S1E01 - Pilot.sr", "S1E01 - Pilot", "sr")]
    public void Recognises_subtitle_languages_in_both_styles(string baseName, string expectedBase, string expectedLanguage)
    {
        var (mediaBase, language) = SubtitleNameParser.Parse(baseName);

        mediaBase.ShouldBe(expectedBase);
        language.ShouldBe(expectedLanguage);
    }

    [Fact]
    public void Subtitle_without_language_keeps_its_name()
    {
        var (mediaBase, language) = SubtitleNameParser.Parse("Movie (2000)");

        mediaBase.ShouldBe("Movie (2000)");
        language.ShouldBeNull();
    }

    [Fact]
    public void Parses_regular_episode()
    {
        var episode = EpisodeNameParser.Parse("Copper Valley (2008)", "Season 01", "S1E01 - Pilot");

        episode.ShowTitle.ShouldBe("Copper Valley");
        episode.ShowYear.ShouldBe(2008);
        episode.SeasonNumber.ShouldBe(1);
        episode.EpisodeNumber.ShouldBe(1);
        episode.EpisodeTitle.ShouldBe("Pilot");
        episode.IsRecognised.ShouldBeTrue();
        episode.Code.ShouldBe("S01E01");
    }

    [Fact]
    public void Parses_episode_title_with_punctuation_and_running_show()
    {
        var episode = EpisodeNameParser.Parse("3 Moon Paradox (2024-)", "Season 01", "S1E03 - Breaker Of Orbits");

        episode.ShowTitle.ShouldBe("3 Moon Paradox");
        episode.ShowYear.ShouldBe(2024);
        episode.EpisodeNumber.ShouldBe(3);
        episode.EpisodeTitle.ShouldBe("Breaker Of Orbits");
    }

    [Fact]
    public void Parses_multi_episode_file()
    {
        var episode = EpisodeNameParser.Parse("Show (2010)", "Season 02", "S2E01-E02 - Double");

        episode.EpisodeNumber.ShouldBe(1);
        episode.EpisodeNumberEnd.ShouldBe(2);
        episode.Code.ShouldBe("S02E01-E02");
        episode.EpisodeTitle.ShouldBe("Double");
    }

    [Fact]
    public void Uses_season_folder_when_file_has_no_numbers()
    {
        var episode = EpisodeNameParser.Parse("Starward (1980)", "Season 01", "The Edge Of The Quiet Sea");

        episode.SeasonNumber.ShouldBe(1);
        episode.EpisodeNumber.ShouldBeNull();
        episode.IsRecognised.ShouldBeFalse();
        episode.EpisodeTitle.ShouldBe("The Edge Of The Quiet Sea");
    }

    [Theory]
    [InlineData("Season 01", 1)]
    [InlineData("season 12", 12)]
    [InlineData("Specials", 0)]
    [InlineData("Series 3", 3)]
    public void Parses_season_folders(string folder, int season) =>
        EpisodeNameParser.ParseSeasonFolder(folder).ShouldBe(season);

    [Fact]
    public void Parses_cross_numbering()
    {
        var episode = EpisodeNameParser.Parse("Show (2001)", null, "1x05 - Title");

        episode.SeasonNumber.ShouldBe(1);
        episode.EpisodeNumber.ShouldBe(5);
    }
}
