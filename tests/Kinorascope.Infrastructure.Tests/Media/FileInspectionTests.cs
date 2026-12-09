using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Settings;
using Kinorascope.Infrastructure.Configuration;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Media;
using Kinorascope.Infrastructure.Media.Probing;
using Kinorascope.Infrastructure.Processes;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.Media;

/// <summary>Everything a file says about itself: the encoder's signature, FFprobe's full report, a real read.</summary>
public sealed class FileInspectionTests : IDisposable
{
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private readonly string _temp = Path.Combine(Path.GetTempPath(), $"mm-inspect-{Guid.NewGuid():N}");

    public FileInspectionTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    private static string Value(IReadOnlyList<FileDetailLine> lines, FileFact fact) => lines.Single(line => line.Fact == fact).Value;

    [Fact]
    public void An_x265_signature_gives_the_version_the_rate_control_the_bitrate_cap_and_the_settings_that_shape_the_picture()
    {
        // As a 2160p HDR10 encode of the kind writes it: CRF 16, capped at 18 Mbit/s.
        var head = Encoding.Latin1.GetBytes("\u0000\u0005junk x265 (build 198) - 3.4+22-772b3229d157:[Linux][GCC 7.5.0][64 bit] 10bit - H.265/HEVC codec - "
            + "Copyright 2013-2018 (c) Multicoreware, Inc - http://x265.org - options: cpuid=1111039 frame-threads=4 ctu=64 ref=3 bframes=4 "
            + "deblock=-3:-3 no-sao rd=3 psy-rd=1.00 psy-rdoq=3.00 rc=crf crf=16.0 qcomp=0.60 vbv-maxrate=18000 vbv-bufsize=36000 aq-mode=3 "
            + "aq-strength=1.00 cutree hdr10-opt\u0000\u0080more");

        var lines = EncoderSignature.Read(head, "Lavc58.91.100 libx265");

        Value(lines, FileFact.Encoder).ShouldBe("x265 3.4+22-772b3229d157 (build 198) · Linux · GCC 7.5.0 · 10 bit");
        Value(lines, FileFact.WritingLibrary).ShouldBe("Lavc58.91.100 libx265");
        Value(lines, FileFact.RateControl).ShouldBe("CRF 16.0");
        Value(lines, FileFact.MaximumBitrate).ShouldBe("18,000 kbit/s (VBV, buffer 36,000 kbit/s)");
        var key = Value(lines, FileFact.KeySettings);
        key.ShouldContain("deblock=-3:-3");
        key.ShouldContain("psy-rdoq=3.00");
        key.ShouldContain("no-sao");
        key.ShouldNotContain("cpuid");
        Value(lines, FileFact.AllSettings).ShouldEndWith("hdr10-opt", Case.Sensitive, "the options end where the text stops");
    }

    [Fact]
    public void An_x264_signature_a_two_pass_bitrate_and_the_xvid_and_divx_builds_are_read()
    {
        var x264 = EncoderSignature.Read(Encoding.Latin1.GetBytes("x264 - core 164 r3095 baee400 - H.264/MPEG-4 AVC codec - Copyleft 2003-2022 - "
            + "http://www.videolan.org/x264.html - options: cabac=1 ref=4 deblock=1:-1:-1 me=umh subme=9 psy_rd=1.00:0.15 bframes=3 stats-read=2 "
            + "rc=2pass bitrate=8000 vbv_maxrate=20000 vbv_bufsize=25000 aq=1:0.80\u0000"), null);
        Value(x264, FileFact.Encoder).ShouldBe("x264 core 164 r3095 baee400");
        Value(x264, FileFact.RateControl).ShouldBe("2PASS 8,000 kbit/s · 2 passes");
        Value(x264, FileFact.KeySettings).ShouldContain("psy_rd=1.00:0.15");
        x264.ShouldNotContain(line => line.Fact == FileFact.WritingLibrary);

        Value(EncoderSignature.Read(Encoding.Latin1.GetBytes("\u0000XviD0064\u0000"), null), FileFact.Encoder).ShouldBe("XviD build 64");
        Value(EncoderSignature.Read(Encoding.Latin1.GetBytes("DivX503b1393p"), null), FileFact.Encoder).ShouldBe("DivX 5.0.3 build 1393 · packed bitstream");
        EncoderSignature.Read(Encoding.Latin1.GetBytes("nothing here"), null).ShouldBeEmpty();
        Value(EncoderSignature.Read(Encoding.Latin1.GetBytes("nothing here"), "Lavc61.3.100 libsvtav1"), FileFact.WritingLibrary).ShouldBe("Lavc61.3.100 libsvtav1");
    }

