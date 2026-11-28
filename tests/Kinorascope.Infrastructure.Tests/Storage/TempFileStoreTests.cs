using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Infrastructure.Configuration;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Storage;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.Storage;

/// <summary>The data folder's temp: what each folder holds, its size, and removals only inside temp. A temp data folder.</summary>
public sealed class TempFileStoreTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), $"mm-tempstore-{Guid.NewGuid():N}");
    private readonly DataFolderLayout _layout;
    private readonly TempFileStore _store;

    public TempFileStoreTests()
    {
        _layout = new DataFolderLayout(Path.Combine(_temp, "data"));
        var fileSystem = new GuardedFileSystem(new ReadOnlyLibraryGuard(NullLogger<ReadOnlyLibraryGuard>.Instance));
        _store = new TempFileStore(_layout, fileSystem);
    }

    public void Dispose()
    {
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    [Fact]
    public void Each_folder_of_temp_is_known_by_what_it_holds_and_only_items_inside_temp_are_removed()
    {
        const string Id = "01a15059-1fcc-7e1f-bd8f-a8c4e4df5dcf";
        Write(Path.Combine("encode", Id, "part-0001.mkv"), 1000);
        Write(Path.Combine("encode", Id + "-verify", "vmaf-1.json"), 20);
        Write(Path.Combine("segments", Id, "suggest", "seg-101.mkv"), 300);
        Write(Path.Combine("segments", Id, "seg-1.mkv"), 50);
        Write(Path.Combine("compare", Id, "ref-127824.png"), 7);
        Write(Path.Combine("encode-bench", "bench.log"), 442);
        Write("loose.txt", 3);

        var items = _store.List().OrderBy(item => item.Path, StringComparer.Ordinal).ToList();

        items.Select(item => (Path.GetRelativePath(_layout.TempRoot, item.Path), item.Kind, item.EntryKey, item.Bytes)).ShouldBe(
        [
            (Path.Combine("compare", Id), TempItemKind.CompareFrames, Id, 7L),
            ("encode-bench", TempItemKind.Other, null, 442L),
            (Path.Combine("encode", Id), TempItemKind.EncodeParts, Id, 1000L),
            (Path.Combine("encode", Id + "-verify"), TempItemKind.Verification, Id, 20L),
            ("loose.txt", TempItemKind.Other, null, 3L),
            (Path.Combine("segments", Id), TempItemKind.TestSegments, Id, 350L),
        ]);

        var segments = items.Single(item => item.Kind == TempItemKind.TestSegments);
        _store.Remove(segments).ShouldBe(350);
        Directory.Exists(segments.Path).ShouldBeFalse();
        _store.Remove(items.Single(item => item.Path.EndsWith("loose.txt", StringComparison.Ordinal))).ShouldBe(3);
        _store.List().Count.ShouldBe(4);

        // Never anything outside temp, whatever the item says.
        var outside = Path.Combine(_temp, "keep");
        Directory.CreateDirectory(outside);
        Should.Throw<InvalidOperationException>(() => _store.Remove(new TempItem(outside, TempItemKind.Other, null, 0, DateTime.UtcNow)));
        Should.Throw<InvalidOperationException>(() => _store.Remove(new TempItem(Path.Combine(_layout.TempRoot, "..", "keep"), TempItemKind.Other, null, 0, DateTime.UtcNow)));
        Should.Throw<InvalidOperationException>(() => _store.Remove(new TempItem(_layout.TempRoot, TempItemKind.Other, null, 0, DateTime.UtcNow)));
        Directory.Exists(outside).ShouldBeTrue();
        Directory.Exists(_layout.TempRoot).ShouldBeTrue();
    }

    private void Write(string relative, int bytes)
    {
        var path = Path.Combine(_layout.TempRoot, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
    }
}
