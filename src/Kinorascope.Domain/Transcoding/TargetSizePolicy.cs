using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Transcoding;

/// <summary>
/// Target-size math: video kbit/s = (target × (1 − container overhead) − every other stream) × 8 / duration
/// (FFmpeg wiki formula, with the copied streams measured instead of guessed). Impossible targets are refused.
/// </summary>
public static class TargetSizePolicy
{
    /// <summary>Matroska overhead assumed on top of the streams (cues, block headers) — research: ≈ 0.5–1 %.</summary>
    public const double ContainerOverhead = 0.01;

    /// <summary>Returns the lowest sensible video bitrate for a resolution (kbit/s); a target below it is refused.</summary>
    /// <param name="resolution">Source resolution.</param>
    /// <returns>kbit/s.</returns>
    public static int MinimumVideoKbps(ResolutionClass resolution) => resolution switch
    {
        ResolutionClass.Uhd2160 => 2500,
        ResolutionClass.Fhd1080 => 700,
        ResolutionClass.Hd720 => 400,
        _ => 200,
    };

    /// <summary>Computes the video bitrate that reaches a target size.</summary>
    /// <param name="targetBytes">Target file size.</param>
    /// <param name="duration">Film duration.</param>
    /// <param name="otherStreamsBytes">Bytes of every non-video stream in the output (copied + converted + subtitles).</param>
    /// <param name="resolution">Source resolution (for the minimum).</param>
    /// <returns>The bitrate in kbit/s, or why the target cannot be reached.</returns>
    public static Result<int> VideoKbps(long targetBytes, TimeSpan duration, long otherStreamsBytes, ResolutionClass resolution)
    {
        if (duration <= TimeSpan.Zero)
        {
            return Result.Failure<int>(new Error("Transcode.UnknownDuration", "The film's duration is unknown."));
        }

        var available = (targetBytes * (1 - ContainerOverhead)) - otherStreamsBytes;
        var kbps = available * 8 / 1000 / duration.TotalSeconds;
        var minimum = MinimumVideoKbps(resolution);
        if (kbps < minimum)
        {
            var needed = (otherStreamsBytes + (minimum * 1000.0 / 8 * duration.TotalSeconds)) / (1 - ContainerOverhead);
            return Result.Failure<int>(new Error(
                "Transcode.TargetTooSmall",
                $"The target is too small: audio and subtitles alone take {otherStreamsBytes / 1e9:0.00} GB; at least " +
                $"{needed / 1e9:0.00} GB is needed for {minimum} kbit/s of video."));
        }

        return Result.Success((int)Math.Floor(kbps));
    }

    /// <summary>Estimates the bytes of a stream from its bitrate and the duration.</summary>
    /// <param name="kbps">Bitrate in kbit/s.</param>
    /// <param name="duration">Duration.</param>
    /// <returns>Bytes.</returns>
    public static long BytesFor(double kbps, TimeSpan duration) => (long)(kbps * 1000 / 8 * duration.TotalSeconds);
}
