using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Catalog.Scanning;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Catalog;

public sealed class StorageHistoryTests
{
    private static readonly LibraryId Library = LibraryId.New();

    [Fact]
    public void A_film_replaced_by_its_encode_under_another_name_in_its_folder_is_recorded_with_the_saving()
    {
        var item = Discover(LibraryKind.Movies, (@"Salt Meridian (2023)\Salt Meridian (2023).mkv", 8_490_000_000));
        item.RecordProbe(item.MainFile.Id, TestData.DivxProfile(), TestData.Now);
        var before = ItemFiles.Of(item);

        item.ApplyScan(Candidate(LibraryKind.Movies, (@"Salt Meridian (2023)\Salt Meridian (2023) [x265].mkv", 4_960_000_000)), TestData.Now.AddDays(1));
        var change = ReplacementPolicy.Compare(Library, before, ItemFiles.Of(item), TestData.Now.AddDays(1)).ShouldNotBeNull();

        change.Kind.ShouldBe(FileChangeKind.OtherFiles);
        change.Title.ShouldBe("Salt Meridian (2023)");
        change.OldPaths.ShouldBe([@"Salt Meridian (2023)\Salt Meridian (2023).mkv"]);
        change.NewPaths.ShouldBe([@"Salt Meridian (2023)\Salt Meridian (2023) [x265].mkv"]);
        change.SavedBytes.ShouldBe(3_530_000_000);
        change.OldCodec.ShouldBe(TestData.DivxProfile().Video.Codec);
        change.NewCodec.ShouldBeNull("the new file is probed later in the scan");
        change.OldItemId.ShouldBe(item.Id);
        change.NewItemId.ShouldBe(item.Id);
    }

