namespace Kinorascope.Domain.Bitrate;

/// <summary>How fine a measured file's video is kept: per second by default (small), per frame on request.</summary>
public enum BitrateDetail
{
    /// <summary>Bytes, frames and key frames of every second (≈ 10 KB per hour); single frames are read from the file when zoomed in.</summary>
    PerSecond = 0,

    /// <summary>Every frame's time, size and key flag (≈ 0.2 MB per hour); zooming into frames works even when the file is gone.</summary>
    PerFrame = 1,
}

/// <summary>Whether a profile belongs to the file as it is now or to an earlier file at the same place (kept for the comparison).</summary>
public enum BitrateProfileRole
{
    /// <summary>The latest measurement of the file (outdated when the file changed since).</summary>
    Current = 0,

    /// <summary>A measurement kept when the file was measured again after it changed — drawn dashed beside the new one.</summary>
    Earlier = 1,
}

/// <summary>One audio track of a measured file (the default track is measured, the others on request).</summary>
/// <param name="AudioIndex">The track's place among the file's audio tracks (FFmpeg's <c>a:N</c>).</param>
/// <param name="StreamIndex">The track's stream index in the file.</param>
/// <param name="Language">Its language tag, when the file has one.</param>
/// <param name="Title">Its title, when the file has one.</param>
/// <param name="Codec">Its codec (<c>ac3</c>, <c>dts</c> …).</param>
/// <param name="Channels">Its channel count.</param>
/// <param name="IsDefault">Whether the file marks it as the default track.</param>
public sealed record AudioTrackInfo(int AudioIndex, int StreamIndex, string? Language, string? Title, string? Codec, int Channels, bool IsDefault)
{
    /// <summary>Gets a value indicating whether the track's loudness was measured.</summary>
    public bool IsMeasured { get; init; }

    /// <summary>Gets the track's whole-file loudness (gated, EBU R128), when measured.</summary>
    public double? IntegratedLufs { get; init; }

    /// <summary>Gets the track's loudness range in LU (how far its quiet and loud passages are apart), when measured.</summary>
    public double? RangeLu { get; init; }

    /// <summary>Gets where the track's sound ends (seconds from the start), when measured.</summary>
    public double? EndSeconds { get; init; }
}

/// <summary>What the file is, read before a measurement (the video stream, its frame rate and length, the audio tracks).</summary>
/// <param name="VideoStreamIndex">The video stream measured (the first one that is not a cover picture).</param>
/// <param name="VideoCodec">Its codec.</param>
/// <param name="Width">Its width.</param>
/// <param name="Height">Its height.</param>
/// <param name="FrameRate">Its nominal frame rate.</param>
/// <param name="DurationSeconds">The file's length.</param>
/// <param name="IsHdr">Whether the picture is HDR (a picture grab tonemaps it).</param>
/// <param name="AudioTracks">Every audio track.</param>
public sealed record BitrateFileFacts(
    int VideoStreamIndex, string? VideoCodec, int Width, int Height, double FrameRate, double DurationSeconds, bool IsHdr, IReadOnlyList<AudioTrackInfo> AudioTracks)
{
    /// <summary>Gets the track measured by default: the one the file marks as default, else the first.</summary>
    public AudioTrackInfo? DefaultTrack => AudioTracks.FirstOrDefault(track => track.IsDefault) ?? AudioTracks.FirstOrDefault();
}

/// <summary>
/// The video frames a measurement read, in presentation order: each frame's time (seconds from the file's first frame), size in bytes and
/// key flag. <see cref="StartSeconds"/> is the first frame's own time in the file (a later read of a range is placed by it).
/// </summary>
/// <param name="FrameRate">The nominal frame rate.</param>
/// <param name="StartSeconds">The first frame's time in the file.</param>
/// <param name="Times">Each frame's time from the first frame.</param>
/// <param name="Sizes">Each frame's size in bytes.</param>
/// <param name="Keys">Whether each frame is a key frame.</param>
public sealed record MeasuredFrames(double FrameRate, double StartSeconds, IReadOnlyList<double> Times, IReadOnlyList<int> Sizes, IReadOnlyList<bool> Keys)
{
    /// <summary>Gets the number of frames.</summary>
    public int Count => Times.Count;

    /// <summary>Gets an empty set (a file without video frames).</summary>
    public static MeasuredFrames Empty { get; } = new(0, 0, [], [], []);
}

/// <summary>The momentary loudness of one audio track every 0.1 s (EBU R128, 400 ms windows), as <see cref="LoudnessScale"/> bytes.</summary>
/// <param name="AudioIndex">The track (<c>a:N</c>).</param>
/// <param name="Momentary">One byte per 0.1 s from the track's start.</param>
public sealed record MeasuredLoudness(int AudioIndex, IReadOnlyList<byte> Momentary);

/// <summary>
/// One byte per loudness value: <c>round(−LUFS × 2)</c> — 0.5-LU steps from 0 down to −127 LUFS; 255 is silence (anything quieter, or a
/// value the decoder could not give). The gated loudness computed back from these bytes stays within 0.1 LU of FFmpeg's own.
/// </summary>
public static class LoudnessScale
{
    /// <summary>The byte of silence.</summary>
    public const byte Silence = 255;

    /// <summary>The loudest that is not silence in LUFS (the absolute gate of EBU R128).</summary>
    public const double AbsoluteGate = -70;

    /// <summary>Gets the step between two values in seconds.</summary>
    public const double StepSeconds = 0.1;

    /// <summary>Returns the byte of a loudness value (pure).</summary>
    /// <param name="lufs">The value (any number; infinity and NaN are silence).</param>
    /// <returns>The byte.</returns>
    public static byte ToByte(double lufs) =>
        double.IsFinite(lufs) ? (byte)Math.Clamp(Math.Round(-lufs * 2, MidpointRounding.AwayFromZero), 0, Silence) : Silence;

    /// <summary>Returns the loudness of a byte (pure).</summary>
    /// <param name="value">The byte.</param>
    /// <returns>LUFS (−127.5 for silence).</returns>
    public static double ToLufs(byte value) => -value / 2.0;

    /// <summary>Returns whether a byte is above the absolute gate (counts for the gated loudness).</summary>
    /// <param name="value">The byte.</param>
    /// <returns><see langword="true"/> when louder than −70 LUFS.</returns>
    public static bool IsSound(byte value) => ToLufs(value) > AbsoluteGate;

    /// <summary>Returns the mean-square energy of a loudness value (BS.1770: 10^((L + 0.691) / 10)), 0 for silence.</summary>
    /// <param name="value">The byte.</param>
    /// <returns>The energy.</returns>
    public static double Energy(byte value) => IsSound(value) ? Math.Pow(10, (ToLufs(value) + 0.691) / 10) : 0;

    /// <summary>Returns the loudness of a mean energy.</summary>
    /// <param name="energy">The energy.</param>
    /// <returns>LUFS, or <see langword="null"/> for none.</returns>
    public static double? FromEnergy(double energy) => energy > 0 ? -0.691 + (10 * Math.Log10(energy)) : null;
}
