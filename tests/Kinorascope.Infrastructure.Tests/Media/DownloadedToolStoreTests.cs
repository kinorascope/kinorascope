using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Transcoding;
using Kinorascope.Infrastructure.Configuration;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Media.Tools;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.Media;

/// <summary>The data folder's tools folder: its folders with their sizes and tools, and removals only directly inside it. A temp data folder.</summary>
public sealed class DownloadedToolStoreTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), $"mm-toolstore-{Guid.NewGuid():N}");
    private readonly DataFolderLayout _layout;
    private readonly DownloadedToolStore _store;

    public DownloadedToolStoreTests()
    {
        _layout = new DataFolderLayout(Path.Combine(_temp, "data"));
        _store = new DownloadedToolStore(_layout, new GuardedFileSystem(new ReadOnlyLibraryGuard(NullLogger<ReadOnlyLibraryGuard>.Instance)));
    }

    public void Dispose()
    {
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    [Fact]
    public void No_tools_folder_lists_nothing() => _store.List().ShouldBeEmpty();

    [Fact]
    public void Every_folder_is_listed_with_its_size_and_tool()
    {
        Write(@"ffmpeg-9.1\bin\ffmpeg.exe", 300);
        Write(@"ffmpeg-9.1\bin\ffprobe.exe", 200);
        Write(@"mkvtoolnix-103.0\mkvtoolnix\mkvmerge.exe", 50);
        Write(@"hdr10plus_tool-1.7.1\hdr10plus_tool.exe", 10);
        Write(@"something-else\note.txt", 5);
        Write("loose-file.txt", 7);

        var folders = _store.List();

        folders.Select(folder => folder.Name).ShouldBe(["ffmpeg-9.1", "hdr10plus_tool-1.7.1", "mkvtoolnix-103.0", "something-else"]);
        folders[0].Bytes.ShouldBe(500);
        folders[0].Tool.ShouldBe(HelperTool.Ffmpeg);
        folders[1].Tool.ShouldBe(HelperTool.Hdr10PlusTool);
        folders[2].Tool.ShouldBe(HelperTool.MkvToolNix);
        folders[3].Tool.ShouldBeNull();
    }

    [Fact]
    public void A_listed_folder_is_removed_and_its_size_returned()
    {
        Write(@"dovi_tool-2.3.1\dovi_tool.exe", 40);
        Write(@"ffmpeg-9.1\bin\ffmpeg.exe", 300);
        var dovi = _store.List()[0];

        _store.Remove(dovi).ShouldBe(40);

        Directory.Exists(dovi.Path).ShouldBeFalse();
        _store.List().ShouldHaveSingleItem().Name.ShouldBe("ffmpeg-9.1");
    }

    [Fact]
    public void Only_a_folder_directly_inside_the_tools_folder_can_be_removed()
    {
        Write(@"ffmpeg-9.1\bin\ffmpeg.exe", 300);
        var inner = new DownloadedToolFolder(Path.Combine(_layout.ToolsRoot, "ffmpeg-9.1", "bin"), "bin", null, 300, DateTime.UtcNow);
        var outside = new DownloadedToolFolder(_layout.FramesRoot, "frames", null, 0, DateTime.UtcNow);
        var tools = new DownloadedToolFolder(_layout.ToolsRoot, "tools", null, 0, DateTime.UtcNow);

        Should.Throw<InvalidOperationException>(() => _store.Remove(inner));
        Should.Throw<InvalidOperationException>(() => _store.Remove(outside));
        Should.Throw<InvalidOperationException>(() => _store.Remove(tools));
        File.Exists(Path.Combine(_layout.ToolsRoot, "ffmpeg-9.1", "bin", "ffmpeg.exe")).ShouldBeTrue();
    }

    private void Write(string relative, int bytes)
    {
        var path = Path.Combine(_layout.ToolsRoot, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
    }
}
