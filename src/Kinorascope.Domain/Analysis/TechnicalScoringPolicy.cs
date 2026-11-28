using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Analysis;

/// <summary>
/// Computes the technical score (0.0–10.0) from a technical profile.
/// The technical score alone never detects a CAM — it orders the AI queue and backs the final blend.
/// Values are initial and are calibrated in Phase 3.5.
/// </summary>
public sealed class TechnicalScoringPolicy
{
    /// <summary>The version recorded in exports; bump it when the table or the adjustments change.</summary>
    /// <remarks>v2 (2026-11-22): a verified re-encode is never penalised for its bits per pixel.</remarks>
    public const string Version = "technical-v2";

    /// <summary>
    /// The lowest mean VMAF (against the original) at which a verified re-encode counts as not starved: from 90 on the differences are
    /// at most small, and the verified film encodes measured so far lay between 91 and 99.
    /// </summary>
    public const double VerifiedVmafFloor = 90.0;

    /// <summary>Gets the default policy.</summary>
    public static TechnicalScoringPolicy Default { get; } = new();

    /// <summary>Computes the technical score of a profile.</summary>
    /// <param name="profile">The technical profile of the main file.</param>
    /// <returns>The technical score.</returns>
    public QualityScore Score(TechnicalProfile profile) => Score(profile, null);

    /// <summary>Computes the technical score of a profile.</summary>
    /// <param name="profile">The technical profile of the main file.</param>
    /// <param name="verifiedVmaf">
    /// The mean VMAF measured against the original when the file is a re-encode this app made and verified; at or above
    /// <see cref="VerifiedVmafFloor"/> the measurement replaces the bits-per-pixel guess of a starved encode (an efficient HEVC or AV1
    /// encode of an easy film has few bits per pixel and the original's picture). A bonus for many bits per pixel stays.
    /// </param>
    /// <returns>The technical score.</returns>
    public QualityScore Score(TechnicalProfile profile, double? verifiedVmaf)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var video = profile.Video;
        var resolution = profile.ResolutionClass;
        var bitsPerPixel = BitsPerPixelAdjustment(profile, resolution);
        if (verifiedVmaf >= VerifiedVmafFloor)
        {
            bitsPerPixel = Math.Max(bitsPerPixel, 0.0);
        }

        var score = BaseScore(resolution)
                    + CodecAdjustment(video.Codec)
                    + HdrAdjustment(video.HdrFormat)
                    + BitDepthAdjustment(video)
                    + bitsPerPixel
                    + (video.IsInterlaced ? -0.3 : 0.0);

        return QualityScore.Clamp(score);
    }

    /// <summary>Returns the efficiency factor of a codec relative to H.264 (used to compare bits per pixel).</summary>
    /// <param name="codec">FFprobe codec name.</param>
    /// <returns>The factor (H.264 = 1.0).</returns>
    public static double CodecEfficiency(string codec) => codec.ToLowerInvariant() switch
    {
        "av1" => 1.8,
        "hevc" or "h265" => 1.5,
        "vp9" => 1.4,
        "h264" or "avc" or "avc1" => 1.0,
        _ => 0.8,
    };

    // Base values leave headroom below 10.0 so that UHD SDR < UHD HDR10 < UHD DV/HDR10+ stays ordered after adjustments.
    private static double BaseScore(ResolutionClass resolution) => resolution switch
    {
        ResolutionClass.Uhd2160 => 8.5,
        ResolutionClass.Fhd1080 => 7.6,
        ResolutionClass.Hd720 => 6.8,
        ResolutionClass.Sd => 5.5,
        _ => 3.5,
    };

    private static double CodecAdjustment(string codec) => codec.ToLowerInvariant() switch
    {
        "msmpeg4v1" or "msmpeg4v2" or "msmpeg4v3" or "wmv1" or "wmv2" or "flv1" or "h263" or "mpeg1video" => -0.5,
        "h264" or "avc" or "avc1" => 0.2,
        "hevc" or "h265" or "av1" or "vp9" => 0.3,
        _ => 0.0,
    };

    private static double HdrAdjustment(HdrFormat format) => format switch
    {
        HdrFormat.Hdr10 or HdrFormat.Hlg => 0.6,
        HdrFormat.Hdr10Plus or HdrFormat.DolbyVision => 0.8,
        _ => 0.0,
    };

    private static double BitDepthAdjustment(VideoStreamInfo video) =>
        video.BitDepth >= 10 && !video.IsHdr ? 0.2 : 0.0;

    private static double BitsPerPixelAdjustment(TechnicalProfile profile, ResolutionClass resolution)
    {
        if (profile.BitsPerPixel is not { } bpp)
        {
            return 0.0;
        }

        var effective = bpp * CodecEfficiency(profile.Video.Codec);
        var (low, high) = resolution switch
        {
            // 0.07 corresponds to roughly 8 Mbps HEVC for a 3840×1600 picture — a "starved" UHD encode.
            ResolutionClass.Uhd2160 => (0.07, 0.15),
            ResolutionClass.Fhd1080 or ResolutionClass.Hd720 => (0.06, 0.14),
            _ => (0.10, 0.20),
        };

        if (effective < low)
        {
            return -1.0;
        }

        return effective > high ? 0.4 : 0.0;
    }
}
