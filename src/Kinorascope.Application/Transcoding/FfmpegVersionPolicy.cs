using System.Globalization;
using System.Text.RegularExpressions;

namespace Kinorascope.Application.Transcoding;

/// <summary>
/// Which FFmpeg encodes run with. FFmpeg 8 copied the AAC sound of an MP4 into Matroska with its encoder delay — the priming samples an
/// MP4 places before the start — played as sound, so the encode's sound came about 43 ms late; FFmpeg 9 keeps that delay in its place.
/// Encodes therefore need FFmpeg 9 or newer; scans, checks and measurements work with older versions too. A version without a plain
/// number (a development build) is not refused: its age is not known.
/// </summary>
public static partial class FfmpegVersionPolicy
{
    /// <summary>The oldest FFmpeg major version encodes run with.</summary>
    public const int MinimumMajorForEncoding = 9;

    /// <summary>Reads the major version of an FFmpeg version text such as <c>8.1-full_build-www.gyan.dev</c>, <c>n7.1</c> or <c>9.1</c>.</summary>
    /// <param name="version">The version FFmpeg reports, or <see langword="null"/>.</param>
    /// <returns>The major version, or <see langword="null"/> when the text has no plain version number (a development build).</returns>
    public static int? Major(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        var match = PlainVersion().Match(version.Trim());
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major) ? major : null;
    }

    /// <summary>Gets a value indicating whether an FFmpeg is too old to encode with.</summary>
    /// <param name="version">The version FFmpeg reports, or <see langword="null"/>.</param>
    /// <param name="minimumMajor">The oldest major version allowed.</param>
    /// <returns><see langword="true"/> only for a plain version number below the minimum.</returns>
    public static bool IsTooOldForEncoding(string? version, int minimumMajor = MinimumMajorForEncoding) =>
        Major(version) is { } major && major < minimumMajor;

    // "8.1…", "n7.1…"; a dated development build ("2026-11-30-git-…") or "N-121000-g…" has no plain number.
    [GeneratedRegex(@"^n?([0-9]{1,3})\.[0-9]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PlainVersion();
}
