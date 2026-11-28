using Kinorascope.Domain.Catalog;

namespace Kinorascope.Domain.Transcoding;

/// <summary>Video encoder.</summary>
public enum VideoEncoder
{
    /// <summary>libx265 on the CPU — best quality per bit (default).</summary>
    X265 = 0,

    /// <summary>Intel Quick Sync <c>hevc_qsv</c> — about ten times faster, about x265 <c>medium</c> efficiency.</summary>
    QuickSync = 1,

    /// <summary>
    /// SVT-AV1 (<c>libsvtav1</c>) on the CPU — measured 17–25 % smaller than x265 at the same VMAF on grainy and 720p films and
    /// 2–3× faster; no gain on clean, finely noisy material; no Dolby Vision / HDR10+.
    /// </summary>
    SvtAv1 = 2,
}

/// <summary>Which encoders <em>Analyse &amp; suggest</em> tries for a film.</summary>
public enum SuggestEncoders
{
    /// <summary>x265 and AV1: the smaller file at the target VMAF wins (default).</summary>
    Both = 0,

    /// <summary>x265 only.</summary>
    X265 = 1,

    /// <summary>AV1 only.</summary>
    Av1 = 2,
}

/// <summary>Rate control.</summary>
public enum RateControlMode
{
    /// <summary>Constant quality (CRF; for Quick Sync the ICQ quality value).</summary>
    Crf = 0,

    /// <summary>Two passes to a target file size.</summary>
    TargetSize = 1,

    /// <summary>Two passes to a video bitrate.</summary>
    Bitrate = 2,

    /// <summary>Constant quality with a VBV ceiling (player level limits, Dolby Vision).</summary>
    CappedCrf = 3,
}

/// <summary>The goal chosen in the simple settings.</summary>
public enum TranscodeGoal
{
    /// <summary>Lowest CRF of the three quality steps.</summary>
    BestQuality = 0,

    /// <summary>The default quality step.</summary>
    Balanced = 1,

    /// <summary>The smaller-file quality step.</summary>
    Smaller = 2,

    /// <summary>Two passes to a size in GB.</summary>
    TargetSize = 3,

    /// <summary>The CRF that reaches a VMAF target, found on samples.</summary>
    QualityTarget = 4,
}

/// <summary>x265 presets offered by the app, fastest first.</summary>
public enum X265Preset
{
    /// <summary>x265 <c>fast</c>.</summary>
    Fast = 0,

    /// <summary>x265 <c>medium</c> (the x265 default).</summary>
    Medium = 1,

    /// <summary>x265 <c>slow</c>.</summary>
    Slow = 2,

    /// <summary>x265 <c>slower</c>.</summary>
    Slower = 3,

    /// <summary>x265 <c>veryslow</c>.</summary>
    VerySlow = 4,
}

/// <summary>The speed choice of the simple settings (<see cref="SpeedChoice"/>).</summary>
public enum EncodeSpeed
{
    /// <summary>The slowest preset that fits the time budget (measured speeds) — stored as <see cref="TranscodeSettings.FitTimeBudget"/>.</summary>
    FitBudget = 0,

    /// <summary>x265 medium (AV1 preset 6).</summary>
    Fast = 1,

    /// <summary>x265 slow (AV1 preset 4).</summary>
    Balanced = 2,

    /// <summary>x265 slower (AV1 preset 3).</summary>
    Thorough = 3,
}

/// <summary>Kind of a stream in the source file.</summary>
public enum TrackKind
{
    /// <summary>Video.</summary>
    Video = 0,

    /// <summary>Audio.</summary>
    Audio = 1,

    /// <summary>Subtitles.</summary>
    Subtitle = 2,
}

/// <summary>What happens to one audio or subtitle track.</summary>
public enum TrackAction
{
    /// <summary>Copied unchanged.</summary>
    Copy = 0,

    /// <summary>Converted (audio only).</summary>
    Convert = 1,

    /// <summary>Left out of the output.</summary>
    Drop = 2,

    /// <summary>
    /// The user's tick on one track: kept as the rules say — copied or converted — even when its language
    /// is unticked. Only a choice; a planned track is always copied, converted or dropped.
    /// </summary>
    Keep = 3,
}

/// <summary>Default handling of audio tracks in the simple settings.</summary>
public enum AudioHandling
{
    /// <summary>Every audio track is copied.</summary>
    KeepAll = 0,

    /// <summary>Large tracks (lossless, DTS, anything above the copy limit) are converted to the chosen codec (default AC-3).</summary>
    ConvertLarge = 1,
}

