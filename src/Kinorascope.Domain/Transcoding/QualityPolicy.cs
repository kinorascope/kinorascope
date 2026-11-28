using Kinorascope.Domain.Catalog;

namespace Kinorascope.Domain.Transcoding;

/// <summary>
/// Quality steps of the simple goals: CRF 20 / 21 / 23 at 1080p, +2 at 2160p, −1 at 720p and below — from the
/// documented practice (HandBrake RF 20–24 at 1080p, 22–28 at 2160p; VMAF ≈ 96.9 at CRF 20, 95.3 at CRF 24).
/// </summary>
public static class QualityPolicy
{
    /// <summary>Default VMAF target of the <see cref="TranscodeGoal.QualityTarget"/> goal.</summary>
    public const double DefaultVmafTarget = 95;

    /// <summary>
    /// SVT-AV1 CRF of the same VMAF as x265 CRF 21 (the balanced goal at 1080p), fitted on 12 VMAF-equal points of three real
    /// films (AV1 = 18 + 2.5 × (x265 − 21), every point within ±1.3).
    /// </summary>
    public const double Av1BalancedCrf = 18;

    /// <summary>SVT-AV1 CRF steps per x265 CRF step (AV1's scale is finer: the size doubles about every 11 steps, x265's every 5).</summary>
    public const double Av1StepsPerX265Step = 2.5;

    private const double X265BalancedCrf = 21;

    /// <summary>Returns the CRF of a goal at a resolution.</summary>
    /// <param name="goal">The goal (the size and VMAF goals start from <see cref="TranscodeGoal.Balanced"/>).</param>
    /// <param name="resolution">The source resolution (no resize).</param>
    /// <returns>The CRF.</returns>
    public static double CrfFor(TranscodeGoal goal, ResolutionClass resolution)
    {
        var step = goal switch
        {
            TranscodeGoal.BestQuality => 20,
            TranscodeGoal.Smaller => 23,
            _ => 21,
        };
        var offset = resolution switch
        {
            ResolutionClass.Uhd2160 => 2,
            ResolutionClass.Fhd1080 => 0,
            _ => -1,
        };
        return step + offset;
    }

    /// <summary>Returns the quality value of a goal at a resolution for an encoder.</summary>
    /// <param name="goal">The goal.</param>
    /// <param name="resolution">The source resolution.</param>
    /// <param name="encoder">The encoder.</param>
    /// <returns>The x265 CRF, the Quick Sync ICQ value or the SVT-AV1 CRF.</returns>
    public static double QualityFor(TranscodeGoal goal, ResolutionClass resolution, VideoEncoder encoder) => ForEncoder(CrfFor(goal, resolution), encoder);

    /// <summary>Converts an x265 CRF into the value of the same quality for an encoder.</summary>
    /// <param name="crf">The x265 CRF.</param>
    /// <param name="encoder">The encoder.</param>
    /// <returns>The value.</returns>
    public static double ForEncoder(double crf, VideoEncoder encoder) => encoder switch
    {
        VideoEncoder.QuickSync => QuickSyncQualityFor(crf),
        VideoEncoder.SvtAv1 => Av1CrfFor(crf),
        _ => crf,
    };

    /// <summary>Converts a quality value of an encoder into the x265 CRF of the same quality (for estimates and conversions).</summary>
    /// <param name="quality">The value.</param>
    /// <param name="encoder">Its encoder.</param>
    /// <returns>The x265 CRF.</returns>
    public static double ToX265Crf(double quality, VideoEncoder encoder) => encoder switch
    {
        VideoEncoder.QuickSync => quality + 3,
        VideoEncoder.SvtAv1 => X265BalancedCrf + ((quality - Av1BalancedCrf) / Av1StepsPerX265Step),
        _ => quality,
    };

