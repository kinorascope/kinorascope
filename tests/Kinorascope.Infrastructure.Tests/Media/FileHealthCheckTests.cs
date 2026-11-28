using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Health;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Health;
using Kinorascope.Infrastructure.Configuration;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Media;
using Kinorascope.Infrastructure.Media.Health;
using Kinorascope.Infrastructure.Processes;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.Media;

/// <summary>
/// File health: the container readers on small constructed files (the cases found in real libraries), the zero
/// sampler, FFmpeg's output parsers, and a real check and remux of generated clips.
/// </summary>
public sealed class FileHealthCheckTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), $"mm-health-{Guid.NewGuid():N}");
    private readonly DataFolderLayout _layout;
    private readonly GuardedFileSystem _fileSystem;
    private readonly FfmpegToolLocator _locator;
    private readonly ExternalProcessRunner _runner = new(NullLogger<ExternalProcessRunner>.Instance);

    public FileHealthCheckTests()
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
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    [Fact]
    public void An_avi_s_index_cut_off_picture_and_missing_index_tail_are_told_apart()
    {
        // A complete AVI with its idx1.
        ContainerStructureReader.Read(new MemoryStream(Avi(movi: 1000, index: true))).ShouldBe(new ContainerFacts(ContainerKind.Avi, true));

        // A film without an index: complete, no idx1.
        ContainerStructureReader.Read(new MemoryStream(Avi(movi: 1000, index: false))).ShouldBe(new ContainerFacts(ContainerKind.Avi, false));

        // A film with zeros where the index should be (preallocated, never finished).
        var zeros = Avi(movi: 1000, index: false, zerosAfter: 4096);
        ContainerStructureReader.Read(new MemoryStream(zeros)).ShouldBe(new ContainerFacts(ContainerKind.Avi, false));

        // An episode cut short: the movi list says 3 MB, the file holds 1,000 bytes of it.
        var cut = Avi(movi: 1000, index: false, declaredMovi: 3_000_000);
        var facts = ContainerStructureReader.Read(new MemoryStream(cut));
        (facts.MissingPictureBytes, facts.MissingIndexBytes).ShouldBe((3_000_000L - 1000, 0L));

        // A film whose RIFF size says 3,124 bytes more (the index tail), the picture complete.
        var tail = Avi(movi: 1000, index: true, riffExtra: 3124);
        ContainerStructureReader.Read(new MemoryStream(tail)).ShouldBe(new ContainerFacts(ContainerKind.Avi, true, 0, 3124));
    }

    [Fact]
    public void A_matroska_segment_past_the_end_and_its_cues_are_read()
    {
        ContainerStructureReader.Read(new MemoryStream(Mkv(present: 5000, declared: 5000, cues: true))).ShouldBe(new ContainerFacts(ContainerKind.Matroska, true));
        ContainerStructureReader.Read(new MemoryStream(Mkv(present: 5000, declared: 5000, cues: false))).ShouldBe(new ContainerFacts(ContainerKind.Matroska, false));

        // An episode whose last 126 KB (the Cues) are missing — the picture is complete.
        var cuesMissing = ContainerStructureReader.Read(new MemoryStream(Mkv(present: 5000, declared: 5000 + 126_506, cues: true, cuesAt: 5000 + 1000)));
        (cuesMissing.HasSeekIndex, cuesMissing.MissingPictureBytes, cuesMissing.MissingIndexBytes).ShouldBe(((bool?)false, 0L, 126_506L));

        // Half a file missing: the picture.
        ContainerStructureReader.Read(new MemoryStream(Mkv(present: 5000, declared: 5_000_000, cues: true, cuesAt: 4_900_000))).MissingPictureBytes.ShouldBe(4_995_000);
    }

    [Fact]
    public void An_mp4_s_moov_a_cut_mdat_and_garbage_after_the_end_are_read()
    {
        ContainerStructureReader.Read(new MemoryStream(Mp4(Box("ftyp", 16), Box("moov", 100), Box("mdat", 5000)))).ShouldBe(new ContainerFacts(ContainerKind.Mp4, true));
        var cut = ContainerStructureReader.Read(new MemoryStream(Mp4(Box("ftyp", 16), Box("moov", 100), Box("mdat", 5000, present: 1000))));
        cut.MissingPictureBytes.ShouldBe(4000);

        // A film whose bytes after 'free' are no box any more.
        var garbage = Mp4(Box("ftyp", 16), Box("moov", 100), Box("mdat", 500), Box("free", 8), [0xA7, 0x46, 0x7E, 0x01, 0xFF, 0xFE, 0x10, 0x00, 1, 2, 3, 4]);
        ContainerStructureReader.Read(new MemoryStream(garbage)).ShouldBe(new ContainerFacts(ContainerKind.Mp4, true, TrailingBytes: 12));
    }

    [Theory]
    [InlineData("4F676753000200000000", ContainerKind.Ogg)]
    [InlineData("000001BA440004000401", ContainerKind.MpegPs)]
    [InlineData("474000100000B00D0001", ContainerKind.MpegTs)]
    [InlineData("3026B2758E66CF11A6D9", ContainerKind.Asf)]
    [InlineData("464C5601050000000900", ContainerKind.Flv)]
    [InlineData("52494646AAAAAAAA43445841", ContainerKind.Cdxa)]
    [InlineData("00000000000000000000", ContainerKind.Zeros)]
    [InlineData("1A45DFA3A3428681", ContainerKind.Matroska)]
    [InlineData("0000002066747970", ContainerKind.Mp4)]
    [InlineData("DEADBEEF", ContainerKind.Unknown)]
    public void The_real_container_is_told_by_its_first_bytes(string hex, ContainerKind kind) =>
        ContainerStructureReader.Sniff(Convert.FromHexString(hex)).ShouldBe(kind);

    [Fact]
    public void The_zero_sampler_finds_an_unfinished_tail_and_a_file_starting_with_zeros()
    {
        var data = Enumerable.Repeat((byte)7, 10_000_000).ToArray();
        ZeroBlockSampler.Scan(new MemoryStream(data)).ShouldBe(new ZeroScan(64, 0, null, false));

        Array.Clear(data, 9_000_000, 1_000_000); // the last 10 %
        var tail = ZeroBlockSampler.Scan(new MemoryStream(data));
        (tail.ZeroSamples, tail.Share, tail.FirstZeroAt!.Value, tail.StartsWithZeros, tail.EndsWithZeros).ShouldBe((6, 6 / 64.0, 0.90625, false, true));

        // The first part (CD1) of a film: only the last block zeros (the index never written) — no share, the end marked.
        var index = Enumerable.Repeat((byte)7, 10_000_000).ToArray();
        Array.Clear(index, 10_000_000 - 70_000, 70_000);
        var indexOnly = ZeroBlockSampler.Scan(new MemoryStream(index));
        (indexOnly.ZeroSamples, indexOnly.EndsWithZeros).ShouldBe((0, true));

        var start = Enumerable.Repeat((byte)7, 2_000_000).ToArray();
        Array.Clear(start, 0, 70_000);
        ZeroBlockSampler.Scan(new MemoryStream(start)).StartsWithZeros.ShouldBeTrue();
    }

    [Fact]
    public void Ffmpeg_s_loudness_left_right_peak_and_stream_ends_are_parsed()
    {
        const string window = """
            [Parsed_ebur128_1 @ 0000] t: 3.9  TARGET:-23 LUFS    M: -24.1 S: -25.0     I: -25.4 LUFS       LRA:   0.0 LU
            [Parsed_ebur128_1 @ 0000] Summary:

              Integrated loudness:
                I:         -24.6 LUFS
                Threshold: -34.9 LUFS
            [Parsed_volumedetect_4 @ 0000] mean_volume: -38.0 dB
            [Parsed_volumedetect_4 @ 0000] max_volume: -12.6 dB
            """;
        FfmpegFileHealthChecker.ParseAudio(window).ShouldBe(((double?)-24.6, (double?)-12.6));
        FfmpegFileHealthChecker.ParseAudio("    I:         -inf LUFS\n max_volume: -inf dB").ShouldBe(((double?)-70, (double?)-91));
        FfmpegFileHealthChecker.ParseAudio("nothing").ShouldBe(((double?)null, (double?)null));

        const string packets = """
            {"packets": [
              {"stream_index": 0, "pts_time": "5600.000", "duration_time": "0.040"},
              {"stream_index": 1, "pts_time": "5602.900", "duration_time": "0.026"},
              {"stream_index": 0, "pts_time": "5602.160", "duration_time": "0.040"},
              {"stream_index": 2, "pts_time": "9000.000"},
              {"stream_index": 1, "pts_time": "N/A"}
            ]}
            """;
        var (video, audio) = FfmpegFileHealthChecker.ParseEnds(packets, 0, 1);
        (Math.Round(video!.Value, 3), Math.Round(audio!.Value, 3)).ShouldBe((5602.2, 5602.926));
        FfmpegFileHealthChecker.ParseEnds("{\r\n", 0, 1).ShouldBe(((double?)null, (double?)null));
    }

    [Fact]
    public void A_track_ffprobe_cannot_open_is_read_from_its_report_and_does_not_stop_the_check()
    {
        // A sitcom episode: Ogg named .avi, its Vorbis track without the headers — FFprobe's JSON stops at "{" with exit 1.
        FfmpegFileHealthChecker.ParseStreamsJson("{\r\n").ShouldBeNull();
        const string report = """
            [ogg @ 000001fdb95693c0] Headers mismatch for stream 1: expected 3 received 2.
            [vorbis @ 000001fdb956b700] Extradata missing.
            [ogg @ 000001fdb95693c0] Failed to open codec in avformat_find_stream_info
            [mpeg4 @ 000001fdb956abc0] looks like this file was encoded with (divx4/(old)xvid/opendivx) -> forcing low_delay flag
            [ogg @ 000001fdb95693c0] Could not find codec parameters for stream 1 (Audio: vorbis, 48000 Hz, 0 channels, fltp, 4294967 kb/s): unspecified number of channels
            Input #0, ogg, from 'S4E21 - The Spare Room.avi':
              Duration: 00:21:22.36, start: 0.000000, bitrate: 903 kb/s
              Stream #0:0: Video: mpeg4 (XVID / 0x44495658), yuv420p, 480x352 [SAR 1:1 DAR 15:11], 25 fps, 25 tbr, 25 tbn
              Stream #0:1(English): Audio: vorbis, 48000 Hz, 0 channels, fltp, 4294967 kb/s
                Metadata:
                  LANGUAGE        : English
            Could not open codec for input stream 1
            """;
        FfmpegFileHealthChecker.ParseStreamsReport(report).ShouldBe(new FfmpegFileHealthChecker.StreamFacts(1282.36, 0, 1, 0, "vorbis: Extradata missing"));

        // A whole report: a cover picture is no video, channel layouts count.
        const string fine = """
              Duration: 01:52:03.04, start: 0.000000, bitrate: 2203 kb/s
              Stream #0:0: Video: mjpeg (Baseline), yuvj420p, 600x900, 90k tbr, 90k tbn (attached pic)
              Stream #0:1[0x1e0](und): Video: h264 (High), yuv420p(progressive), 1920x1080, 23.98 fps
              Stream #0:2(eng): Audio: ac3, 48000 Hz, 5.1(side), fltp, 640 kb/s (default)
            """;
        FfmpegFileHealthChecker.ParseStreamsReport(fine).ShouldBe(new FfmpegFileHealthChecker.StreamFacts(6723.04, 1, 2, 6));
        FfmpegFileHealthChecker.ParseStreamsReport("  Stream #0:1: Audio: mp3, 44100 Hz, mono, fltp, 64 kb/s").AudioChannels.ShouldBe(1);
    }

    [Fact]
    public async Task A_generated_clip_is_healthy_and_its_zeroed_tail_and_wrong_extension_are_found()
    {
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        var clip = Path.Combine(_temp, "clip.mkv");
        await RunAsync(ffmpeg!, ["-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=60", "-f", "lavfi", "-i",
            "aevalsrc=0.2*sin(440*2*PI*t)|0.2*sin(660*2*PI*t):s=48000:d=60", "-c:v", "libx264", "-preset", "veryfast", "-c:a", "aac", "-shortest", "-y", clip]);
        var checker = new FfmpegFileHealthChecker(_locator, _runner, _layout, NullLogger<FfmpegFileHealthChecker>.Instance);

        var good = await checker.CheckAsync(new HealthCheckRequest(clip, 1, false, HealthCheckLevel.Full), Ct);
        (good.Container.Kind, good.HasVideo, good.AudioChannels, good.Windows.Count, good.FullErrors).ShouldBe((ContainerKind.Matroska, true, 2, 6, (int?)0));
        good.Ends!.DurationSeconds.ShouldBe(60, 0.5);
        good.Ends.VideoEndSeconds.ShouldNotBeNull().ShouldBe(60, 0.5);
        good.Ends.AudioEndSeconds.ShouldNotBeNull().ShouldBe(60, 0.5);
        good.Windows.ShouldAllBe(window => window.Errors == 0 && window.LoudnessLufs > -30);
        FileHealthPolicy.Evaluate(good).ShouldBeEmpty();

        // The same clip named .avi, its last third zeros (an unfinished download).
        var broken = Path.Combine(_temp, "broken.avi");
        var bytes = await File.ReadAllBytesAsync(clip, Ct);
        Array.Clear(bytes, bytes.Length * 2 / 3, bytes.Length - (bytes.Length * 2 / 3));
        await File.WriteAllBytesAsync(broken, bytes, Ct);
        var findings = FileHealthPolicy.Evaluate(await checker.CheckAsync(new HealthCheckRequest(broken, 1, false, HealthCheckLevel.Quick), Ct));
        findings.Select(f => f.Kind).ShouldContain(HealthFindingKind.ZeroFilled);
        findings.First(f => f.Kind == HealthFindingKind.ZeroFilled).Severity.ShouldBe(HealthSeverity.Problem);
        findings.Single(f => f.Kind == HealthFindingKind.WrongExtension).Detail.ShouldBe("mkv");
    }

    [Fact]
    public async Task An_avi_is_remuxed_into_matroska_in_the_given_folder()
    {
        var ffmpeg = _locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        var avi = Path.Combine(_temp, "old.avi");
        await RunAsync(ffmpeg!, ["-f", "lavfi", "-i", "testsrc2=size=320x240:rate=25:duration=8", "-f", "lavfi", "-i", "sine=duration=8", "-c:v", "mpeg4", "-q:v", "5",
            "-c:a", "libmp3lame", "-y", avi]);
        var output = Path.Combine(_temp, "encodes", "old.mkv");
        var remuxer = new FfmpegRemuxer(_locator, _runner, _fileSystem, _layout, NullLogger<FfmpegRemuxer>.Instance);

        var result = await remuxer.RemuxAsync(avi, output, Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Message);
        File.Exists(output).ShouldBeTrue();
        File.Exists(Path.ChangeExtension(output, ".partial.mkv")).ShouldBeFalse();
        ContainerStructureReader.Read(output).ShouldBe(new ContainerFacts(ContainerKind.Matroska, true));
    }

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

    private static byte[] Avi(int movi, bool index, int zerosAfter = 0, int declaredMovi = 0, int riffExtra = 0)
    {
        using var body = new MemoryStream();
        Chunk(body, "LIST", [.. "hdrl"u8.ToArray(), .. Chunk("avih", new byte[56])]);
        Chunk(body, "LIST", [.. "movi"u8.ToArray(), .. Enumerable.Repeat((byte)9, movi - 4)], declaredMovi > 0 ? declaredMovi : null);
        if (index && declaredMovi == 0)
        {
            Chunk(body, "idx1", new byte[64]);
        }

        body.Write(new byte[zerosAfter]);
        var riff = new MemoryStream();
        riff.Write("RIFF"u8);
        riff.Write(LittleEndian((uint)(4 + body.Length + riffExtra)));
        riff.Write("AVI "u8);
        riff.Write(body.ToArray());
        return riff.ToArray();
    }

    private static byte[] Chunk(string id, byte[] data)
    {
        using var stream = new MemoryStream();
        Chunk(stream, id, data);
        return stream.ToArray();
    }

    private static void Chunk(Stream stream, string id, byte[] data, int? declared = null)
    {
        stream.Write(Encoding.ASCII.GetBytes(id));
        stream.Write(LittleEndian((uint)(declared ?? data.Length)));
        stream.Write(data);
        if (data.Length % 2 == 1)
        {
            stream.WriteByte(0);
        }
    }

    private static byte[] LittleEndian(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] Mkv(int present, long declared, bool cues, long cuesAt = 4000)
    {
        static byte[] Element(uint id, byte[] payload)
        {
            var idBytes = id > 0xFFFFFF ? 4 : id > 0xFFFF ? 3 : 2;
            var head = new byte[idBytes];
            for (var i = 0; i < idBytes; i++)
            {
                head[i] = (byte)(id >> (8 * (idBytes - 1 - i)));
            }

            return [.. head, 0x01, .. BigEndian8((ulong)payload.Length)[1..], .. payload];
        }

        var seek = cues ? Element(0x4DBB, [.. Element(0x53AB, [0x1C, 0x53, 0xBB, 0x6B]), .. Element(0x53AC, BigEndian8((ulong)cuesAt))]) : [];
        var seekHead = Element(0x114D9B74, [.. seek, .. Element(0x4DBB, [.. Element(0x53AB, [0x15, 0x49, 0xA9, 0x66]), .. Element(0x53AC, BigEndian8(200))])]);
        byte[] ebml = [0x1A, 0x45, 0xDF, 0xA3, 0x84, 0x42, 0x86, 0x81, 0x01];
        var content = new byte[present - seekHead.Length];
        byte[] segment = [0x18, 0x53, 0x80, 0x67, 0x01, .. BigEndian8((ulong)declared)[1..], .. seekHead, .. content];
        return [.. ebml, .. segment];
    }

    private static byte[] BigEndian8(ulong value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Box(string type, int size, int? present = null)
    {
        var bytes = new byte[present ?? size];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)size);
        Encoding.ASCII.GetBytes(type).CopyTo(bytes, 4);
        return bytes;
    }

    private static byte[] Mp4(params byte[][] boxes) => [.. boxes.SelectMany(box => box)];
}
