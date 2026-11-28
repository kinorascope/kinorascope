using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Catalog.Scanning;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Catalog;

public sealed class LibraryLayoutInterpreterTests
{
    private static readonly DateTime Written = new(2020, 7, 14, 10, 0, 0, DateTimeKind.Utc);

    private static ScannedFile File(string relativePath, long size = 700_000_000) => new(relativePath, size, Written);

    private static IReadOnlyList<MediaItemCandidate> Interpret(LibraryKind kind, params ScannedFile[] files) =>
        LibraryLayoutInterpreter.Interpret(new LibraryListing(files, [], []), kind, ScanOptions.Default);

    [Fact]
    public void Movie_folder_with_subtitle_and_poster_is_one_item()
    {
        var items = Interpret(
            LibraryKind.Movies,
            File(@"Hazelmere Rise (1979)\Hazelmere Rise (1979).avi"),
            File(@"Hazelmere Rise (1979)\Hazelmere Rise (1979) HR.srt", 74_544),
            File(@"Hazelmere Rise (1979)\Hazelmere Rise (1979).jpg", 50_000));

        var item = items.ShouldHaveSingleItem();
        item.Kind.ShouldBe(MediaItemKind.Movie);
        item.ItemKey.ShouldBe("hazelmere rise (1979)");
        item.Title.Title.ShouldBe("Hazelmere Rise");
        item.Title.Year.ShouldBe(1979);
        item.Parts.ShouldHaveSingleItem().PartNumber.ShouldBe(1);
        item.Subtitles.ShouldHaveSingleItem().LanguageCode.ShouldBe("hr");
        item.PosterRelativePath.ShouldBe(@"Hazelmere Rise (1979)\Hazelmere Rise (1979).jpg");
    }

    [Fact]
    public void Cd1_and_cd2_form_one_multi_part_item()
    {
        var items = Interpret(
            LibraryKind.Movies,
            File(@"Tessaly Point (2004)\Tessaly Point (2004) CD2.avi"),
            File(@"Tessaly Point (2004)\Tessaly Point (2004) CD1.avi"),
            File(@"Tessaly Point (2004)\Tessaly Point (2004) CD1 MK.srt", 40_000),
            File(@"Tessaly Point (2004)\Tessaly Point (2004) CD2 MK.sub", 40_000));

        var item = items.ShouldHaveSingleItem();
        item.Parts.Count.ShouldBe(2);
        item.Parts[0].PartNumber.ShouldBe(1);
        item.Parts[0].File.FileName.ShouldBe("Tessaly Point (2004) CD1.avi");
        item.Parts[1].PartNumber.ShouldBe(2);
        item.Subtitles.Count.ShouldBe(2);
    }

    [Fact]
    public void Flat_collection_folder_yields_one_item_per_movie()
    {
        var items = Interpret(
            LibraryKind.Movies,
            File(@"Agent Kestrel Collection\Dr. Quell (1962).avi"),
            File(@"Agent Kestrel Collection\Brassmoth (1964).avi"),
            File(@"Agent Kestrel Collection\Brassmoth (1964) HR.srt", 10_000));

        items.Count.ShouldBe(2);
        items.ShouldAllBe(i => i.Title.CollectionName == "Agent Kestrel Collection");
        var brassmoth = items.Single(i => i.Title.Title == "Brassmoth");
        brassmoth.Title.Year.ShouldBe(1964);
        brassmoth.Subtitles.ShouldHaveSingleItem();
        items.Single(i => i.Title.Title == "Dr. Quell").Subtitles.ShouldBeEmpty();
        items.Select(i => i.ItemKey).Distinct().Count().ShouldBe(2);
    }

