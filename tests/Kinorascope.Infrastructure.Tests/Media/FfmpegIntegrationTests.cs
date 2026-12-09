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

    [Fact]
    public async Task A_detail_map_finds_the_detailed_part_of_a_frame_and_the_crop_is_taken_there()
    {
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        var ct = TestContext.Current.CancellationToken;

        // A 1920 × 1080 clip: the left two thirds a flat grey, the right third a fractal full of detail.
        var clip = Path.Combine(_temp, "half.mkv");
        await RunFfmpegAsync(ffmpeg!, ct, "-v", "error", "-f", "lavfi", "-i", "color=c=gray:s=1280x1080:r=25:d=2", "-f", "lavfi", "-i", "mandelbrot=s=640x1080:r=25",
            "-filter_complex", "[0:v][1:v]hstack=shortest=1,format=yuv420p", "-c:v", "libx264", "-y", clip);
        var probe = new FfprobeMediaProbe(_locator, _runner, _settings, _layout, NullLogger<FfprobeMediaProbe>.Instance);
        var video = (await probe.ProbeAsync(clip, ct)).Value.Video;
        var capture = new FfmpegFrameCaptureService(_locator, _runner, _fileSystem, _layout, _settings, NullLogger<FfmpegFrameCaptureService>.Instance);
        var frame = Paths("f1");
        (await capture.CaptureAsync(new FrameCaptureRequest(clip, TimeSpan.FromSeconds(1), FrameKind.Sampled, video, frame, 1280, 320, 1024), ct))
            .IsSuccess.ShouldBeTrue();

        var map = await capture.MeasureDetailAsync(frame.ImageAbsolutePath, 1920, 1080, ct);

        map.IsSuccess.ShouldBeTrue(map.Error?.Message);
        (map.Value.Columns, map.Value.Rows).ShouldBe((60, 33));
        Enumerable.Range(40, 20).Sum(column => map.Value[column, 16]).ShouldBeGreaterThan(20 * 10, "the fractal has detail");
        Enumerable.Range(0, 38).Max(column => (int)map.Value[column, 16]).ShouldBeLessThan(4, "the grey has none");
        var at = CropPlacementPolicy.Place(map.Value, 1920, 1080, 1024, 1024);
        at.X.ShouldBe(1920 - 1024, "as far right as the crop fits");

        var crop = Paths("crop1");
        var cropped = await capture.CaptureAsync(new FrameCaptureRequest(clip, TimeSpan.FromSeconds(1), FrameKind.NativeCrop, video, crop, 1280, 320, 1024, at), ct);
        cropped.IsSuccess.ShouldBeTrue(cropped.Error?.Message);
        (cropped.Value.Width, cropped.Value.Height).ShouldBe((1024, 1024));
        cropped.Value.Metrics.Blur.ShouldBeGreaterThan(0);
        Directory.EnumerateDirectories(_layout.TempRoot).ShouldBeEmpty("the per-call working folders are removed");
    }

    private FramePaths Paths(string name) =>
        new($"{name}.jpg", Path.Combine(_layout.FramesRoot, $"{name}.jpg"), $"ai\\{name}.jpg", Path.Combine(_layout.FramesRoot, "ai", $"{name}.jpg"),
            $"thumbs\\{name}.jpg", Path.Combine(_layout.FramesRoot, "thumbs", $"{name}.jpg"));

    private static async Task RunFfmpegAsync(string ffmpeg, CancellationToken cancellationToken, params string[] arguments)
    {
        var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        await process.WaitForExitAsync(cancellationToken);
        process.ExitCode.ShouldBe(0, await process.StandardError.ReadToEndAsync(cancellationToken));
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