    /// <summary>Converts a quality value from one encoder's scale to another's (the user switches the encoder).</summary>
    /// <param name="quality">The value.</param>
    /// <param name="from">Its encoder.</param>
    /// <param name="to">The new encoder.</param>
    /// <returns>The value of about the same quality.</returns>
    public static double Convert(double quality, VideoEncoder from, VideoEncoder to) =>
        from == to ? quality : Math.Round(ForEncoder(ToX265Crf(quality, from), to));

    /// <summary>Returns the SVT-AV1 CRF of about the same quality as an x265 CRF (x265 21 → 18, each x265 step = 2.5 AV1 steps).</summary>
    /// <param name="crf">The x265 CRF.</param>
    /// <returns>The SVT-AV1 CRF (1–63, whole).</returns>
    public static double Av1CrfFor(double crf) =>
        Math.Clamp(Math.Round(Av1BalancedCrf + ((crf - X265BalancedCrf) * Av1StepsPerX265Step), MidpointRounding.AwayFromZero), 1, TranscodeSettings.MaximumAv1Quality);

    /// <summary>Returns the SVT-AV1 preset of a speed: very slow → 2, slower → 3, slow → 4, medium → 6, fast → 8.</summary>
    /// <param name="preset">The speed (x265 preset names).</param>
    /// <returns>The SVT-AV1 preset.</returns>
    public static int SvtAv1Preset(X265Preset preset) => preset switch
    {
        X265Preset.VerySlow => 2,
        X265Preset.Slower => 3,
        X265Preset.Slow => 4,
        X265Preset.Medium => 6,
        X265Preset.Fast => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, null),
    };

    /// <summary>Returns the short name of an encoder for texts and logs.</summary>
    /// <param name="encoder">The encoder.</param>
    /// <returns><c>x265</c>, <c>AV1</c> or <c>Quick Sync</c>.</returns>
    public static string EncoderName(VideoEncoder encoder) => encoder switch
    {
        VideoEncoder.SvtAv1 => "AV1",
        VideoEncoder.QuickSync => "Quick Sync",
        _ => "x265",
    };

    /// <summary>Returns the speed's name as the encoder knows it (<c>slow</c>, or <c>preset 4</c> for SVT-AV1).</summary>
    /// <param name="encoder">The encoder.</param>
    /// <param name="preset">The speed.</param>
    /// <returns>The name.</returns>
    public static string SpeedName(VideoEncoder encoder, X265Preset preset) =>
        encoder == VideoEncoder.SvtAv1 ? $"preset {SvtAv1Preset(preset)}" : Name(preset);

    /// <summary>
    /// Returns the Quick Sync (ICQ) quality that matches an x265 CRF in size and VMAF — measured on the user's PC: ICQ 20 ≈ x265
    /// medium CRF 21 at −30 % size and −1.6 VMAF, so ICQ ≈ CRF − 3.
    /// </summary>
    /// <param name="crf">The x265 CRF.</param>
    /// <returns>The ICQ value (1–51).</returns>
    public static double QuickSyncQualityFor(double crf) => Math.Clamp(crf - 3, 1, 51);

    /// <summary>Returns the recommended x265 parameters for the source's dynamic range.</summary>
    /// <param name="isHdr">Whether the output is HDR (PQ / HLG).</param>
    /// <returns>Parameters in <c>key=value</c> form.</returns>
    public static IReadOnlyList<KeyValuePair<string, string>> RecommendedParams(bool isHdr) =>
        isHdr
            ? [new("hdr10-opt", "1"), new("strong-intra-smoothing", "0")]
            : [new("aq-mode", "3"), new("strong-intra-smoothing", "0"), new("deblock", "-1,-1")];

    /// <summary>Returns the x265 name of a preset.</summary>
    /// <param name="preset">The preset.</param>
    /// <returns>The name used on the command line.</returns>
    public static string Name(X265Preset preset) => preset switch
    {
        X265Preset.Fast => "fast",
        X265Preset.Medium => "medium",
        X265Preset.Slow => "slow",
        X265Preset.Slower => "slower",
        X265Preset.VerySlow => "veryslow",
        _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, null),
    };
}