    [Fact]
    public void FFprobes_report_becomes_named_sections_with_every_tag_hdr_metadata_and_chapters()
    {
        const string Probe = """
            {"streams":[
              {"index":0,"codec_name":"hevc","codec_long_name":"H.265 / HEVC (High Efficiency Video Coding)","profile":"Main 10","codec_type":"video",
               "codec_tag_string":"[0][0][0][0]","width":3840,"height":1608,"coded_width":3840,"coded_height":1608,"sample_aspect_ratio":"1:1",
               "display_aspect_ratio":"160:67","pix_fmt":"yuv420p10le","level":153,"color_range":"tv","color_space":"bt2020nc","color_transfer":"smpte2084",
               "color_primaries":"bt2020","chroma_location":"left","field_order":"progressive","r_frame_rate":"24000/1001","avg_frame_rate":"24000/1001",
               "disposition":{"default":1,"forced":0},
               "tags":{"ENCODER":"Lavc58.91.100 libx265","BPS":"16800000","NUMBER_OF_FRAMES":"235961","NUMBER_OF_BYTES":"20654000000","language":"eng"},
               "side_data_list":[{"side_data_type":"DOVI configuration record","dv_version_major":1,"dv_profile":8,"dv_level":6,"rpu_present_flag":1,
                 "el_present_flag":0,"bl_present_flag":1,"dv_bl_signal_compatibility_id":1}]},
              {"index":1,"codec_name":"eac3","codec_long_name":"ATSC A/52B (AC-3, E-AC-3)","codec_type":"audio","sample_fmt":"fltp","sample_rate":"48000",
               "channels":8,"channel_layout":"7.1","start_time":"0.012000","bit_rate":"1024000","disposition":{"default":1},"tags":{"language":"eng","title":"Atmos"}},
              {"index":2,"codec_name":"subrip","codec_long_name":"SubRip subtitle","codec_type":"subtitle","disposition":{"default":0,"forced":1},
               "tags":{"language":"srp","NUMBER_OF_FRAMES":"1200"}},
              {"index":3,"codec_name":"ttf","codec_type":"attachment","tags":{"filename":"Font.ttf","mimetype":"font/ttf"}}],
             "chapters":[{"id":1,"start_time":"0.000000","tags":{"title":"Opening"}},{"id":2,"start_time":"754.250000","tags":{"title":"The Hollow"}}],
             "format":{"format_name":"matroska,webm","format_long_name":"Matroska / WebM","duration":"9843.000000","size":"21800000000","bit_rate":"17709040",
               "tags":{"title":"Mirelands (2014)","encoder":"libebml v1.3.9 + libmatroska v1.5.2","creation_time":"2020-12-07T08:00:43.000000Z"}}}
            """;
        const string Frame = """
            {"frames":[{"side_data_list":[
              {"side_data_type":"Mastering display metadata","red_x":"34000/50000","red_y":"16000/50000","green_x":"13250/50000","green_y":"34500/50000",
               "blue_x":"7500/50000","blue_y":"3000/50000","white_point_x":"15635/50000","white_point_y":"16450/50000","min_luminance":"50/10000","max_luminance":"40000000/10000"},
              {"side_data_type":"Content light level metadata","max_content":1163,"max_average":162}]}]}
            """;

        var inspection = FileInspectionParser.Parse(@"F:\Films\Mirelands (2014)\Mirelands (2014).mkv", Probe, Frame, Encoding.Latin1.GetBytes("no signature"));

        inspection.Sections.Select(section => (section.Kind, section.Number)).ShouldBe([
            (FileSectionKind.General, 0), (FileSectionKind.Encoder, 0), (FileSectionKind.Video, 1), (FileSectionKind.Audio, 1),
            (FileSectionKind.Subtitle, 1), (FileSectionKind.Attachment, 1), (FileSectionKind.Chapters, 0)]);
        var general = inspection.Sections[0].Lines;
        Value(general, FileFact.Format).ShouldBe("Matroska / WebM (matroska,webm)");
        Value(general, FileFact.Duration).ShouldBe("2:44:03.000");
        general.ShouldContain(line => line.Fact == FileFact.Tag && line.Name == "encoder" && line.Value.StartsWith("libebml", StringComparison.Ordinal));
        Value(inspection.Sections[1].Lines, FileFact.WritingLibrary).ShouldBe("Lavc58.91.100 libx265", "the video's ENCODER tag without a signature");

        var video = inspection.Sections[2].Lines;
        Value(video, FileFact.Level).ShouldBe("5.1");
        Value(video, FileFact.Resolution).ShouldBe("3840 × 1608");
        Value(video, FileFact.FrameRate).ShouldBe("23.976 fps (24000/1001)");
        Value(video, FileFact.FrameCount).ShouldBe("235961");
        Value(video, FileFact.Colour).ShouldBe("range tv matrix bt2020nc primaries bt2020 transfer smpte2084");
        Value(video, FileFact.DolbyVision).ShouldBe("profile 8 level 6 BL compatibility 1 RPU + BL");
        Value(video, FileFact.MasteringDisplay).ShouldBe("R 0.6800,0.3200 · G 0.2650,0.6900 · B 0.1500,0.0600 · white 0.3127,0.3290 · 0.005–4000 cd/m²");
        Value(video, FileFact.ContentLightLevel).ShouldBe("MaxCLL 1163 · MaxFALL 162 cd/m²");
        Value(video, FileFact.Bitrate).ShouldBe("16,800 kbit/s", "the container's statistics when the stream has no bitrate");
        Value(video, FileFact.Flags).ShouldBe("default");

        var audio = inspection.Sections[3].Lines;
        Value(audio, FileFact.Channels).ShouldBe("8 (7.1)");
        Value(audio, FileFact.SampleRate).ShouldBe("48,000 Hz");
        Value(audio, FileFact.Delay).ShouldBe("12 ms");
        Value(audio, FileFact.Title).ShouldBe("Atmos");
        Value(inspection.Sections[4].Lines, FileFact.Flags).ShouldBe("forced");
        Value(inspection.Sections[5].Lines, FileFact.FileName).ShouldBe("Font.ttf");
        inspection.Sections[6].Lines.Select(line => line.Value).ShouldBe(["0:00.000  Opening", "12:34.250  The Hollow"]);
    }

