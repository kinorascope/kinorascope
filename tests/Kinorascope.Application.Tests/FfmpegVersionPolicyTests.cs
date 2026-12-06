using Kinorascope.Application.Transcoding;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>Which FFmpeg encodes run with: 9 or newer; a development build without a plain version number is not refused.</summary>
public sealed class FfmpegVersionPolicyTests
{
    [Theory]
    [InlineData("8.1-full_build-www.gyan.dev", 8)]
    [InlineData("9.1-essentials_build-www.gyan.dev", 9)]
    [InlineData("9.1", 9)]
    [InlineData("10.0", 10)]
    [InlineData("n7.1.1-12-gabcdef0", 7)]
    [InlineData("6.1.1", 6)]
    public void The_major_version_is_read_from_a_plain_version_number(string version, int major) =>
        FfmpegVersionPolicy.Major(version).ShouldBe(major);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2026-11-30-git-0123456789-full_build-www.gyan.dev")]
    [InlineData("N-121000-g0123456789-20261130")]
    [InlineData("git-master")]
    public void A_version_without_a_plain_number_has_no_major_version(string? version) =>
        FfmpegVersionPolicy.Major(version).ShouldBeNull();

    [Theory]
    [InlineData("8.1-full_build-www.gyan.dev", true)]
    [InlineData("7.1", true)]
    [InlineData("9.0", false)]
    [InlineData("9.1-full_build-www.gyan.dev", false)]
    [InlineData("10.0", false)]
    [InlineData("2026-11-30-git-0123456789-full_build-www.gyan.dev", false)]
    [InlineData(null, false)]
    public void Encodes_need_ffmpeg_9_or_newer(string? version, bool tooOld) =>
        FfmpegVersionPolicy.IsTooOldForEncoding(version).ShouldBe(tooOld);
}
