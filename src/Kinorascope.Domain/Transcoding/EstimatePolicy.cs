using Kinorascope.Domain.Catalog;

namespace Kinorascope.Domain.Transcoding;

/// <summary>Expected outcome of an encode before a test segment measured the real numbers.</summary>
/// <param name="ExpectedBytes">Expected output size.</param>
/// <param name="ExpectedTime">Expected encode time (all passes).</param>
/// <param name="ExpectedFps">Expected encode speed.</param>
/// <param name="SuggestedPreset">The slowest preset (speed) of the encoder that fits the time budget.</param>
/// <param name="FitsBudget">Whether the chosen settings fit the budget.</param>
/// <param name="IsMeasured">Whether the speed and size come from a test segment of this film (otherwise from the PC's measurements).</param>
public sealed record TranscodeEstimate(long ExpectedBytes, TimeSpan ExpectedTime, double ExpectedFps, X265Preset SuggestedPreset, bool FitsBudget, bool IsMeasured)
{
    /// <summary>Gets the expected bytes of the video alone (0 in an estimate stored before it was kept — <see cref="FileSizePolicy"/>).</summary>
    public long VideoBytes { get; init; }
}

/// <summary>A measurement of the current settings on a test segment.</summary>
/// <param name="Fps">Encode speed of the segment.</param>
/// <param name="BytesPerSecond">Output video bytes per second of film.</param>
/// <param name="Preset">Preset of the measurement.</param>
public sealed record SegmentMeasurement(double Fps, double BytesPerSecond, X265Preset Preset);

/// <summary>
/// Rough size and time estimate of an encode: before a test segment, from measurements on a 12-core desktop processor:
/// video ≈ source × codec ratio, capped by a typical rate of the resolution, scaled by ±6 CRF = ×2; speed from
/// the measured preset table. With a test segment, its speed and bytes per second are projected onto the whole film.
/// </summary>
public static class EstimatePolicy
{
    /// <summary>Quick Sync speed measured at 1080p (fps).</summary>
    public const double QuickSyncFps1080 = 85;

    /// <summary>How fast a copied video is read and written (bytes per second — two hard disks; the stages read the source about three times).</summary>
    public const double CopyBytesPerSecond = 50e6;

    /// <summary>Estimates an encode.</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="budget">Time budget as a multiple of the film length.</param>
    /// <param name="measurement">A test-segment measurement of these settings, or <see langword="null"/>.</param>
    /// <returns>The estimate.</returns>
    public static TranscodeEstimate Estimate(TranscodePlan plan, double budget, SegmentMeasurement? measurement = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var source = plan.Source;
        var settings = plan.Settings;
        var duration = source.Duration;
        var frameRate = source.Video.FrameRate > 0 ? source.Video.FrameRate : 24;
        if (settings.CopyVideo)
        {
            // A copied video keeps the source's size; the copy runs at the speed of the disks.
            var copyTime = TimeSpan.FromSeconds(Math.Max(1, source.SizeBytes / CopyBytesPerSecond));
            return new TranscodeEstimate(source.SizeBytes, copyTime, duration.TotalSeconds * frameRate / copyTime.TotalSeconds, settings.Preset, true, false)
            {
                VideoBytes = FileSizePolicy.SourceVideoBytes(source),
            };
        }

        var resolution = source.Resolution;
        var slowFps = SpeedPolicy.DefaultSlowFps(resolution);
        var cpuEncoder = settings.Encoder == VideoEncoder.SvtAv1 ? VideoEncoder.SvtAv1 : VideoEncoder.X265;
        var suggested = SpeedPolicy.ChooseForBudget(
            measurement is null ? slowFps : SpeedPolicy.X265SlowFps(measurement.Fps, measurement.Preset, cpuEncoder), frameRate, budget, cpuEncoder);

        double fps;
        if (settings.Encoder == VideoEncoder.QuickSync)
        {
            fps = measurement?.Fps ?? QuickSyncFps1080 * PixelFactor(resolution);
        }
        else
        {
            fps = measurement is null
                ? slowFps * SpeedPolicy.Relative(cpuEncoder, settings.Preset)
                : SpeedPolicy.EstimateFps(measurement.Fps, measurement.Preset, settings.Preset, cpuEncoder);
        }

        // A measured speed already covers every pass of the segment; the rough speed is per pass.
        var time = SpeedPolicy.EstimateTime(duration, frameRate, fps, measurement is null && plan.IsTwoPass ? 2 : 1);
        long videoBytes;
        if (plan.VideoKbps is { } kbps)
        {
            videoBytes = TargetSizePolicy.BytesFor(kbps, duration);
        }
        else if (measurement is not null)
        {
            videoBytes = (long)(measurement.BytesPerSecond * duration.TotalSeconds);
        }
        else
        {
            videoBytes = EstimateVideoBytes(plan);
        }

        var expected = settings.RateControl == RateControlMode.TargetSize && settings.TargetSizeBytes is { } target
            ? target
            : videoBytes + plan.OtherStreamsBytes;
        var fits = time.TotalSeconds <= duration.TotalSeconds * budget * 1.05;
        return new TranscodeEstimate(expected, time, fps, suggested, fits, measurement is not null) { VideoBytes = videoBytes };
    }

