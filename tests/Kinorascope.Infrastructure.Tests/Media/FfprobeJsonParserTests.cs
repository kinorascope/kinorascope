using Kinorascope.Domain.Catalog;
using Kinorascope.Infrastructure.Media.Probing;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.Media;

/// <summary>Parser tests on real FFprobe output recorded from real libraries.</summary>
public sealed class FfprobeJsonParserTests
{
    private static string Sample(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", "ffprobe", name + ".json"));

    [Fact]
    public void Parses_divx_avi()
    {
        var profile = FfprobeJsonParser.Parse(Sample("divx-avi-1979"), null);

        profile.Container.ShouldBe("avi");
        profile.Duration.TotalSeconds.ShouldBe(7039.72, 0.01);
        profile.OverallBitrate.ShouldBe(826_923);
        profile.Video.Codec.ShouldBe("mpeg4");
        profile.Video.Width.ShouldBe(720);
        profile.Video.Height.ShouldBe(288);
        profile.Video.FrameRate.ShouldBe(25);
        profile.Video.BitDepth.ShouldBe(8);
        profile.Video.HdrFormat.ShouldBe(HdrFormat.Sdr);
        profile.Video.Bitrate.ShouldBe(693_075);
        profile.ResolutionClass.ShouldBe(ResolutionClass.Sd);
        profile.FormatLabel.ShouldBe("288p");
        profile.AudioStreams.ShouldNotBeEmpty();
    }

    [Fact]
    public void Reads_matroska_bps_tag_when_stream_bitrate_is_missing()
    {
        var profile = FfprobeJsonParser.Parse(Sample("divx-mkv-2009"), null);

        profile.Container.ShouldBe("matroska,webm");
        profile.Video.Bitrate.ShouldBe(1_200_823);
        profile.Video.FrameRate.ShouldBe(23.976, 0.001);
    }

    [Fact]
    public void Parses_av1_ten_bit_sdr()
    {
        var profile = FfprobeJsonParser.Parse(Sample("av1-1080p-sdr"), null);

        profile.Video.Codec.ShouldBe("av1");
        profile.Video.BitDepth.ShouldBe(10);
        profile.Video.HdrFormat.ShouldBe(HdrFormat.Sdr);
        profile.ResolutionClass.ShouldBe(ResolutionClass.Fhd1080);
        profile.FormatLabel.ShouldBe("1080p");
    }

    [Fact]
    public void Detects_hdr10_from_pq_transfer_without_dynamic_metadata()
    {
        var json = Sample("hevc-hdr10-2160p");
        FfprobeJsonParser.UsesPqTransfer(json).ShouldBeTrue();

        var profile = FfprobeJsonParser.Parse(json, Sample("hevc-hdr10-2160p-first-frame"));

        profile.Video.Codec.ShouldBe("hevc");
        profile.Video.HdrFormat.ShouldBe(HdrFormat.Hdr10);
        profile.Video.ColorTransfer.ShouldBe("smpte2084");
        profile.ResolutionClass.ShouldBe(ResolutionClass.Uhd2160);
        profile.FormatLabel.ShouldBe("2160p HDR10");
    }

    [Fact]
    public void Detects_hdr10_plus_from_first_frame_side_data()
    {
        const string firstFrame = """{"frames":[{"side_data_list":[{"side_data_type":"HDR Dynamic Metadata SMPTE2094-40 (HDR10+)"}]}]}""";

        FfprobeJsonParser.Parse(Sample("hevc-hdr10-2160p"), firstFrame).Video.HdrFormat.ShouldBe(HdrFormat.Hdr10Plus);
    }

    [Fact]
    public void Detects_dolby_vision_profile_and_base_layer_compatibility()
    {
        var profile = FfprobeJsonParser.Parse(Sample("hevc-dv-p7-concert"), null);

        profile.Video.HdrFormat.ShouldBe(HdrFormat.DolbyVision);
        profile.Video.DolbyVisionProfile.ShouldBe(7);
        profile.Video.DolbyVisionBaseLayerCompatibilityId.ShouldBe(6);
        profile.Video.Bitrate.ShouldBe(70_529_101);
        profile.FormatLabel.ShouldBe("2160p DV P7");
    }

    [Fact]
    public void Ffmpeg_info_fallback_reads_ogm_files_with_broken_vorbis_headers()
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", "ffprobe", "ogm-vorbis-ffmpeg-info.txt"));

        var profile = FfmpegInfoParser.Parse(text)!;

        profile.Container.ShouldBe("ogg");
        profile.Video.Codec.ShouldBe("mpeg4");
        profile.Video.Width.ShouldBe(480);
        profile.Video.Height.ShouldBe(352);
        profile.Video.FrameRate.ShouldBe(25);
        profile.Video.DisplayAspectRatio.ShouldBe("15:11");
        profile.Duration.ShouldBe(new TimeSpan(0, 0, 21, 54, 920));
        profile.OverallBitrate.ShouldBe(883_000);
        profile.AudioStreams.ShouldHaveSingleItem().Codec.ShouldBe("vorbis");
        FfmpegInfoParser.Parse("no streams here").ShouldBeNull();
    }

    [Fact]
    public void Rejects_output_without_video_stream() =>
        Should.Throw<FormatException>(() => FfprobeJsonParser.Parse("""{"streams":[{"codec_type":"audio"}],"format":{}}""", null));
}
