using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Bitrate;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Bitrate;
using Kinorascope.Domain.Common;
using Kinorascope.Infrastructure.Configuration;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Media;
using Kinorascope.Infrastructure.Media.Bitrate;
using Kinorascope.Infrastructure.Persistence;
using Kinorascope.Infrastructure.Persistence.Repositories;
using Kinorascope.Infrastructure.Processes;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.Media;

/// <summary>
/// The bitrate &amp; sound measurement: FFprobe's streams, FFmpeg's <c>framecrc</c> and
/// <c>ametadata</c> lines, a range of packets, one real read of a generated clip, and the profile stored in SQLite.
/// </summary>
public sealed class BitrateProfilerTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), $"mm-bitrate-{Guid.NewGuid():N}");
    private readonly DataFolderLayout _layout;
    private readonly GuardedFileSystem _fileSystem;
    private readonly FfmpegToolLocator _locator;
    private readonly ExternalProcessRunner _runner = new(NullLogger<ExternalProcessRunner>.Instance);

    public BitrateProfilerTests()
    {
        _layout = new DataFolderLayout(Path.Combine(_temp, "data"));
        _fileSystem = new GuardedFileSystem(new ReadOnlyLibraryGuard(NullLogger<ReadOnlyLibraryGuard>.Instance));
        Infrastructure.DependencyInjection.EnsureDataFolder(_layout, _fileSystem);
        var settings = Substitute.For<ISettingsStore>();
        settings.Current.Returns(new AppSettings());
        _locator = new FfmpegToolLocator(settings);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    [Fact]
    public void The_streams_skip_a_cover_picture_and_list_every_audio_track()
    {
        const string json = """
            {"streams":[
              {"index":0,"codec_name":"mjpeg","codec_type":"video","width":213,"height":120,"r_frame_rate":"90000/1","avg_frame_rate":"0/0","disposition":{"default":0,"attached_pic":1}},
              {"index":1,"codec_name":"hevc","codec_type":"video","width":1920,"height":864,"r_frame_rate":"24000/1001","avg_frame_rate":"24000/1001","color_transfer":"smpte2084","disposition":{"default":1,"attached_pic":0}},
              {"index":2,"codec_name":"ac3","codec_type":"audio","channels":6,"disposition":{"default":0,"attached_pic":0},"tags":{"language":"eng"}},
              {"index":3,"codec_name":"dts","codec_type":"audio","channels":6,"disposition":{"default":1,"attached_pic":0},"tags":{"LANGUAGE":"srp","title":"Sinhronizacija"}}
            ],"format":{"duration":"8931.712000"}}
            """;

        var facts = FfmpegBitrateProfiler.ParseFacts(json);

        (facts.VideoStreamIndex, facts.VideoCodec, facts.Width, facts.Height, facts.IsHdr).ShouldBe((1, "hevc", 1920, 864, true));
        facts.FrameRate.ShouldBe(23.976, 0.001);
        facts.DurationSeconds.ShouldBe(8931.712, 1e-6);
        facts.AudioTracks.Select(t => (t.AudioIndex, t.StreamIndex, t.Language, t.Codec)).ShouldBe([(0, 2, "eng", "ac3"), (1, 3, "srp", "dts")]);
        facts.DefaultTrack!.AudioIndex.ShouldBe(1);
        facts.AudioTracks[1].Title.ShouldBe("Sinhronizacija");
        Should.Throw<InvalidOperationException>(() => FfmpegBitrateProfiler.ParseFacts("""{"streams":[{"index":0,"codec_type":"audio"}]}"""));
    }

    [Fact]
    public void Framecrc_lines_give_frames_in_presentation_order_with_their_key_flags()
    {
        // Recorded from a documentary episode (a real x265 encode: B-frames, the first packet a key frame without "F=".
        string[] lines =
        [
            "#tb 0: 1/1000",
            "#media_type 0: video",
            "0,        -83,          0,       41,     3037, 0x31006fbd",
            "0,        -42,        209,       41,      121, 0x77e61a40, F=0x0",
            "0,          0,        125,       41,      109, 0x04f2137a, F=0x0",
            "0,         42,         42,       41,      113, 0x07f1155f, F=0x0",
            "0,         83,         83,       41,      113, 0x02931551, F=0x0",
            "0,        125, -9223372036854775808,  41,      100, 0x00000000, F=0x1",
        ];

        var frames = FfmpegBitrateProfiler.ParseFramecrc(lines, 23.976);

        frames.Count.ShouldBe(6);
        frames.StartSeconds.ShouldBe(0);
        frames.Times.ShouldBe([0, 0.042, 0.083, 0.125, 0.125, 0.209], 1e-9);
        frames.Sizes.ShouldBe([3037, 113, 113, 109, 100, 121]);
        frames.Keys.ShouldBe([true, false, false, false, true, false]);
        FfmpegBitrateProfiler.ParseFramecrc(["#tb 0: 1/90000", "0, 180000, 180000, 3750, 500, 0x0"], 24).StartSeconds.ShouldBe(2, 1e-9);
    }

    [Fact]
    public void Momentary_lines_become_bytes_and_a_non_number_is_silence()
    {
        string[] lines =
        [
            "frame:0    pts:0       pts_time:0",
            "lavfi.r128.M=-120.691",
            "frame:1    pts:4800    pts_time:0.1",
            "lavfi.r128.M=-23.4",
            "lavfi.r128.M=-inf",
            "lavfi.r128.M=nan",
            "lavfi.r128.S=-20",
        ];

        FfmpegBitrateProfiler.ParseMomentary(lines).ShouldBe([LoudnessScale.ToByte(-120.691), LoudnessScale.ToByte(-23.4), LoudnessScale.Silence, LoudnessScale.Silence]);
    }

    [Fact]
    public void A_range_of_packets_keeps_the_frames_from_its_start()
    {
        string[] lines = ["2338.400000,2338.358000,3000,K__", "2340.000000,2339.958000,900,___", "2340.042000,2340.000000,800,___", "2342.500000,2342.458000,700,___", "N/A,2341.000000,600,___", ""];
        var request = new BitrateFrameRequest("x.mkv", 0, 0.5, 2339.5, 2342, 56_001);

        var window = FfmpegBitrateProfiler.ParsePacketWindow(lines, request);

        window.Times.ShouldBe([2339.5, 2339.542, 2340.5], 1e-9);
        window.Sizes.ShouldBe([900, 800, 600]);
        window.FirstNumber.ShouldBe(56_001);
        window.Covers(2339.5, 2342).ShouldBeTrue();
    }

    [Fact]
    public void The_measurement_reads_the_video_once_and_every_chosen_track_with_relative_outputs()
    {
        var facts = new BitrateFileFacts(1, "hevc", 1920, 1080, 25, 60, false, []);
        var arguments = FfmpegBitrateProfiler.MeasureArguments(new BitrateMeasureRequest(@"G:\Series\a.mkv", facts, true, [0, 2]));

        string.Join(' ', arguments).ShouldBe(
            @"-nostdin -hide_banner -v error -nostats -progress pipe:1 -i G:\Series\a.mkv -map 0:1 -c copy -f framecrc packets.txt " +
            "-map 0:a:0 -af aformat=channel_layouts=stereo|mono,ebur128=metadata=1,ametadata=mode=print:key=lavfi.r128.M:file=loud-0.txt -f null - " +
            "-map 0:a:2 -af aformat=channel_layouts=stereo|mono,ebur128=metadata=1,ametadata=mode=print:key=lavfi.r128.M:file=loud-2.txt -f null -");
    }

    [Fact]
    public async Task A_generated_clip_is_measured_in_one_read_its_frames_read_again_and_its_profile_stored()
    {
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null || _locator.FindFfprobe() is null, "FFmpeg is not installed.");
        var clip = Path.Combine(_temp, "clip.mkv");
        await RunAsync(ffmpeg!, ["-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=20", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=20",
            "-f", "lavfi", "-i", "anullsrc=channel_layout=5.1:sample_rate=48000:duration=20", "-map", "0", "-map", "1", "-map", "2",
            "-c:v", "libx264", "-preset", "veryfast", "-g", "50", "-c:a", "aac", "-shortest", "-disposition:a:1", "default", "-y", clip]);
        var profiler = new FfmpegBitrateProfiler(_locator, _runner, _layout, _fileSystem, NullLogger<FfmpegBitrateProfiler>.Instance);

        var facts = await profiler.ReadFactsAsync(clip, Ct);
        facts.AudioTracks.Count.ShouldBe(2);
        facts.DefaultTrack!.AudioIndex.ShouldBe(1);
        var shares = new List<double>();
        var measured = await profiler.MeasureAsync(new BitrateMeasureRequest(clip, facts, true, [0, 1]), new SyncProgress(shares), Ct);

        measured.Frames.Count.ShouldBe(500);
        measured.Frames.Keys.Count(key => key).ShouldBe(10);
        measured.Frames.Times[^1].ShouldBe(19.96, 0.01);
        var tone = measured.Loudness.Single(l => l.AudioIndex == 0).Momentary;
        tone.Count.ShouldBeInRange(198, 202);
        LoudnessScale.ToLufs(tone[100]).ShouldBeInRange(-25, -10);
        measured.Loudness.Single(l => l.AudioIndex == 1).Momentary.ShouldAllBe(value => !LoudnessScale.IsSound(value));
        shares[^1].ShouldBe(1);
        Directory.EnumerateFileSystemEntries(Path.Combine(_layout.TempRoot, "bitrate")).ShouldBeEmpty();

        var series = BitrateSeries.FromFrames(measured.Frames, facts.DurationSeconds, keepFrames: false);
        var window = await profiler.ReadFramesAsync(new BitrateFrameRequest(clip, facts.VideoStreamIndex, measured.Frames.StartSeconds, 10, 12, series.FramesBefore(10) + 1), Ct);
        window.Count.ShouldBe(50);
        window.FirstNumber.ShouldBe(251);
        window.Sizes.ShouldBe(measured.Frames.Sizes.Skip(250).Take(50));
        window.Keys[0].ShouldBeTrue();

        var picture = await profiler.GrabPictureAsync(new BitratePictureRequest(clip, facts.VideoStreamIndex, 5, measured.Frames.StartSeconds, false, 320), Ct);
        File.Exists(picture).ShouldBeTrue();

        // Stored and read back through the repository.
        var info = new FileInfo(clip);
        var profile = BitrateProfile.Record(new BitrateSubject(MediaFileId.New(), MediaItemId.New(), clip, "Clip", info.Length, info.LastWriteTimeUtc), facts,
            measured.Frames, measured.Loudness, BitrateDetail.PerFrame, DateTime.UtcNow, measured.Took);
        var database = Path.Combine(_temp, "catalog.db3");
        await using (var db = Context(database))
        {
            await new DatabaseInitializer(db).InitializeAsync(Ct);
            var repository = new BitrateProfileRepository(db);
            repository.Add(profile);
            await db.SaveChangesAsync(Ct);
        }

        await using (var db = Context(database))
        {
            var repository = new BitrateProfileRepository(db);
            var loaded = (await repository.GetForFilesAsync([profile.FileId!.Value], Ct)).ShouldHaveSingleItem();
            loaded.Series().Frames!.Sizes.ShouldBe(measured.Frames.Sizes);
            loaded.Tracks.Count(t => t.IsMeasured).ShouldBe(2);
            loaded.Tracks.Single(t => t.AudioIndex == 0).IntegratedLufs!.Value.ShouldBeInRange(-25, -10);
            loaded.IsCurrentFor(info.Length, info.LastWriteTimeUtc).ShouldBeTrue();
            var summary = (await repository.GetSummariesAsync(Ct)).ShouldHaveSingleItem();
            (summary.StoredBytes, summary.Detail, summary.Role).ShouldBe((profile.StoredBytes, BitrateDetail.PerFrame, BitrateProfileRole.Current));
            summary.HighestKbps.ShouldBe(profile.HighestKbps);
            summary.HighestKbps!.Value.ShouldBeGreaterThan(summary.AverageKbps);
            summary.WeakestMinuteKbps.ShouldBeNull(); // a 20-s clip has no minute
            loaded.HighestKbps.ShouldBe(profile.HighestKbps);
            (await repository.GetForItemAsync(profile.ItemId!.Value, Ct)).ShouldHaveSingleItem();
            (await repository.RemoveForItemsAsync([profile.ItemId!.Value], Ct)).ShouldBe(1);
        }
    }

    private static KinorascopeDbContext Context(string path) =>
        new(new DbContextOptionsBuilder<KinorascopeDbContext>()
            .UseSqlite(global::Kinorascope.Infrastructure.Persistence.DependencyInjection.BuildConnectionString(path))
            .UseSnakeCaseNamingConvention()
            .Options);

    private static async Task RunAsync(string ffmpeg, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-v", "error" }.Concat(arguments))
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var error = await process.StandardError.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        process.ExitCode.ShouldBe(0, error);
    }

    private sealed class SyncProgress(List<double> shares) : IProgress<double>
    {
        public void Report(double value)
        {
            lock (shares)
            {
                shares.Add(value);
            }
        }
    }
}
