namespace Kinorascope.Domain.Health;

/// <summary>How serious a finding is.</summary>
public enum HealthSeverity
{
    /// <summary>Worth knowing; nothing is wrong with the picture.</summary>
    Note = 0,

    /// <summary>Something to look at (seeking, length, audio).</summary>
    Warning = 1,

    /// <summary>The file is damaged or incomplete.</summary>
    Problem = 2,
}

/// <summary>What a finding is about.</summary>
public enum HealthFindingKind
{
    /// <summary>Parts of the file are zeros — a download that never finished.</summary>
    ZeroFilled = 0,

    /// <summary>The container says the picture goes on past the end of the file.</summary>
    CutOff = 1,

    /// <summary>The video stream ends well before the container's duration.</summary>
    VideoEndsEarly = 2,

    /// <summary>The first audio track ends well before the video.</summary>
    AudioEndsEarly = 3,

    /// <summary>The decoder reported damage in the samples (or in the whole file).</summary>
    DecodeErrors = 4,

    /// <summary>No readable video stream.</summary>
    NoVideo = 5,

    /// <summary>The length differs from TMDB's runtime.</summary>
    LengthDiffers = 6,

    /// <summary>The first audio track is silent in every sample.</summary>
    AudioSilent = 7,

    /// <summary>No seek index (AVI without one, Matroska without Cues) — a remux rebuilds it.</summary>
    NoSeekIndex = 8,

    /// <summary>Only the tail of the index is missing; the picture is complete.</summary>
    IndexTailMissing = 9,

    /// <summary>Unknown data after the end of the container's structure.</summary>
    TrailingData = 10,

    /// <summary>The content is another container than the extension says.</summary>
    WrongExtension = 11,

    /// <summary>The two channels of the first audio track are the same (mono in stereo).</summary>
    DualMono = 12,

    /// <summary>The first audio track is mono.</summary>
    MonoOnly = 13,

    /// <summary>The first audio track is very quiet.</summary>
    VeryQuiet = 14,

    /// <summary>A part of a film split into several files (CD1, CD2 …) is not there, by the file names.</summary>
    PartMissing = 15,

    /// <summary>The first audio track cannot be opened by the decoder (an Ogg Vorbis track without its headers).</summary>
    AudioUnreadable = 16,
}

/// <summary>The container a file really is, by its first bytes.</summary>
public enum ContainerKind
{
    /// <summary>Not recognised.</summary>
    Unknown = 0,

    /// <summary>RIFF AVI.</summary>
    Avi = 1,

    /// <summary>Matroska / WebM.</summary>
    Matroska = 2,

    /// <summary>MP4 / QuickTime.</summary>
    Mp4 = 3,

    /// <summary>Ogg (OGM).</summary>
    Ogg = 4,

    /// <summary>MPEG program stream (VOB, MPG).</summary>
    MpegPs = 5,

    /// <summary>MPEG transport stream.</summary>
    MpegTs = 6,

    /// <summary>ASF (WMV).</summary>
    Asf = 7,

    /// <summary>Flash video.</summary>
    Flv = 8,

    /// <summary>RIFF CDXA (a Video CD's <c>.dat</c>).</summary>
    Cdxa = 9,

    /// <summary>The file starts with zeros — no header at all.</summary>
    Zeros = 10,
}

/// <summary>How far a check went.</summary>
public enum HealthCheckLevel
{
    /// <summary>Structure, zeros, stream ends, decode samples.</summary>
    Quick = 0,

    /// <summary>The whole file decoded as well.</summary>
    Full = 1,
}

/// <summary>One finding of a file.</summary>
/// <param name="Kind">What it is about.</param>
/// <param name="Severity">How serious.</param>
/// <param name="AtSeconds">Where in the film, when known.</param>
/// <param name="Share">Share of the file (0–1), when it applies.</param>
/// <param name="Value">The measured value (minutes, bytes, windows, LUFS …), when it applies.</param>
/// <param name="Expected">What was expected (TMDB minutes, the duration, the number of windows …).</param>
/// <param name="Detail">A detail: the suggested extension, the first decoder message; the number of parts of a film's length; the missing
/// part numbers (<c>1,3</c>).</param>
public sealed record HealthFinding(HealthFindingKind Kind, HealthSeverity Severity, double? AtSeconds = null, double? Share = null, double? Value = null,
    double? Expected = null, string? Detail = null);

