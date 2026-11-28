using Kinorascope.Domain.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Transcoding;

/// <summary>The names users know for sound and subtitle formats — never FFmpeg's ids or the enum names.</summary>
public sealed class CodecNamesTests
{
    [Theory]
    [InlineData(AudioCodec.Ac3, "AC-3")]
    [InlineData(AudioCodec.Eac3, "E-AC-3")]
    [InlineData(AudioCodec.Opus, "Opus")]
    [InlineData(AudioCodec.Aac, "AAC")]
    public void Every_codec_the_app_converts_to_has_its_name(AudioCodec codec, string name) => CodecNames.Audio(codec).ShouldBe(name);

    [Theory]
    [InlineData("ac3", null, "AC-3")]
    [InlineData("eac3", null, "E-AC-3")]
    [InlineData("truehd", null, "TrueHD")]
    [InlineData("flac", null, "FLAC")]
    [InlineData("pcm_s24le", null, "PCM")]
    [InlineData("aac", "LC", "AAC")]
    [InlineData("dts", null, "DTS")]
    [InlineData("dts", "DTS-HD MA", "DTS-HD MA")]
    [InlineData("truehd", "Dolby TrueHD + Dolby Atmos", "TrueHD Atmos")]
    [InlineData("eac3", "Dolby Digital Plus + Dolby Atmos", "E-AC-3 Atmos")]
    [InlineData("subrip", null, "SRT")]
    [InlineData("hdmv_pgs_subtitle", null, "PGS")]
    [InlineData("wmav2", null, "wmav2")]
    [InlineData(null, null, "?")]
    public void A_source_track_is_named_as_users_know_it(string? codec, string? profile, string name) => CodecNames.Source(codec, profile).ShouldBe(name);

    [Theory]
    [InlineData(1, "1.0")]
    [InlineData(2, "2.0")]
    [InlineData(6, "5.1")]
    [InlineData(8, "7.1")]
    [InlineData(3, "3ch")]
    public void Channel_layouts_are_named_as_users_know_them(int channels, string layout) => CodecNames.Layout(channels).ShouldBe(layout);

    [Theory]
    [InlineData("ac3", null, "Dolby Digital", "AC-3", null, false)]
    [InlineData("eac3", "Dolby Digital Plus + Dolby Atmos", "Dolby Digital Plus", "E-AC-3", "Dolby Atmos", false)]
    [InlineData("truehd", "Dolby TrueHD + Dolby Atmos", "Dolby TrueHD", null, "Dolby Atmos", true)]
    [InlineData("truehd", null, "Dolby TrueHD", null, null, true)]
    [InlineData("dts", "DTS-HD MA + DTS:X", "DTS-HD Master Audio", null, "DTS:X", true)]
    [InlineData("dts", "DTS-HD MA", "DTS-HD Master Audio", null, null, true)]
    [InlineData("dts", "DTS-HD HRA", "DTS-HD High Resolution Audio", null, null, false)]
    [InlineData("dts", "DTS-ES", "DTS-ES", null, null, false)]
    [InlineData("dts", null, "DTS", null, null, false)]
    [InlineData("aac", "LC", "AAC", null, null, false)]
    [InlineData("aac", "HE-AACv2", "HE-AACv2", null, null, false)]
    [InlineData("flac", null, "FLAC", null, null, true)]
    [InlineData("pcm_s24le", null, "PCM", null, null, true)]
    [InlineData("mp3", null, "MP3", null, null, false)]
    public void A_source_format_is_named_as_its_makers_name_it(string codec, string? profile, string name, string? shortName, string? objects, bool lossless) =>
        CodecNames.Format(codec, profile).ShouldBe(new AudioFormat(name, shortName, objects, lossless));

    [Fact]
    public void A_format_the_app_converts_to_is_lossy_and_carries_no_object_audio()
    {
        CodecNames.Format(AudioCodec.Ac3).ShouldBe(new AudioFormat("Dolby Digital", "AC-3", null, false));
        CodecNames.Format(AudioCodec.Eac3).ShouldBe(new AudioFormat("Dolby Digital Plus", "E-AC-3", null, false));
        CodecNames.Format(AudioCodec.Opus).ShouldBe(new AudioFormat("Opus", null, null, false));
        CodecNames.Format(AudioCodec.Aac).ShouldBe(new AudioFormat("AAC", null, null, false));
    }
}