    [Fact]
    public void Nested_collections_keep_the_collection_name_and_strip_ordering_prefixes()
    {
        var items = Interpret(
            LibraryKind.Movies,
            File(@"Capeworks\Steel Sparrow (2008)\Steel Sparrow (2008).mkv"),
            File(@"Skyreach Saga\01_Skyreach - Episode I - The Quiet Comet (1999)\Skyreach - Episode I - The Quiet Comet (1999).mkv"));

        items.Count.ShouldBe(2);
        var steelSparrow = items.Single(i => i.Title.Title == "Steel Sparrow");
        steelSparrow.Title.CollectionName.ShouldBe("Capeworks");
        var skyreach = items.Single(i => i.Title.Year == 1999);
        skyreach.Title.Title.ShouldBe("Skyreach - Episode I - The Quiet Comet");
        skyreach.Title.CollectionName.ShouldBe("Skyreach Saga");
    }

    [Fact]
    public void Plex_extras_folders_are_excluded()
    {
        var items = Interpret(
            LibraryKind.Movies,
            File(@"The Song Of The Tidewardens 1 - The Lighting Of The Beacons (2001)\The Song Of The Tidewardens - The Lighting Of The Beacons (2001).mkv"),
            File(@"The Song Of The Tidewardens 1 - The Lighting Of The Beacons (2001)\Featurettes\Making Of.mkv"),
            File(@"The Song Of The Tidewardens 1 - The Lighting Of The Beacons (2001)\Featurettes\Trailer.mkv"),
            File(@"Inspector Quayle (2010)\Extras\Unaired Pilot.mkv"));

        var item = items.ShouldHaveSingleItem();
        item.Title.Title.ShouldBe("The Song Of The Tidewardens 1 - The Lighting Of The Beacons");
        item.Parts.ShouldHaveSingleItem();
    }

    [Fact]
    public void Folders_ending_with_extras_are_excluded_but_a_show_called_extras_is_not()
    {
        // The user's real folders: "Season 06 Extras" carried S6E01-named alternative endings into the completeness check.
        var items = Interpret(
            LibraryKind.Series,
            File(@"Heels And The Harbour (1998)\Season 06\S6E01 - Uptown, Downtown.avi"),
            File(@"Heels And The Harbour (1998)\Season 06 Extras\S6E01 - Alternative Ending 1.avi"),
            File(@"Driftwood Isle (2004)\Season 04\Driftwood Isle S04 Extras\Hidden Extras\Alternate Endings.mkv"),
            File(@"Comet Patrol - The New Crew (1987)\Season 01 Extras\Season 1 Extras - Mission Log.avi"),
            File(@"Extras (2011)\Season 01\S01E01 - The Background Actor.avi"));

        items.Select(i => i.Episode!.ShowTitle).ShouldBe(["Heels And The Harbour", "Extras"], ignoreOrder: true);
        ScanOptions.Default.IsExcludedFolder("Disc 2 Bonus Features").ShouldBeTrue();
        ScanOptions.Default.IsExcludedFolder("Animated Shorts").ShouldBeFalse("'Shorts' counts only as an exact folder name");
    }

    [Fact]
    public void Series_episodes_become_episode_items_with_subtitles()
    {
        var items = Interpret(
            LibraryKind.Series,
            File(@"Copper Valley (2008)\Season 01\S1E01 - Pilot.m4v"),
            File(@"Copper Valley (2008)\Season 01\S1E01 - Pilot.sr.srt", 50_000),
            File(@"Copper Valley (2008)\Season 01\S1E02 - Owl's In The Attic....m4v"),
            File(@"Copper Valley (2008)\Season 01\S1E02 - Owl's In The Attic....sr.srt", 50_000),
            File(@"Copper Valley (2008)\Soundtrack\01 - Theme.flac", 30_000_000));

        items.Count.ShouldBe(2);
        items.ShouldAllBe(i => i.Kind == MediaItemKind.Episode);
        var pilot = items.Single(i => i.Episode!.EpisodeNumber == 1);
        pilot.Title.Title.ShouldBe("Copper Valley");
        pilot.Episode!.SeasonNumber.ShouldBe(1);
        pilot.Episode.EpisodeTitle.ShouldBe("Pilot");
        pilot.Subtitles.ShouldHaveSingleItem().LanguageCode.ShouldBe("sr");
        items.Single(i => i.Episode!.EpisodeNumber == 2).Episode!.EpisodeTitle.ShouldBe("Owl's In The Attic...");
    }