/// <summary>Codec of converted audio tracks.</summary>
public enum AudioCodec
{
    /// <summary>Dolby Digital (AC-3) — plays everywhere, also over ARC / S/PDIF.</summary>
    Ac3 = 0,

    /// <summary>Dolby Digital Plus (E-AC-3) — FFmpeg's encoder gives AC-3 quality in E-AC-3 framing.</summary>
    Eac3 = 1,

    /// <summary>Opus — smallest; some TVs need the server to transcode it.</summary>
    Opus = 2,

    /// <summary>AAC (FFmpeg's native encoder).</summary>
    Aac = 3,
}

/// <summary>What to do with HDR10+ / Dolby Vision dynamic metadata.</summary>
public enum DynamicHdrHandling
{
    /// <summary>Keep HDR10+ / Dolby Vision when the needed tool or build is available.</summary>
    Keep = 0,

    /// <summary>Keep only the HDR10 base (static metadata).</summary>
    FallBackToHdr10 = 1,
}

/// <summary>Where in the encode folder the output goes.</summary>
public enum OutputFolderLayout
{
    /// <summary>A sub-folder named like the source's folder (default) — easy to move next to the original.</summary>
    SourceFolderName = 0,

    /// <summary>Directly in the encode folder.</summary>
    Flat = 1,
}

/// <summary>Lifecycle of a queue entry.</summary>
public enum TranscodeState
{
    /// <summary>Waiting in the queue.</summary>
    Queued = 0,

    /// <summary>Being encoded.</summary>
    Running = 1,

    /// <summary>Paused by the user (the FFmpeg process is suspended).</summary>
    Paused = 2,

    /// <summary>Finished and verified.</summary>
    Completed = 3,

    /// <summary>Finished, but the verification found a problem (the output is kept for the user to judge).</summary>
    CompletedWithWarnings = 4,

    /// <summary>Failed (the unfinished output is removed).</summary>
    Failed = 5,

    /// <summary>Cancelled by the user (the unfinished output is removed).</summary>
    Cancelled = 6,
}

/// <summary>One audio or subtitle stream of the source file.</summary>
/// <param name="Index">Absolute stream index in the source (FFmpeg <c>0:N</c>).</param>
/// <param name="Kind">Audio or subtitles.</param>
/// <param name="Codec">FFmpeg codec name, e.g. <c>dts</c>, <c>truehd</c>, <c>subrip</c>.</param>
/// <param name="Profile">Codec profile, e.g. <c>DTS-HD MA</c>, when reported.</param>
/// <param name="Channels">Channel count (audio).</param>
/// <param name="Bitrate">Bitrate in bits per second, when known (stream or Matroska statistics tag).</param>
/// <param name="Language">ISO 639-2 language as tagged, or <see langword="null"/>.</param>
/// <param name="Title">Track title, when tagged.</param>
/// <param name="IsDefault">Default flag.</param>
/// <param name="IsForced">Forced flag.</param>
/// <param name="SizeBytes">Size of the track in bytes (Matroska statistics tag), when known.</param>
/// <param name="SampleRate">Sample rate in Hz (audio), when reported.</param>
/// <param name="BitDepth">Bits per sample of a lossless track (audio), when reported.</param>
public sealed record SourceTrack(
    int Index,
    TrackKind Kind,
    string Codec,
    string? Profile,
    int Channels,
    long? Bitrate,
    string? Language,
    string? Title,
    bool IsDefault,
    bool IsForced,
    long? SizeBytes,
    int? SampleRate = null,
    int? BitDepth = null)
{
    /// <summary>Gets the language key used for the language ticks (<c>und</c> when untagged).</summary>
    public string LanguageKey => LanguageCodes.Normalize(Language);

    /// <summary>Gets a value indicating whether the track is lossless or a format the copy rule always converts.</summary>
    public bool IsLossless => CodecNames.IsLossless(Codec, Profile);

    /// <summary>Gets a value indicating whether the track carries object audio (Dolby Atmos / DTS:X) that a conversion loses.</summary>
    public bool HasObjectAudio =>
        Profile is { } profile &&
        (profile.Contains("Atmos", StringComparison.OrdinalIgnoreCase) || profile.Contains("DTS:X", StringComparison.OrdinalIgnoreCase));

    /// <summary>Gets a value indicating whether the stream is a bitmap subtitle (PGS, VobSub, DVB).</summary>
    public bool IsBitmapSubtitle => Codec is "hdmv_pgs_subtitle" or "dvd_subtitle" or "dvb_subtitle";
}