/// <summary>What the container's own structure says.</summary>
/// <param name="Kind">The real container.</param>
/// <param name="HasSeekIndex">AVI index / Matroska Cues present; <see langword="null"/> when not applicable.</param>
/// <param name="MissingPictureBytes">Bytes of picture data the structure expects past the end of the file.</param>
/// <param name="MissingIndexBytes">Bytes missing at the end while the picture is complete (the index tail).</param>
/// <param name="TrailingBytes">Unknown bytes after the end of the structure.</param>
public sealed record ContainerFacts(ContainerKind Kind, bool? HasSeekIndex = null, long MissingPictureBytes = 0, long MissingIndexBytes = 0, long TrailingBytes = 0);

/// <summary>Zero-filled blocks found by sampling.</summary>
/// <param name="Samples">Blocks read at even positions (the share is theirs).</param>
/// <param name="ZeroSamples">Of them, the blocks that were all zeros.</param>
/// <param name="FirstZeroAt">Where the first zero block is (share of the file), when any.</param>
/// <param name="StartsWithZeros">Whether the very first block is zeros.</param>
/// <param name="EndsWithZeros">Whether one of the last blocks is zeros (an index never written — the first part of a film in two parts).</param>
public sealed record ZeroScan(int Samples, int ZeroSamples, double? FirstZeroAt, bool StartsWithZeros, bool EndsWithZeros = false)
{
    /// <summary>Gets the share of zero blocks at the even positions (the last blocks are read apart and do not count).</summary>
    public double Share => Samples == 0 ? 0 : (double)ZeroSamples / Samples;
}

/// <summary>Where the streams end.</summary>
/// <param name="DurationSeconds">The container's duration.</param>
/// <param name="VideoEndSeconds">The first video stream's last packet end.</param>
/// <param name="AudioEndSeconds">The first audio stream's last packet end.</param>
public sealed record StreamEnds(double DurationSeconds, double? VideoEndSeconds, double? AudioEndSeconds);

/// <summary>One decode sample.</summary>
/// <param name="AtSeconds">Where it starts.</param>
/// <param name="Errors">Real decoder errors (harmless messages left out).</param>
/// <param name="FirstError">The first real error message.</param>
/// <param name="LoudnessLufs">Integrated loudness of the first audio track in the window.</param>
/// <param name="LeftRightPeakDb">Peak of the left − right difference (dB); very low = the same on both channels.</param>
public sealed record DecodeWindow(double AtSeconds, int Errors, string? FirstError = null, double? LoudnessLufs = null, double? LeftRightPeakDb = null);

/// <summary>One file of a film for the findings of the whole film (<see cref="FileHealthPolicy.EvaluateFilm"/>).</summary>
/// <param name="BaseName">The file's name without its extension (<c>Tessaly Point (2001) CD2</c>).</param>
/// <param name="DurationSeconds">Its measured duration, or <see langword="null"/> when its check failed.</param>
public sealed record FilmPartFile(string BaseName, double? DurationSeconds);

/// <summary>Everything one check measured on one file.</summary>
/// <param name="Extension">The file's extension (without the dot, lower case).</param>
/// <param name="Container">The container's structure.</param>
/// <param name="Zeros">Zero-filled blocks.</param>
/// <param name="Ends">Where the streams end, when read.</param>
/// <param name="Windows">The decode samples.</param>
/// <param name="HasVideo">Whether a video stream was found.</param>
/// <param name="AudioChannels">Channels of the first audio track (0 = no audio).</param>
/// <param name="ExpectedMinutes">TMDB's runtime, when known.</param>
/// <param name="IsEpisode">Whether the file is an episode (an episode only counts when shorter).</param>
/// <param name="Level">How far the check went.</param>
/// <param name="FullErrors">Real errors of the whole decode (full check), when run.</param>
/// <param name="FullFirstErrorAt">Where the first one is.</param>
/// <param name="FullFirstError">The first one's message.</param>
/// <param name="AudioError">Why the first audio track cannot be opened (the decoder's message), or <see langword="null"/>.</param>
public sealed record HealthMeasurement(
    string Extension,
    ContainerFacts Container,
    ZeroScan Zeros,
    StreamEnds? Ends,
    IReadOnlyList<DecodeWindow> Windows,
    bool HasVideo,
    int AudioChannels,
    double? ExpectedMinutes = null,
    bool IsEpisode = false,
    HealthCheckLevel Level = HealthCheckLevel.Quick,
    int? FullErrors = null,
    double? FullFirstErrorAt = null,
    string? FullFirstError = null,
    string? AudioError = null);
