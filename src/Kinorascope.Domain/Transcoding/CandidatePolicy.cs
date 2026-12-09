using Kinorascope.Domain.Catalog;

namespace Kinorascope.Domain.Transcoding;

/// <summary>Why a file is or is not offered as a re-encoding candidate.</summary>
public enum CandidateKind
{
    /// <summary>Offered: an older codec (H.264, MPEG-2, VC-1) or large audio — re-encoding pays off.</summary>
    Candidate = 0,

    /// <summary>Hidden: already HEVC / AV1 / VP9 — generation loss for a small saving; allowed by hand with a warning.</summary>
    AlreadyEfficient = 1,

    /// <summary>Hidden: standard definition or below — little to gain, quality to lose.</summary>
    StandardDefinition = 2,
}

/// <summary>Expected outcome of re-encoding one file with the default settings.</summary>
/// <param name="Kind">Candidate or why hidden.</param>
/// <param name="ExpectedBytes">Expected output size.</param>
/// <param name="ExpectedSavingBytes">Expected saving (size − expected output), never negative.</param>
/// <param name="Warning">Warning shown when the user adds a hidden file by hand, or <see langword="null"/>.</param>
public sealed record CandidateEstimate(CandidateKind Kind, long ExpectedBytes, long ExpectedSavingBytes, string? Warning)
{
    /// <summary>Gets the expected saving as a percentage of the file (0 when the file size is unknown).</summary>
    /// <param name="sizeBytes">The file size.</param>
    /// <returns>The percentage.</returns>
    public double SavingPercent(long sizeBytes) => sizeBytes > 0 ? 100.0 * ExpectedSavingBytes / sizeBytes : 0;
}

/// <summary>
/// Which catalogue files are worth re-encoding and a rough expected saving for sorting. The estimate is deliberately
/// simple — the real numbers come from the test segment and <em>Analyse &amp; suggest</em>.
/// </summary>
public static class CandidatePolicy
{
    /// <summary>Expected HEVC CRF 21 (balanced) size relative to an H.264 source's video — measured 0.49 (clean) … 0.8 (heavy grain).</summary>
    public const double H264VideoRatio = 0.55;

    /// <summary>Expected size ratio for MPEG-2 / VC-1 / MPEG-4 sources.</summary>
    public const double OlderCodecVideoRatio = 0.4;

    /// <summary>Expected size ratio when an HEVC / AV1 source is re-encoded anyway.</summary>
    public const double EfficientCodecVideoRatio = 0.85;

    /// <summary>Estimates one file.</summary>
    /// <param name="profile">Technical profile from the catalogue.</param>
    /// <param name="sizeBytes">File size.</param>
    /// <returns>The estimate.</returns>
    public static CandidateEstimate Evaluate(TechnicalProfile profile, long sizeBytes)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var duration = profile.Duration;
        var audioBefore = profile.AudioStreams.Sum(stream => TargetSizePolicy.BytesFor(TypicalKbps(stream), duration));
        var audioAfter = profile.AudioStreams.Sum(stream => TargetSizePolicy.BytesFor(AfterKbps(stream), duration));
        // A stream's bitrate can be a tag left over from an earlier file (a 1.5 GB film whose video says 6.5 Mbit/s for 100 minutes):
        // the video is never more than the file less its sound.
        var videoInFile = Math.Max(sizeBytes - audioBefore, sizeBytes / 2);
        var videoBefore = profile.Video.Bitrate is { } videoBitrate and > 0
            ? Math.Min(TargetSizePolicy.BytesFor(videoBitrate / 1000.0, duration), videoInFile)
            : videoInFile;

        var codec = profile.Video.Codec.ToLowerInvariant();
        var efficient = codec is "hevc" or "av1" or "vp9";
        var ratio = efficient ? EfficientCodecVideoRatio : codec == "h264" ? H264VideoRatio : OlderCodecVideoRatio;
        var expected = (long)(videoBefore * ratio) + audioAfter;
        var saving = Math.Max(0, sizeBytes - expected);

        var resolution = profile.ResolutionClass;
        if (resolution is ResolutionClass.Sd or ResolutionClass.SubSd)
        {
            return new CandidateEstimate(CandidateKind.StandardDefinition, expected, saving,
                "Standard-definition source: re-encoding gains little and may lose quality.");
        }

        return efficient
            ? new CandidateEstimate(CandidateKind.AlreadyEfficient, expected, saving,
                $"The source is already {codec.ToUpperInvariant()}: re-encoding loses a generation of quality for a small saving.")
            : new CandidateEstimate(CandidateKind.Candidate, expected, saving, null);
    }

    private static double TypicalKbps(AudioStreamInfo stream) => stream.Codec switch
    {
        "truehd" or "mlp" => 3500,
        "flac" => 2000,
        "dts" => 1509,
        "eac3" => 640,
        "ac3" => stream.Channels >= 6 ? 640 : 224,
        "aac" or "opus" or "vorbis" or "mp3" => stream.Channels >= 6 ? 384 : 160,
        _ when stream.Codec.StartsWith("pcm_", StringComparison.Ordinal) => 4608,
        _ => 448,
    };

    private static double AfterKbps(AudioStreamInfo stream) => stream.Codec switch
    {
        "truehd" or "mlp" or "flac" or "dts" => stream.Channels >= 3 ? 640 : 224,
        _ when stream.Codec.StartsWith("pcm_", StringComparison.Ordinal) => stream.Channels >= 3 ? 640 : 224,
        _ => TypicalKbps(stream),
    };
}