    [Fact]
    public async Task A_real_x264_clip_is_read_with_its_encoder_settings()
    {
        var settings = Substitute.For<ISettingsStore>();
        settings.Current.Returns(new AppSettings());
        var locator = new FfmpegToolLocator(settings);
        var ffmpeg = locator.FindFfmpeg();
        Assert.SkipWhen(ffmpeg is null, "FFmpeg is not installed.");
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_temp);
        var clip = Path.Combine(_temp, "clip.mkv");
        var start = new System.Diagnostics.ProcessStartInfo(ffmpeg!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=1", "-c:v", "libx264", "-crf", "20",
                     "-pix_fmt", "yuv420p", "-metadata:s:v:0", "language=eng", "-y", clip })
        {
            start.ArgumentList.Add(argument);
        }

        using (var process = System.Diagnostics.Process.Start(start)!)
        {
            await process.WaitForExitAsync(ct);
            process.ExitCode.ShouldBe(0, await process.StandardError.ReadToEndAsync(ct));
        }

        var layout = new DataFolderLayout(Path.Combine(_temp, "data"));
        Infrastructure.DependencyInjection.EnsureDataFolder(layout, new GuardedFileSystem(new ReadOnlyLibraryGuard(NullLogger<ReadOnlyLibraryGuard>.Instance)));
        var inspector = new FfprobeFileInspector(locator, new ExternalProcessRunner(NullLogger<ExternalProcessRunner>.Instance), settings, layout,
            NullLogger<FfprobeFileInspector>.Instance);

        var inspection = await inspector.InspectAsync(clip, ct);

        inspection.IsSuccess.ShouldBeTrue(inspection.Error?.Message);
        var encoder = inspection.Value.Sections.Single(section => section.Kind == FileSectionKind.Encoder).Lines;
        Value(encoder, FileFact.Encoder).ShouldStartWith("x264 core");
        Value(encoder, FileFact.RateControl).ShouldBe("CRF 20.0");
        var video = inspection.Value.Sections.Single(section => section.Kind == FileSectionKind.Video).Lines;
        Value(video, FileFact.Resolution).ShouldBe("640 × 360");
        Value(video, FileFact.Language).ShouldBe("eng");
    }
}
