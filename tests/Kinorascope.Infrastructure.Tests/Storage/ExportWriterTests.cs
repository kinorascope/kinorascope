using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Domain.Analysis;
using Kinorascope.Infrastructure.ClaudeCli.Assessment;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Imaging;
using Kinorascope.Infrastructure.Storage;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.Storage;

public sealed class ExportWriterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"mm-export-{Guid.NewGuid():N}");

    [Fact]
    public async Task Export_files_are_written_as_utf8_with_lf_inside_the_exports_folder()
    {
        var dataFolder = Substitute.For<IDataFolder>();
        dataFolder.ExportsRoot.Returns(Path.Combine(_root, "data", "exports"));
        var guard = new ReadOnlyLibraryGuard(NullLogger<ReadOnlyLibraryGuard>.Instance);
        guard.SetLibraryRoots([Path.Combine(_root, "library")]);
        var writer = new ExportWriter(dataFolder, new GuardedFileSystem(guard));

        var folder = writer.CreateFolder("dataset-test");
        await using (var text = folder.CreateText("items.csv"))
        {
            await text.WriteLineAsync("a,b");
            await text.WriteLineAsync("Šibenik,ž");
        }

        var bytes = await File.ReadAllBytesAsync(Path.Combine(folder.AbsolutePath, "items.csv"), TestContext.Current.CancellationToken);
        bytes[0].ShouldNotBe((byte)0xEF); // no BOM
        System.Text.Encoding.UTF8.GetString(bytes).ShouldBe("a,b\nŠibenik,ž\n");
        folder.AbsolutePath.ShouldStartWith(Path.Combine(_root, "data", "exports"));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("")]
    public void Folder_and_file_names_must_be_single_segments(string name)
    {
        var dataFolder = Substitute.For<IDataFolder>();
        dataFolder.ExportsRoot.Returns(Path.Combine(_root, "exports"));
        var writer = new ExportWriter(dataFolder, new GuardedFileSystem(new ReadOnlyLibraryGuard(NullLogger<ReadOnlyLibraryGuard>.Instance)));

        Should.Throw<ArgumentException>(() => writer.CreateFolder(name));
        Should.Throw<ArgumentException>(() => writer.CreateFolder("ok").CreateText(name));
    }

    [Fact]
    public void Exports_inside_a_library_are_refused()
    {
        var library = Path.Combine(_root, "library");
        var dataFolder = Substitute.For<IDataFolder>();
        dataFolder.ExportsRoot.Returns(Path.Combine(library, "exports"));
        var guard = new ReadOnlyLibraryGuard(NullLogger<ReadOnlyLibraryGuard>.Instance);
        guard.SetLibraryRoots([library]);

        Should.Throw<ReadOnlyLibraryViolationException>(() => new ExportWriter(dataFolder, new GuardedFileSystem(guard)).CreateFolder("x"));
    }

    [Fact]
    public void Image_traces_record_the_size_actually_sent()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Samples", "images", "frame-720x288.jpg");

        var trace = Kinorascope.Infrastructure.Vision.ImageTraces.Describe([new VisionImage(path, FrameKind.Sampled, 3, TimeSpan.FromSeconds(1800))])
            .ShouldHaveSingleItem();

        trace.Kind.ShouldBe(FrameKind.Sampled);
        trace.Index.ShouldBe(3);
        trace.TimestampSeconds.ShouldBe(1800);
        trace.Width.ShouldBe(720);
        trace.Height.ShouldBe(288);
        trace.Bytes.ShouldBe(new FileInfo(path).Length);
        JpegDimensions.Read(path).ShouldBe((720, 288));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
