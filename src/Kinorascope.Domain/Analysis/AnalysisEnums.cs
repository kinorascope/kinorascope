namespace Kinorascope.Domain.Analysis;

/// <summary>Where a copy of a film most likely came from, as classified by the AI (glossary "Source type").</summary>
public enum SourceType
{
    /// <summary>Not classified or not recognisable.</summary>
    Unknown = 0,

    /// <summary>Filmed with a camera in a cinema.</summary>
    Cam = 1,

    /// <summary>Telesync: cinema recording with a fixed camera / direct audio.</summary>
    Telesync = 2,

    /// <summary>Screener copy (watermarks, "for your consideration").</summary>
    Screener = 3,

    /// <summary>VHS / analog tape capture.</summary>
    Vhs = 4,

    /// <summary>TV broadcast capture.</summary>
    TvRip = 5,

    /// <summary>DVD rip.</summary>
    DvdRip = 6,

    /// <summary>Re-encoded web stream.</summary>
    WebRip = 7,

    /// <summary>Untouched web download.</summary>
    WebDl = 8,

    /// <summary>Blu-ray encode.</summary>
    BluRay = 9,

    /// <summary>Untouched disc remux.</summary>
    Remux = 10,

    /// <summary>Upscaled from a lower resolution.</summary>
    Upscale = 11,
}

/// <summary>Visual defects or characteristics reported by the AI. Stored as a bit set.</summary>
[Flags]
public enum QualityFlags
{
    /// <summary>No flags.</summary>
    None = 0,

    /// <summary>Edges of a cinema screen are visible.</summary>
    TheaterScreenEdges = 1 << 0,

    /// <summary>Silhouettes of the audience are visible.</summary>
    AudienceSilhouettes = 1 << 1,

    /// <summary>Perspective/keystone distortion from an off-axis camera.</summary>
    KeystoneDistortion = 1 << 2,

    /// <summary>Washed-out, low-contrast colours.</summary>
    WashedOutColors = 1 << 3,

    /// <summary>Lifted or crushed black levels.</summary>
    LiftedOrCrushedBlacks = 1 << 4,

    /// <summary>Clipped highlights.</summary>
    BlownHighlights = 1 << 5,

    /// <summary>Heavy compression blocking.</summary>
    HeavyBlocking = 1 << 6,

    /// <summary>Heavy blur / lack of detail.</summary>
    HeavyBlur = 1 << 7,

    /// <summary>Heavy noise (beyond natural film grain).</summary>
    HeavyNoise = 1 << 8,

    /// <summary>Interlacing (combing) artefacts.</summary>
    Interlacing = 1 << 9,

    /// <summary>VHS tracking noise or tape artefacts.</summary>
    VhsTrackingNoise = 1 << 10,

    /// <summary>Chroma bleeding.</summary>
    ChromaBleed = 1 << 11,

    /// <summary>Watermark burned into the picture.</summary>
    Watermark = 1 << 12,

    /// <summary>TV channel logo.</summary>
    ChannelLogo = 1 << 13,

    /// <summary>Hard-coded (burned-in) subtitles.</summary>
    HardcodedSubtitles = 1 << 14,

    /// <summary>Black bars on all four sides.</summary>
    Windowboxed = 1 << 15,

    /// <summary>Wrong (stretched/squeezed) aspect ratio.</summary>
    StretchedAspect = 1 << 16,

    /// <summary>Strong colour cast.</summary>
    ColorCast = 1 << 17,

    /// <summary>Soft picture typical of an upscale.</summary>
    UpscaledSoftness = 1 << 18,
}

/// <summary>Named band of the final score.</summary>
public enum QualityTier
{
    /// <summary>0.0–1.9.</summary>
    Unwatchable = 0,

    /// <summary>2.0–3.9 — CAM/TS grade.</summary>
    Bad = 1,

    /// <summary>4.0–5.4.</summary>
    Poor = 2,

    /// <summary>5.5–6.9 — standard definition.</summary>
    Standard = 3,

    /// <summary>7.0–8.4 — HD.</summary>
    Good = 4,

    /// <summary>8.5–10.0.</summary>
    Excellent = 5,
}

/// <summary>Which default weight set a library uses for the final score.</summary>
public enum ScoringProfile
{
    /// <summary>SD-oriented library (e.g. DivX): the AI verdict dominates.</summary>
    StandardDefinition = 0,

    /// <summary>HD-oriented library: resolution and HDR carry more weight.</summary>
    HighDefinition = 1,
}

/// <summary>Lifecycle of a quality analysis.</summary>
public enum AnalysisStatus
{
    /// <summary>Created, frames not captured yet.</summary>
    Pending = 0,

    /// <summary>Frames and metrics are available.</summary>
    FramesCaptured = 1,

    /// <summary>Final score computed (provisional without AI, or with AI).</summary>
    Completed = 2,

    /// <summary>The analysis failed (see failure reason).</summary>
    Failed = 3,

    /// <summary>Replaced by a newer analysis (kept as history).</summary>
    Superseded = 4,
}

/// <summary>Kind of a captured image.</summary>
public enum FrameKind
{
    /// <summary>A frame sampled at a random position, stored at native resolution.</summary>
    Sampled = 0,

    /// <summary>A 1:1 native-resolution centre crop for HD/UHD detail judgement.</summary>
    NativeCrop = 1,
}

/// <summary>
/// How FFmpeg reached the frame position. <see cref="Hybrid"/> is a fallback for files whose index marks frames as
/// keyframes that are not (FFmpeg: "first frame is no keyframe"): the fast seek then decodes a P-frame without its
/// reference and returns a grey "residual" picture. A hybrid frame therefore also signals a file that should be
/// re-indexed or re-encoded (file health, backlog B5).
/// </summary>
public enum FrameSeekMode
{
    /// <summary>Input-side fast seek to the timestamp.</summary>
    Fast = 0,

    /// <summary>Fast seek 20 s earlier, then decode up to the timestamp (correct references).</summary>
    Hybrid = 1,

    /// <summary>Captured before the keyframe check existed — the index was not verified.</summary>
    Unknown = 2,
}

/// <summary>Why a capture attempt was not used.</summary>
public enum FrameRejectionReason
{
    /// <summary>Black frame (mean luma below the threshold and no highlights).</summary>
    Black = 0,

    /// <summary>Near-white frame.</summary>
    White = 1,

    /// <summary>Grey residual picture of a P-frame decoded without its reference (broken keyframe index).</summary>
    DecodeArtefact = 2,

    /// <summary>FFmpeg failed or produced no metrics.</summary>
    CaptureFailed = 3,
}

/// <summary>How an HDR frame was converted to SDR before analysis.</summary>
public enum TonemapMethod
{
    /// <summary>SDR source, no conversion.</summary>
    None = 0,

    /// <summary><c>zscale</c> + <c>tonemap=hable</c> to BT.709.</summary>
    ZscaleHable = 1,

    /// <summary><c>libplacebo</c> (Dolby Vision profile 5).</summary>
    Libplacebo = 2,

    /// <summary>HDR source that could not be converted correctly — colours unreliable.</summary>
    Unavailable = 3,
}