/// <summary>
/// Exact timing of the source video: the frame rate as a fraction (e.g. 24000/1001) and the start times that place the video in
/// the file's timeline. A part of the film can be cut frame-exactly only from a constant frame rate.
/// </summary>
/// <param name="RateNumerator">Frame rate numerator (<c>r_frame_rate</c>).</param>
/// <param name="RateDenominator">Frame rate denominator.</param>
/// <param name="IsConstant">Whether the frame rate is constant (the real and the average frame rate agree).</param>
/// <param name="VideoStartSeconds">Start time of the video stream.</param>
/// <param name="FileStartSeconds">Start time of the file (the earliest stream).</param>
public sealed record VideoTiming(long RateNumerator, long RateDenominator, bool IsConstant, double VideoStartSeconds, double FileStartSeconds)
{
    /// <summary>Gets the frame rate.</summary>
    public double FramesPerSecond => RateDenominator > 0 ? (double)RateNumerator / RateDenominator : 0;

    /// <summary>Gets how far the video starts after the start of the file (FFmpeg's <c>-ss</c> counts from the file start).</summary>
    public double VideoOffsetSeconds => Math.Max(0, VideoStartSeconds - FileStartSeconds);

    /// <summary>Returns the time of a frame in seconds from the first video frame.</summary>
    /// <param name="frame">0-based frame number.</param>
    /// <returns>Seconds.</returns>
    public double SecondsOf(long frame) => RateNumerator > 0 ? (double)frame * RateDenominator / RateNumerator : 0;

    /// <summary>
    /// Returns the input seek (seconds from the start of the file) at which FFmpeg's accurate seek starts exactly at a frame: half a
    /// frame before it, so millisecond timestamps (Matroska) never round to the neighbour. The first frame needs no seek.
    /// </summary>
    /// <param name="frame">0-based frame number.</param>
    /// <returns>Seconds, or <see langword="null"/> for the first frame.</returns>
    public double? SeekSecondsOf(long frame) =>
        frame <= 0 || RateNumerator <= 0 ? null : VideoOffsetSeconds + ((frame - 0.5) * RateDenominator / RateNumerator);
}

/// <summary>Static HDR10 metadata of the source (mastering display and content light level).</summary>
/// <param name="MasterDisplay">x265 <c>master-display</c> value, e.g. <c>G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(10000000,50)</c>.</param>
/// <param name="MaxCll">x265 <c>max-cll</c> value, e.g. <c>1000,400</c>.</param>
public sealed record Hdr10Metadata(string? MasterDisplay, string? MaxCll);

/// <summary>Everything the encoder needs to know about a source file (probed when it is added and before the encode).</summary>
/// <param name="Path">Absolute path of the source (read only — Rule #1).</param>
/// <param name="SizeBytes">File size.</param>
/// <param name="Duration">Duration.</param>
/// <param name="Container">Container format name.</param>
/// <param name="VideoIndex">Absolute index of the main video stream.</param>
/// <param name="Video">The main video stream.</param>
/// <param name="FrameCount">Number of video frames, when known (Matroska statistics tag).</param>
/// <param name="VideoBytes">Size of the video stream in bytes, when known.</param>
/// <param name="Hdr10">Static HDR10 metadata, when present.</param>
/// <param name="Tracks">Audio and subtitle tracks in file order.</param>
/// <param name="AttachmentCount">Attachments (fonts) — kept.</param>
/// <param name="CoverImageCount">Attached pictures (cover art) — copied, never encoded.</param>
/// <param name="ChapterCount">Chapters — kept.</param>
/// <param name="Timing">Exact frame rate and start times of the video, when known (needed to encode in parts).</param>
/// <param name="GoPro">The GoPro recording (telemetry, timecode, camera) of a GoPro clip, otherwise <see langword="null"/>.</param>
/// <param name="Rotation">The video's display rotation in degrees (a camera held upright writes ±90), 0 when none.</param>
public sealed record TranscodeSource(
    string Path,
    long SizeBytes,
    TimeSpan Duration,
    string Container,
    int VideoIndex,
    VideoStreamInfo Video,
    long? FrameCount,
    long? VideoBytes,
    Hdr10Metadata? Hdr10,
    IReadOnlyList<SourceTrack> Tracks,
    int AttachmentCount,
    int CoverImageCount,
    int ChapterCount,
    VideoTiming? Timing = null,
    GoProRecording? GoPro = null,
    int Rotation = 0)
{
    /// <summary>Gets what the source is: a GoPro clip when it carries GoPro telemetry, otherwise a film.</summary>
    public EncodeSourceKind Kind => GoPro is null ? EncodeSourceKind.Film : EncodeSourceKind.GoPro;

    /// <summary>
    /// Gets a value indicating whether the picture is shown turned by a quarter (±90°): FFmpeg turns it upright when it encodes, so the
    /// encode's width and height are swapped and it carries no rotation; a copied video keeps the rotation (measured on an upright GoPro
    /// clip).
    /// </summary>
    public bool IsTurnedSideways => Math.Abs(Rotation) % 180 == 90;

    /// <summary>Gets the audio tracks.</summary>
    public IEnumerable<SourceTrack> Audio => Tracks.Where(track => track.Kind == TrackKind.Audio);

    /// <summary>Gets the subtitle tracks.</summary>
    public IEnumerable<SourceTrack> Subtitles => Tracks.Where(track => track.Kind == TrackKind.Subtitle);

    /// <summary>Gets the resolution class of the video.</summary>
    public ResolutionClass Resolution => ResolutionClassifier.Classify(Video.Width, Video.Height);
}