    [Fact]
    public void Sample_files_are_ignored()
    {
        var items = Interpret(
            LibraryKind.Movies,
            File(@"The Brothers Quillfeather (2016)\The Brothers Quillfeather (2016).avi"),
            File(@"The Brothers Quillfeather (2016)\sample.avi", 5_000_000));

        var item = items.ShouldHaveSingleItem();
        item.Title.Title.ShouldBe("The Brothers Quillfeather");
        item.ItemKey.ShouldBe("the brothers quillfeather (2016)");
    }

    [Fact]
    public void Plex_extras_named_by_their_suffix_are_ignored()
    {
        // A real run: four extras beside one film were catalogued as films.
        const string Folder = @"The Quillwright (2013) {edition-Unrated Extended Cut}\";
        var items = Interpret(
            LibraryKind.Movies,
            File(Folder + "The Quillwright (2013) {edition-Unrated Extended Cut}.mkv"),
            File(Folder + "The Quillwright (2013) {edition-Unrated Extended Cut}-deleted.mkv", 80_000_000),
            File(Folder + "The Quillwright (2013) {edition-Unrated Extended Cut}-behindthescenes.mkv", 2_900_000_000),
            File(Folder + "The Quillwright (2013) {edition-Unrated Extended Cut}-other.mkv", 50_000_000),
            File(Folder + "The Quillwright (2013) {edition-Unrated Extended Cut}-Trailer.mkv", 50_000_000),
            File(@"Mid-Short (2020)\Mid-Short (2020).mkv"));

        items.Select(i => i.Title.Title).ShouldBe(["Mid-Short", "The Quillwright"], ignoreOrder: true);
    }

    [Fact]
    public void Two_versions_of_one_episode_are_two_items()
    {
        var items = Interpret(
            LibraryKind.Series,
            File(@"Cartelia (2015)\Season 01\S1E01 - First Descent.avi"),
            File(@"Cartelia (2015)\Season 01\S1E01 - First Descent.mp4"));

        items.Count.ShouldBe(2);
        items.Select(i => i.ItemKey).ShouldBe([@"cartelia (2015)\season 01\s1e01 - first descent.avi", @"cartelia (2015)\season 01\s1e01 - first descent.mp4"]);
    }

    [Fact]
    public void Two_versions_of_one_movie_are_two_items_titled_from_the_folder()
    {
        var items = Interpret(
            LibraryKind.Movies,
            File(@"Emberfall (1995)\Emberfall (1995).avi"),
            File(@"Emberfall (1995)\Emberfall (1995).mkv"));

        items.Count.ShouldBe(2);
        items.ShouldAllBe(i => i.Title.Title == "Emberfall" && i.Title.CollectionName == null && i.Parts.Count == 1);
        items.Select(i => i.ItemKey).Distinct().Count().ShouldBe(2);
    }

    [Fact]
    public void Files_in_the_library_root_are_items_titled_from_the_file_name()
    {
        var items = Interpret(LibraryKind.Movies, File("Lonely Movie (1999).avi"));

        var item = items.ShouldHaveSingleItem();
        item.Title.Title.ShouldBe("Lonely Movie");
        item.Title.CollectionName.ShouldBeNull();
        item.ItemKey.ShouldBe("lonely movie (1999).avi");
    }

    [Fact]
    public void Item_keys_are_stable_across_scans()
    {
        var first = Interpret(LibraryKind.Movies, File(@"2038 (2009)\2038 (2009).mkv"));
        var second = Interpret(LibraryKind.Movies, File(@"2038 (2009)\2038 (2009).mkv", size: 1));

        first.Single().ItemKey.ShouldBe(second.Single().ItemKey);
    }
}
