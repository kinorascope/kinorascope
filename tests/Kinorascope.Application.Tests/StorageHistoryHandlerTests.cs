using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Catalog.Scanning;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

public sealed class StorageHistoryHandlerTests
{
    private static readonly DateTime Written = new(2020, 7, 14, 10, 0, 0, DateTimeKind.Utc);
    private readonly FakeStore _store = new();
    private readonly FakeClock _clock = new();
    private readonly FakeEncodes _encodes = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_history_starts_once_from_the_catalogue_dated_each_librarys_last_scan()
    {
        var scanned = Seed("Movies HD", @"D:\Movies HD", (@"Lantern Street (2005)\Lantern Street (2005).mkv", 8_210_000_000), (@"Bramblewood (2015)\Bramblewood (2015).mkv", 5_910_000_000));
        scanned.MarkScanned(new DateTime(2026, 10, 17, 14, 42, 48, DateTimeKind.Utc));
        Seed("Never scanned", @"G:\New");
        var handler = new RecordStorageBaselineHandler(_store, _store, _store, _store, NullLogger<RecordStorageBaselineHandler>.Instance);

        (await handler.HandleAsync(Ct)).ShouldBe(1);
        (await handler.HandleAsync(Ct)).ShouldBe(0, "a library that has records gets no second baseline");

        var baseline = _store.SizeSnapshots.ShouldHaveSingleItem();
        (baseline.Source, baseline.TakenAtUtc, baseline.PresentItems, baseline.Bytes).ShouldBe(
            (SizeRecordSource.Baseline, new DateTime(2026, 10, 17, 14, 42, 48, DateTimeKind.Utc), 2, 14_120_000_000L));
        baseline.Drive.ShouldBeNull("the drives of that day are unknown");
    }

    [Fact]
    public async Task The_history_lists_the_records_and_the_replacements_and_knows_which_came_from_an_encode()
    {
        var library = Seed("Movies HD", @"D:\Movies HD", (@"Salt Meridian (2023)\Salt Meridian (2023).mkv", 8_490_000_000), (@"Copperhand (2011)\Copperhand (2011).mkv", 7_040_000_000));
        var meridian = _store.Items[0];
        var copperhand = _store.Items[1];
        _store.SizeSnapshots.Add(LibrarySizeSnapshot.Record(library.Id, _clock.UtcNow.AddDays(-1), SizeRecordSource.Baseline, _store.Items, null));

        // Salt Meridian replaced by its encode (4,958,432,883 bytes), Copperhand by a release of a real choice.
        _store.FileChanges.Add(Replace(library, meridian, @"Salt Meridian (2023)\Salt Meridian (2023) [x265].mkv", 4_958_432_883));
        _store.FileChanges.Add(Replace(library, copperhand, @"Copperhand (2011)\Copperhand (2011) 1080p.mkv", 6_000_000_000));
        var encode = TranscodeEntry.Queue(meridian.Id, "Salt Meridian (2023)", @"D:\Movies HD\Salt Meridian (2023)\Salt Meridian (2023).mkv", 8_490_000_000, Written,
            "1080p H.264", TranscodeSettings.Default, @"G:\Encodes\Salt Meridian (2023)\Salt Meridian (2023) [x265].mkv", [], 1, _clock.UtcNow).Value;
        encode.Start(@"I:\log.txt", _clock.UtcNow);
        encode.Complete(new TranscodeResult(4_958_432_883, TimeSpan.FromHours(3.4), 13.8, 94.6, 93.2, HdrMode.Sdr, X265Preset.Slow, "ffmpeg", [], []), _clock.UtcNow);
        _encodes.Entries.Add(encode);

        var history = await new GetStorageHistoryHandler(_store, _store, _encodes).HandleAsync(Ct);

        history.Records.ShouldHaveSingleItem().Library.ShouldBe("Movies HD");
        history.Replacements.Count.ShouldBe(2);
        history.Replacements.Single(r => r.Title == "Salt Meridian (2023)").FromEncode.ShouldBeTrue();
        history.Replacements.Single(r => r.Title == "Copperhand (2011)").FromEncode.ShouldBeFalse();
        history.SavedBytes.ShouldBe(8_490_000_000 - 4_958_432_883 + 1_040_000_000);
        history.FromEncodes.ShouldBe(1);
        history.SinceUtc.ShouldBe(_clock.UtcNow.AddDays(-1));
    }