    private static long EstimateVideoBytes(TranscodePlan plan)
    {
        var source = plan.Source;
        var settings = plan.Settings;
        var duration = source.Duration.TotalSeconds;
        var sourceVideo = FileSizePolicy.SourceVideoBytes(source);
        var codec = source.Video.Codec.ToLowerInvariant();
        var ratio = codec is "hevc" or "av1" or "vp9" ? CandidatePolicy.EfficientCodecVideoRatio : codec == "h264" ? CandidatePolicy.H264VideoRatio : CandidatePolicy.OlderCodecVideoRatio;
        var crf = QualityPolicy.ToX265Crf(settings.Quality, settings.Encoder);
        var scale = Math.Pow(2, (QualityPolicy.CrfFor(TranscodeGoal.Balanced, source.Resolution) - crf) / 6.0);

        // SVT-AV1 ≈ 0.85 × x265's size at the same VMAF (preset 4; preset 6 ≈ 0.92).
        var presetFactor = settings.Encoder switch
        {
            VideoEncoder.QuickSync => 0.82,
            VideoEncoder.SvtAv1 => settings.Preset switch
            {
                X265Preset.Fast or X265Preset.Medium => 0.92,
                X265Preset.Slower or X265Preset.VerySlow => 0.82,
                _ => 0.85,
            },
            _ => settings.Preset switch
            {
                X265Preset.Fast or X265Preset.Medium => 0.82,
                X265Preset.Slower or X265Preset.VerySlow => 1.03,
                _ => 1.0,
            },
        };
        var byRatio = sourceVideo * ratio;
        var cap = TypicalKbps(source.Resolution) * 2 * 1000 / 8 * duration;
        return (long)(Math.Min(byRatio, cap) * scale * presetFactor);
    }

    /// <summary>Typical video rate at the balanced CRF (kbit/s), measured: clean 1080p 2.2 Mb/s, 2160p HDR10 2.7 Mb/s at medium.</summary>
    private static double TypicalKbps(ResolutionClass resolution) => resolution switch
    {
        ResolutionClass.Uhd2160 => 4500,
        ResolutionClass.Fhd1080 => 2500,
        ResolutionClass.Hd720 => 1500,
        _ => 900,
    };

    private static double PixelFactor(ResolutionClass resolution) => resolution switch
    {
        ResolutionClass.Uhd2160 => 0.3,
        ResolutionClass.Fhd1080 => 1,
        ResolutionClass.Hd720 => 1.8,
        _ => 3,
    };
}
