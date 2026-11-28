using Kinorascope.Domain.Catalog.Naming;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Catalog;

/// <summary>Folder and file names in the styles found in real film and series libraries.</summary>
public sealed class MediaNameParserTests
{
    [Theory]
    [InlineData("47 (1979)", "47", 1979, null)]
    [InlineData("36 - Lowtide (2008) Extended Cut", "36 - Lowtide", 2008, "Extended Cut")]
    [InlineData("3 Nights In Varrow (2014) - Extended Edition", "3 Nights In Varrow", 2014, "Extended Edition")]
    [InlineData("12 Quiet Tailors (1957) {edition-Color Version}", "12 Quiet Tailors", 1957, "Color Version")]
    [InlineData("The Song Of The Tidewardens 1 - The Lighting Of The Beacons (2001) {edition-Blu Ray Extended Edition}",
        "The Song Of The Tidewardens 1 - The Lighting Of The Beacons", 2001, "Blu Ray Extended Edition")]
    [InlineData("01_Skyreach - Episode I - The Quiet Comet (1999)", "Skyreach - Episode I - The Quiet Comet", 1999, null)]
    [InlineData("Aria Vantell - Live in Lisbon (2017) 4k", "Aria Vantell - Live in Lisbon", 2017, "4k")]
    [InlineData("2031 - A Lunar Mishap (2000)", "2031 - A Lunar Mishap", 2000, null)]
    [InlineData("4.15 To Marrowby (2007)", "4.15 To Marrowby", 2007, null)]
    [InlineData("6 1-2 (1963)", "6 1-2", 1963, null)]
    [InlineData("312°F (2011)", "312°F", 2011, null)]
    [InlineData("Quillmere (2013) {edition-Unrated Director's Cut}", "Quillmere", 2013, "Unrated Director's Cut")]
    [InlineData("Gloamhound 3 (1992) {edition-Special 'Assembly Cut' Edition}", "Gloamhound 3", 1992, "Special 'Assembly Cut' Edition")]
    public void Parses_movie_names(string name, string title, int year, string? edition)
    {
        var parsed = MediaNameParser.ParseName(name);

        parsed.IsRecognised.ShouldBeTrue();
        parsed.Title.ShouldBe(title);
        parsed.Year.ShouldBe(year);
        parsed.Edition.ShouldBe(edition);
    }

    [Theory]
    [InlineData("Agent Kestrel Collection")]
    [InlineData("Capeworks")]
    [InlineData("Odile Brennick")]
    public void Names_without_year_are_not_recognised(string name)
    {
        var parsed = MediaNameParser.ParseName(name);

        parsed.IsRecognised.ShouldBeFalse();
        parsed.Year.ShouldBeNull();
        parsed.Title.ShouldBe(name);
    }

    [Fact]
    public void Parses_open_and_closed_series_year_ranges()
    {
        var running = MediaNameParser.ParseName("3 Moon Paradox (2024-)");
        running.Title.ShouldBe("3 Moon Paradox");
        running.Year.ShouldBe(2024);
        running.EndYear.ShouldBeNull();
        running.IsOpenRange.ShouldBeTrue();

        var enDash = MediaNameParser.ParseName("Cartelia - Sonora (2018–2021)");
        enDash.Title.ShouldBe("Cartelia - Sonora");
        enDash.Year.ShouldBe(2018);
        enDash.EndYear.ShouldBe(2021);
        MediaNameParser.ParseName("Salt-Wardens (2022–)").Title.ShouldBe("Salt-Wardens");

        var finished = MediaNameParser.ParseName("Skyreach - Vanguard (2018-2020)");
        finished.Title.ShouldBe("Skyreach - Vanguard");
        finished.Year.ShouldBe(2018);
        finished.EndYear.ShouldBe(2020);
    }

    [Fact]
    public void Folder_name_is_the_primary_source_and_both_raw_names_are_kept()
    {
        var title = MediaNameParser.ParseMovie(
            "The Song Of The Tidewardens 1 - The Lighting Of The Beacons (2001) {edition-Blu Ray Extended Edition}",
            "The Song Of The Tidewardens - The Lighting Of The Beacons (2001) {edition-Blu Ray Extended Edition}",
            collectionName: null);

        title.Title.ShouldBe("The Song Of The Tidewardens 1 - The Lighting Of The Beacons");
        title.RawFileName.ShouldBe("The Song Of The Tidewardens - The Lighting Of The Beacons (2001) {edition-Blu Ray Extended Edition}");
        title.DisplayTitle.ShouldBe("The Song Of The Tidewardens 1 - The Lighting Of The Beacons (2001)");
    }

    [Fact]
    public void Falls_back_to_the_file_name_when_the_folder_is_not_recognised()
    {
        var title = MediaNameParser.ParseMovie("Agent Kestrel Collection", "Dr. Quell (1962)", "Agent Kestrel Collection");

        title.Title.ShouldBe("Dr. Quell");
        title.Year.ShouldBe(1962);
        title.CollectionName.ShouldBe("Agent Kestrel Collection");
    }

    [Fact]
    public void Ordering_prefix_is_stripped_from_collection_names()
    {
        MediaNameParser.StripOrderingPrefix("01_Skyreach Saga").ShouldBe("Skyreach Saga");
        MediaNameParser.StripOrderingPrefix("47 (1979)").ShouldBe("47 (1979)");
    }
}