    [Fact]
    public void Only_the_records_where_a_library_changed_are_shown_and_the_drive_keeps_every_record()
    {
        // The user's DivX and HD libraries on one drive (19 October): DivX kept its 4,147 titles over three syncs while HD shrank, then
        // one DivX film went.
        var divx = LibraryId.New();
        var hd = LibraryId.New();
        var at = new DateTime(2026, 10, 19, 8, 0, 0, DateTimeKind.Utc);
        LibrarySizePoint Point(LibraryId id, string name, int minutes, int items, long bytes, long free) =>
            new(id, name, at.AddMinutes(minutes), SizeRecordSource.Scan, items, items + 398, bytes, 0, new DriveSpace(@"F:\", 16_000_000_000_000, free));
        var history = new StorageHistory(
        [
            Point(divx, "Movies DivX", 0, 4147, 3_998_772_854_811, 414_416_433_152),
            Point(hd, "Movies HD", 0, 1767, 5_536_727_043_864, 414_416_433_152),
            Point(divx, "Movies DivX", 120, 4147, 3_998_772_854_811, 414_416_433_152),
            Point(hd, "Movies HD", 120, 1763, 5_533_641_923_939, 417_734_381_568),
            Point(divx, "Movies DivX", 170, 4147, 3_998_772_854_811, 417_734_381_568),
            Point(divx, "Movies DivX", 180, 4146, 3_998_043_644_467, 418_463_592_448),
        ], []);

        history.Changes.Select(record => (record.Library, record.PresentItems, record.TakenAtUtc)).ShouldBe(
        [
            ("Movies DivX", 4147, at),
            ("Movies HD", 1767, at),
            ("Movies HD", 1763, at.AddMinutes(120)),
            ("Movies DivX", 4146, at.AddMinutes(180)),
        ]);
        history.Records.Count.ShouldBe(6, "the free space of the drive keeps every record");
    }

    private Library Seed(string name, string root, params (string Path, long Size)[] files)
    {
        var library = Library.Create(name, root, LibraryKind.Movies, ScoringProfile.HighDefinition, _clock.UtcNow);
        _store.Libraries.Add(library);
        foreach (var (path, size) in files)
        {
            var candidate = LibraryLayoutInterpreter.Interpret(new LibraryListing([new ScannedFile(path, size, Written)], [], []), LibraryKind.Movies, ScanOptions.Default).Single();
            _store.Items.Add(MediaItem.Discover(library.Id, candidate, _clock.UtcNow));
        }

        return library;
    }

    private LibraryFileChange Replace(Library library, MediaItem item, string newPath, long newSize)
    {
        var before = ItemFiles.Of(item);
        var candidate = LibraryLayoutInterpreter.Interpret(new LibraryListing([new ScannedFile(newPath, newSize, Written.AddYears(6))], [], []), LibraryKind.Movies, ScanOptions.Default).Single();
        item.ApplyScan(candidate, _clock.UtcNow);
        return ReplacementPolicy.Compare(library.Id, before, ItemFiles.Of(item), _clock.UtcNow).ShouldNotBeNull();
    }

    private sealed class FakeEncodes : ITranscodeEntryRepository
    {
        public List<TranscodeEntry> Entries { get; } = [];

        public Task<TranscodeEntry?> GetAsync(TranscodeEntryId id, CancellationToken cancellationToken) => Task.FromResult(Entries.FirstOrDefault(e => e.Id == id));

        public Task<IReadOnlyList<TranscodeEntry>> GetOpenAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TranscodeEntry>>([]);

        public Task<IReadOnlyList<TranscodeEntry>> GetFinishedAsync(MediaItemId? mediaItemId, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TranscodeEntry>>([.. Entries.Where(e => e.IsFinished)]);

        public Task<int> GetLastPositionAsync(CancellationToken cancellationToken) => Task.FromResult(0);

        public void Add(TranscodeEntry entry) => Entries.Add(entry);

        public void Remove(TranscodeEntry entry) => Entries.Remove(entry);
    }
}