    [Fact]
    public void A_record_that_says_nothing_new_is_unchanged_since_the_previous_one()
    {
        var item = Discover(LibraryKind.Movies, (@"Lantern Street (2005)\Lantern Street (2005).mkv", 8_210_000_000));
        var drive = new DriveSpace(@"F:\", 10_000_812_470_272, 422_836_658_176);
        var before = LibrarySizeSnapshot.Record(Library, TestData.Now, SizeRecordSource.Scan, [item], drive);

        LibrarySizeSnapshot.Record(Library, TestData.Now.AddHours(1), SizeRecordSource.Scan, [item], drive with { FreeBytes = drive.FreeBytes - 200_000_000 })
            .IsUnchangedSince(before).ShouldBeTrue("a few hundred MB of other writes on the drive");
        LibrarySizeSnapshot.Record(Library, TestData.Now.AddHours(1), SizeRecordSource.Scan, [item], drive with { FreeBytes = drive.FreeBytes + 6_300_000_000 })
            .IsUnchangedSince(before).ShouldBeFalse("the drive freed 6 GB");
        LibrarySizeSnapshot.Record(Library, TestData.Now.AddHours(1), SizeRecordSource.Scan, [], drive).IsUnchangedSince(before).ShouldBeFalse();
        LibrarySizeSnapshot.Record(Library, TestData.Now.AddHours(1), SizeRecordSource.Scan, [item], drive).IsUnchangedSince(null).ShouldBeFalse();
        LibrarySizeSnapshot.Record(Library, TestData.Now.AddHours(1), SizeRecordSource.Scan, [item], drive)
            .IsUnchangedSince(LibrarySizeSnapshot.Record(Library, TestData.Now, SizeRecordSource.Baseline, [item], null)).ShouldBeFalse("the baseline knows no drive");
    }

    [Fact]
    public void Only_a_change_of_size_is_a_replacement()
    {
        var item = Discover(LibraryKind.Movies, (@"Lantern Street (2005)\Lantern Street (2005).mkv", 8_210_000_000));
        var before = ItemFiles.Of(item);
        item.ApplyScan(Candidate(LibraryKind.Movies, (@"Lantern Street (2005)\Lantern Street (2005).mkv", 1_900_000_000)), TestData.Now.AddDays(1));
        ReplacementPolicy.Compare(Library, before, ItemFiles.Of(item), TestData.Now).ShouldNotBeNull().Kind.ShouldBe(FileChangeKind.SameFile);

        // A new last-write time (re-tagged) or a renamed file of the same size is not a replacement.
        var renamed = Discover(LibraryKind.Movies, (@"Bramblewood (2015)\Bramblewood (2015).mkv", 5_910_000_000));
        var unchanged = ItemFiles.Of(renamed);
        renamed.ApplyScan(Candidate(LibraryKind.Movies, (@"Bramblewood (2015)\Bramblewood.2015.1080p.mkv", 5_910_000_000)), TestData.Now.AddDays(1));
        ReplacementPolicy.Compare(Library, unchanged, ItemFiles.Of(renamed), TestData.Now).ShouldBeNull();
    }

    [Fact]
    public void An_episode_whose_extension_changed_is_paired_with_its_missing_item_and_ambiguous_pairs_are_not_guessed()
    {
        var old = Discover(LibraryKind.Series, (@"Scalpel Row (2003)\Season 01\Scalpel Row - S01E02.avi", 700_000_000));
        var replaced = Discover(LibraryKind.Series, (@"Scalpel Row (2003)\Season 01\Scalpel Row - S01E02.mkv", 400_000_000));
        var other = Discover(LibraryKind.Series, (@"Scalpel Row (2003)\Season 01\Scalpel Row - S01E03.mkv", 400_000_000));

        var pairs = ReplacementPolicy.Pair(Library, [ItemFiles.Of(old)], [ItemFiles.Of(replaced), ItemFiles.Of(other)], TestData.Now);

        var change = pairs.ShouldHaveSingleItem();
        change.Kind.ShouldBe(FileChangeKind.OtherItem);
        change.OldItemId.ShouldBe(old.Id);
        change.NewItemId.ShouldBe(replaced.Id);
        change.Title.ShouldEndWith("S01E02");
        change.SavedBytes.ShouldBe(300_000_000);

        // Two new copies of the same episode: which one replaced the old file is not known.
        var copy = Discover(LibraryKind.Series, (@"Scalpel Row (2003)\Season 01\Scalpel Row - S01E02.mp4", 500_000_000));
        ReplacementPolicy.Pair(Library, [ItemFiles.Of(old)], [ItemFiles.Of(replaced), ItemFiles.Of(copy)], TestData.Now).ShouldBeEmpty();

        // A film moved to another folder with the same size is not a replacement.
        var before = Discover(LibraryKind.Movies, (@"Quickthorn (2011)\Quickthorn (2011).mkv", 7_040_000_000));
        var moved = Discover(LibraryKind.Movies, (@"Action\Quickthorn (2011)\Quickthorn (2011).mkv", 7_040_000_000));
        ReplacementPolicy.Pair(Library, [ItemFiles.Of(before)], [ItemFiles.Of(moved)], TestData.Now).ShouldBeEmpty();
    }

    [Fact]
    public void A_size_record_counts_the_present_items_and_their_files_and_keeps_the_drive()
    {
        var present = Discover(LibraryKind.Movies, (@"Movie (2000)\Movie (2000) CD1.avi", 700_000_000), (@"Movie (2000)\Movie (2000) CD2.avi", 600_000_000));
        var missing = Discover(LibraryKind.Movies, (@"Gone (2001)\Gone (2001).avi", 900_000_000));
        missing.MarkMissing(TestData.Now);

        var record = LibrarySizeSnapshot.Record(Library, TestData.Now, SizeRecordSource.Scan, [present, missing], new DriveSpace(@"F:\", 10_000_000_000_000, 362_700_000_000));

        (record.PresentItems, record.Files, record.Bytes, record.MissingItems).ShouldBe((1, 2, 1_300_000_000L, 1));
        record.Drive.ShouldNotBeNull().UsedBytes.ShouldBe(9_637_300_000_000);
        LibrarySizeSnapshot.Record(Library, TestData.Now, SizeRecordSource.Baseline, [present], null).Drive.ShouldBeNull();
    }

    private static MediaItem Discover(LibraryKind kind, params (string Path, long Size)[] files) =>
        MediaItem.Discover(Library, Candidate(kind, files), TestData.Now);

    private static MediaItemCandidate Candidate(LibraryKind kind, params (string Path, long Size)[] files) =>
        LibraryLayoutInterpreter.Interpret(new LibraryListing([.. files.Select(file => TestData.File(file.Path, file.Size))], [], []), kind, ScanOptions.Default).Single();
}