/// <summary>Language codes: normalisation of the tags found in files (ISO 639-1 / 639-2 B and T forms).</summary>
public static class LanguageCodes
{
    /// <summary>The key of untagged tracks.</summary>
    public const string Unknown = "und";

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "eng", ["sr"] = "srp", ["scc"] = "srp", ["hr"] = "hrv", ["scr"] = "hrv", ["bs"] = "bos", ["sl"] = "slv",
        ["mk"] = "mac", ["mkd"] = "mac", ["de"] = "ger", ["deu"] = "ger", ["fr"] = "fre", ["fra"] = "fre", ["es"] = "spa",
        ["it"] = "ita", ["ru"] = "rus", ["pt"] = "por", ["nl"] = "dut", ["nld"] = "dut", ["ja"] = "jpn", ["zh"] = "chi",
        ["zho"] = "chi", ["ko"] = "kor", ["pl"] = "pol", ["cs"] = "cze", ["ces"] = "cze", ["hu"] = "hun", ["tr"] = "tur",
        ["sv"] = "swe", ["da"] = "dan", ["no"] = "nor", ["fi"] = "fin", ["el"] = "gre", ["ell"] = "gre", ["ro"] = "rum",
        ["ron"] = "rum", ["bg"] = "bul", ["uk"] = "ukr", ["hi"] = "hin", ["ar"] = "ara", ["he"] = "heb", ["th"] = "tha",
        ["sk"] = "slo", ["slk"] = "slo", ["sq"] = "alb", ["sqi"] = "alb",
    };

    /// <summary>Normalises a language tag to the three-letter key used for the language ticks.</summary>
    /// <param name="language">Tag as found in the file (<c>eng</c>, <c>en</c>, <c>en-US</c>, empty).</param>
    /// <returns>The key, <see cref="Unknown"/> when untagged.</returns>
    public static string Normalize(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return Unknown;
        }

        var primary = language.Trim().Split('-', '_')[0].ToLowerInvariant();
        if (primary is "und" or "unk" or "mis" or "zxx" or "")
        {
            return Unknown;
        }

        return Aliases.TryGetValue(primary, out var alias) ? alias : primary;
    }

    /// <summary>Whether a list of language tags (any spelling) names the language of a key.</summary>
    /// <param name="codes">The tags, e.g. an entry's excluded languages.</param>
    /// <param name="key">A normalised key (<see cref="Normalize"/>).</param>
    /// <returns><see langword="true"/> when one of the tags normalises to the key.</returns>
    public static bool Names(IEnumerable<string> codes, string key)
    {
        ArgumentNullException.ThrowIfNull(codes);
        return codes.Any(code => Normalize(code) == key);
    }

    /// <summary>
    /// The languages left out after the editor's language ticks: every stored tag keeps its place — the tick of its language decides
    /// when the film has that language, a language the film has no track of stays as stored — then the newly unticked languages in
    /// the ticks' order. An unchanged editor gives the stored list back unchanged.
    /// </summary>
    /// <param name="stored">The entry's excluded languages as stored.</param>
    /// <param name="ticks">The film's languages (normalised keys) and whether each is unticked.</param>
    /// <returns>The excluded languages to store.</returns>
    public static IReadOnlyList<string> Excluded(IReadOnlyList<string> stored, IReadOnlyList<(string Code, bool IsExcluded)> ticks)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(ticks);
        var excluded = stored.Where(code => ticks.All(tick => tick.Code != Normalize(code)) || ticks.Any(tick => tick.Code == Normalize(code) && tick.IsExcluded))
            .ToList();
        excluded.AddRange(ticks.Where(tick => tick.IsExcluded && !Names(excluded, tick.Code)).Select(tick => tick.Code));
        return excluded;
    }
}
