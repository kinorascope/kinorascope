using Kinorascope.Domain.Catalog;

namespace Kinorascope.Domain.Transcoding;

/// <summary>
/// Encode speed and the time budget: the budget is guidance — the app proposes the slowest preset whose speed keeps
/// the encode within <c>budget × film length</c>. Speeds come from a measurement on this film (test segment) or, before one exists,
/// from measurements on a 12-core desktop processor.
/// </summary>
public static class SpeedPolicy
{
    /// <summary>Default time budget: the encode may take up to twice the film length.</summary>
    public const double DefaultBudget = 2.0;

    // Speed of each preset relative to slow, measured on the user's PC (1080p, 10-bit, CRF 21): medium 2.70 / 2.82, slower
    // 0.26; fast and veryslow extrapolated from the x265 preset table.
    private static readonly Dictionary<X265Preset, double> RelativeToSlow = new()
    {
        [X265Preset.Fast] = 3.6,
        [X265Preset.Medium] = 2.75,
        [X265Preset.Slow] = 1.0,
        [X265Preset.Slower] = 0.26,
        [X265Preset.VerySlow] = 0.13,
    };

    // SVT-AV1 speed relative to x265 slow at the same resolution: preset 4 ≈ 2.5×, preset 6 ≈ 4.3×
    // measured; presets 2, 3 and 8 extrapolated from SVT-AV1's preset table (each step ≈ 1.6–1.9×).
    private static readonly Dictionary<X265Preset, double> Av1RelativeToX265Slow = new()
    {
        [X265Preset.Fast] = 8.0,
        [X265Preset.Medium] = 4.3,
        [X265Preset.Slow] = 2.5,
        [X265Preset.Slower] = 1.4,
        [X265Preset.VerySlow] = 0.7,
    };

    /// <summary>
    /// Returns the expected x265 speed (frames per second) at <c>slow</c> before anything was measured on the film — measured on the
    /// user's PC: 1080p 21.2 (clean) / 10.8 (heavy grain), 2160p HDR10 6.1.
    /// </summary>
    /// <param name="resolution">Source resolution.</param>
    /// <returns>Frames per second.</returns>
    public static double DefaultSlowFps(ResolutionClass resolution) => resolution switch
    {
        ResolutionClass.Uhd2160 => 6,
        ResolutionClass.Fhd1080 => 16,
        ResolutionClass.Hd720 => 32,
        _ => 60,
    };

    /// <summary>Returns a speed relative to x265 <c>slow</c> at the same resolution.</summary>
    /// <param name="encoder">The encoder (Quick Sync counts as x265 here — its speed is estimated apart).</param>
    /// <param name="preset">The speed.</param>
    /// <returns>The factor.</returns>
    public static double Relative(VideoEncoder encoder, X265Preset preset) =>
        encoder == VideoEncoder.SvtAv1 ? Av1RelativeToX265Slow[preset] : RelativeToSlow[preset];

    /// <summary>Converts a speed measured with one preset into the expected speed of another (of the same encoder).</summary>
    /// <param name="measuredFps">Measured frames per second.</param>
    /// <param name="measuredPreset">Preset of the measurement.</param>
    /// <param name="preset">Preset to estimate.</param>
    /// <param name="encoder">The encoder of both.</param>
    /// <returns>Estimated frames per second.</returns>
    public static double EstimateFps(double measuredFps, X265Preset measuredPreset, X265Preset preset, VideoEncoder encoder = VideoEncoder.X265) =>
        measuredFps / Relative(encoder, measuredPreset) * Relative(encoder, preset);

    /// <summary>Converts a measured speed into the speed x265 <c>slow</c> would have on the same film.</summary>
    /// <param name="measuredFps">Measured frames per second.</param>
    /// <param name="measuredPreset">Preset of the measurement.</param>
    /// <param name="encoder">Encoder of the measurement.</param>
    /// <returns>Frames per second of x265 <c>slow</c>.</returns>
    public static double X265SlowFps(double measuredFps, X265Preset measuredPreset, VideoEncoder encoder = VideoEncoder.X265) =>
        measuredFps / Relative(encoder, measuredPreset);

    /// <summary>
    /// Chooses the slowest preset that fits the budget — for AV1 not slower than preset 4 (presets 2–3 cost 2–3× the time
    /// for a few per cent; the user chooses them by hand).
    /// </summary>
    /// <param name="slowFps">Speed of x265 at <c>slow</c> (measured or default).</param>
    /// <param name="frameRate">Frame rate of the film.</param>
    /// <param name="budget">Allowed encode time as a multiple of the film length.</param>
    /// <param name="encoder">The encoder whose presets are chosen from.</param>
    /// <returns>The preset (<see cref="X265Preset.Fast"/> when even that does not fit).</returns>
    public static X265Preset ChooseForBudget(double slowFps, double frameRate, double budget, VideoEncoder encoder = VideoEncoder.X265)
    {
        if (slowFps <= 0 || frameRate <= 0 || budget <= 0)
        {
            return X265Preset.Medium;
        }

        var needed = frameRate / budget;
        X265Preset[] candidates = encoder == VideoEncoder.SvtAv1
            ? [X265Preset.Slow, X265Preset.Medium]
            : [X265Preset.VerySlow, X265Preset.Slower, X265Preset.Slow, X265Preset.Medium];
        foreach (var preset in candidates)
        {
            if (slowFps * Relative(encoder, preset) >= needed)
            {
                return preset;
            }
        }

        return X265Preset.Fast;
    }

    /// <summary>Estimates the encode time of the whole film.</summary>
    /// <param name="duration">Film duration.</param>
    /// <param name="frameRate">Frame rate.</param>
    /// <param name="fps">Encode speed in frames per second.</param>
    /// <param name="passes">1, or 2 for the two-pass modes (the first pass runs at about 2.5 × the speed).</param>
    /// <returns>The estimate.</returns>
    public static TimeSpan EstimateTime(TimeSpan duration, double frameRate, double fps, int passes = 1)
    {
        if (fps <= 0 || frameRate <= 0)
        {
            return TimeSpan.Zero;
        }

        var seconds = duration.TotalSeconds * frameRate / fps;
        return TimeSpan.FromSeconds(passes > 1 ? seconds * 1.4 : seconds);
    }
}
