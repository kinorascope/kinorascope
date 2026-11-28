using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Infrastructure.Configuration;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Media;
using Kinorascope.Infrastructure.Media.Capture;
using Kinorascope.Infrastructure.Media.Probing;
using Kinorascope.Infrastructure.Processes;
using NSubstitute;
using Shouldly;
using Xunit;
using Kinorascope.Infrastructure.Imaging;

namespace Kinorascope.Infrastructure.Tests.Media;

/// <summary>
/// End-to-end FFprobe/FFmpeg tests on a synthetic clip generated with <c>lavfi testsrc2</c> in a temp folder —
/// the real media libraries are never touched. Skipped when FFmpeg is not installed.
/// </summary>
public sealed class FfmpegIntegrationTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), $"mm-ffmpeg-{Guid.NewGuid():N}");
    private readonly DataFolderLayout _layout;
    private readonly GuardedFileSystem _fileSystem;
    private readonly ISettingsStore _settings;
    private readonly FfmpegToolLocator _locator;
    private readonly ExternalProcessRunner _runner = new(NullLogger<ExternalProcessRunner>.Instance);

    public FfmpegIntegrationTests()
    {
        _layout = new DataFolderLayout(Path.Combine(_temp, "data"));
        _fileSystem = new GuardedFileSystem(new ReadOnlyLibraryGuard(NullLogger<ReadOnlyLibraryGuard>.Instance));
        Infrastructure.DependencyInjection.EnsureDataFolder(_layout, _fileSystem);
        _settings = Substitute.For<ISettingsStore>();
        _settings.Current.Returns(new AppSettings());
        _locator = new FfmpegToolLocator(_settings);
    }

    public void Dispose()
    {
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    [Fact]
    public async Task Probe_and_capture_a_synthetic_clip()
    {
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        var ct = TestContext.Current.CancellationToken;
        var clip = Path.Combine(_temp, "clip.mkv");
        await CreateClipAsync(ffmpeg!, clip, ct);

        var probe = new FfprobeMediaProbe(_locator, _runner, _settings, _layout, NullLogger<FfprobeMediaProbe>.Instance);
        var profile = await probe.ProbeAsync(clip, ct);
        profile.IsSuccess.ShouldBeTrue(profile.Error?.Message);
        profile.Value.Video.Width.ShouldBe(1920);
        profile.Value.Duration.TotalSeconds.ShouldBe(10, 0.5);

        var capture = new FfmpegFrameCaptureService(_locator, _runner, _fileSystem, _layout, _settings, NullLogger<FfmpegFrameCaptureService>.Instance);
        var paths = new FramePaths(
            "f1.jpg", Path.Combine(_layout.FramesRoot, "f1.jpg"),
            "ai\\f1.jpg", Path.Combine(_layout.FramesRoot, "ai", "f1.jpg"),
            "thumbs\\f1.jpg", Path.Combine(_layout.FramesRoot, "thumbs", "f1.jpg"));
        var result = await capture.CaptureAsync(
            new FrameCaptureRequest(clip, TimeSpan.FromSeconds(5), FrameKind.Sampled, profile.Value.Video, paths, 1280, 320, 1024), ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Message);
        result.Value.Width.ShouldBe(1920);
        result.Value.Height.ShouldBe(1080);
        result.Value.AiImageCreated.ShouldBeTrue();
        result.Value.TonemapMethod.ShouldBe(TonemapMethod.None);
        result.Value.Metrics.LumaAverage.ShouldBeGreaterThan(20);
        File.Exists(paths.ThumbnailAbsolutePath).ShouldBeTrue();
        JpegDimensions.Read(paths.AiImageAbsolutePath)!.Value.Width.ShouldBe(1280);
        Directory.EnumerateDirectories(_layout.TempRoot).ShouldBeEmpty("the per-call working folder is removed");
    }

    private static async Task CreateClipAsync(string ffmpeg, string output, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=25:duration=10", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-y", output })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        await process.WaitForExitAsync(cancellationToken);
        process.ExitCode.ShouldBe(0, await process.StandardError.ReadToEndAsync(cancellationToken));
    }
}
