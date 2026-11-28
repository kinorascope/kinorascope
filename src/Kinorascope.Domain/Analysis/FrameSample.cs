using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Analysis;

/// <summary>Local picture metrics of one frame, measured by FFmpeg filters after tonemapping.</summary>
/// <param name="LumaAverage">Mean luma (YAVG, 0–255).</param>
/// <param name="LumaMinimum">Minimum luma (YMIN) — lifted blacks are a CAM tell-tale.</param>
/// <param name="LumaMaximum">Maximum luma (YMAX).</param>
/// <param name="SaturationAverage">Mean saturation (SATAVG).</param>
/// <param name="Blur">Blurriness from <c>blurdetect</c> (higher = blurrier).</param>
/// <param name="Blockiness">Blockiness from <c>blockdetect</c> (higher = more blocking).</param>
public sealed record FrameMetrics(
    double LumaAverage,
    double LumaMinimum,
    double LumaMaximum,
    double SaturationAverage,
    double Blur,
    double Blockiness)
{
    /// <summary>
    /// Returns whether the frame looks like a decode artefact rather than a picture: mid-grey (YAVG ≈ 128), colourless and
    /// blocky — the "residual" image of a P-frame decoded without its reference (verified on a real file).
    /// Black-and-white films are not affected: their frames are not blocky at mid-grey.
    /// </summary>
    /// <returns><see langword="true"/> for a decode artefact.</returns>
    public bool LooksLikeDecodeArtefact() =>
        Math.Abs(LumaAverage - 128) < 2.5 && SaturationAverage < 1.5 && Blockiness > 5;

    /// <summary>
    /// Returns whether the frame is black: dark on average <em>and</em> without highlights. A dark
    /// scene of a modern film (mean 15, brightest pixel 255 — a night scene of a recent film) is a picture and is kept.
    /// </summary>
    /// <param name="meanThreshold">Mean luma below which a frame may be black.</param>
    /// <param name="highlightThreshold">Brightest luma below which a dark frame is black.</param>
    /// <returns><see langword="true"/> for a black frame.</returns>
    public bool IsBlack(double meanThreshold, double highlightThreshold) => LumaAverage < meanThreshold && LumaMaximum < highlightThreshold;
}

/// <summary>
/// One capture attempt that was not used: kept with the analysis because repeated rejections — especially decode
/// artefacts and failures — are the strongest signal of a damaged file (file-health check, backlog B5).
/// </summary>
/// <param name="Kind">Sampled frame or native crop.</param>
/// <param name="Index">Slot index.</param>
/// <param name="PartNumber">Part of the source.</param>
/// <param name="TimestampSeconds">Position that was tried.</param>
/// <param name="Reason">Why it was rejected.</param>
/// <param name="Metrics">Metrics of the rejected frame, when FFmpeg produced them.</param>
/// <param name="SeekMode">Seek mode of the attempt, when known.</param>
/// <param name="Error">FFmpeg error text for failed attempts.</param>
public sealed record FrameRejection(
    FrameKind Kind,
    int Index,
    int PartNumber,
    double TimestampSeconds,
    FrameRejectionReason Reason,
    FrameMetrics? Metrics,
    FrameSeekMode? SeekMode,
    string? Error);

/// <summary>
/// One captured still image of a media file, stored in the indexed frame store of the data folder.
/// Paths are relative to the frame-store root.
/// </summary>
public sealed class FrameSample : Entity<FrameSampleId>
{
    private FrameSample(
        FrameSampleId id,
        FrameKind kind,
        int index,
        MediaFileId mediaFileId,
        int partNumber,
        TimeSpan timestamp,
        string imagePath,
        string? aiImagePath,
        string thumbnailPath,
        int width,
        int height,
        FrameMetrics metrics,
        TonemapMethod tonemapMethod,
        DateTime capturedAtUtc)
        : base(id)
    {
        Kind = kind;
        Index = index;
        MediaFileId = mediaFileId;
        PartNumber = partNumber;
        Timestamp = timestamp;
        ImagePath = imagePath;
        AiImagePath = aiImagePath;
        ThumbnailPath = thumbnailPath;
        Width = width;
        Height = height;
        Metrics = metrics;
        TonemapMethod = tonemapMethod;
        CapturedAtUtc = capturedAtUtc;
    }

    /// <summary>Constructor used only by the persistence layer.</summary>
    private FrameSample()
    {
        ImagePath = string.Empty;
        ThumbnailPath = string.Empty;
        Metrics = new FrameMetrics(0, 0, 0, 0, 0, 0);
    }

    /// <summary>Gets whether this is a sampled frame or a native-detail crop.</summary>
    public FrameKind Kind { get; private set; }

    /// <summary>Gets the 1-based index of the frame within the analysis.</summary>
    public int Index { get; private set; }

    /// <summary>Gets the media file the frame was taken from.</summary>
    public MediaFileId MediaFileId { get; private set; }

    /// <summary>Gets the part number of that file.</summary>
    public int PartNumber { get; private set; }

    /// <summary>Gets the position of the frame within that file.</summary>
    public TimeSpan Timestamp { get; private set; }

    /// <summary>Gets the native-resolution JPEG path (relative to the frame store).</summary>
    public string ImagePath { get; private set; }

    /// <summary>Gets the downscaled JPEG sent to the AI, or <see langword="null"/> when the native image is small enough.</summary>
    public string? AiImagePath { get; private set; }

    /// <summary>Gets the thumbnail path (relative to the frame store).</summary>
    public string ThumbnailPath { get; private set; }

    /// <summary>Gets the width of the native image in pixels.</summary>
    public int Width { get; private set; }

    /// <summary>Gets the height of the native image in pixels.</summary>
    public int Height { get; private set; }

    /// <summary>Gets the local picture metrics.</summary>
    public FrameMetrics Metrics { get; private set; }

    /// <summary>Gets how FFmpeg reached the position (hybrid = the file's keyframe index is unreliable).</summary>
    public FrameSeekMode SeekMode { get; private set; }

    /// <summary>Gets how an HDR source was converted to SDR.</summary>
    public TonemapMethod TonemapMethod { get; private set; }

    /// <summary>Gets when the frame was captured (UTC).</summary>
    public DateTime CapturedAtUtc { get; private set; }

    /// <summary>Gets the path of the image that should be sent to the AI.</summary>
    public string ImageForAi => AiImagePath ?? ImagePath;

    /// <summary>Creates a frame sample.</summary>
    /// <param name="kind">Sampled frame or native crop.</param>
    /// <param name="index">1-based index.</param>
    /// <param name="mediaFileId">Source file.</param>
    /// <param name="partNumber">Part number of the source file.</param>
    /// <param name="timestamp">Position within the source file.</param>
    /// <param name="imagePath">Native image path (relative to the frame store).</param>
    /// <param name="aiImagePath">Downscaled image path for the AI, if one was created.</param>
    /// <param name="thumbnailPath">Thumbnail path.</param>
    /// <param name="width">Native width.</param>
    /// <param name="height">Native height.</param>
    /// <param name="metrics">Local metrics.</param>
    /// <param name="tonemapMethod">HDR conversion used.</param>
    /// <param name="capturedAtUtc">Capture time (UTC).</param>
    /// <param name="seekMode">How FFmpeg reached the position.</param>
    /// <returns>The frame sample.</returns>
    public static FrameSample Create(
        FrameKind kind,
        int index,
        MediaFileId mediaFileId,
        int partNumber,
        TimeSpan timestamp,
        string imagePath,
        string? aiImagePath,
        string thumbnailPath,
        int width,
        int height,
        FrameMetrics metrics,
        TonemapMethod tonemapMethod,
        DateTime capturedAtUtc,
        FrameSeekMode seekMode = FrameSeekMode.Fast)
    {
        if (timestamp < TimeSpan.Zero)
        {
            throw new DomainException("Frame timestamp must not be negative.");
        }

        var frame = new FrameSample(
            FrameSampleId.New(),
            kind,
            Guard.InRange(index, 1, 99, nameof(index)),
            mediaFileId,
            Guard.InRange(partNumber, 1, 99, nameof(partNumber)),
            timestamp,
            Guard.NotBlank(imagePath, nameof(imagePath)),
            string.IsNullOrWhiteSpace(aiImagePath) ? null : aiImagePath,
            Guard.NotBlank(thumbnailPath, nameof(thumbnailPath)),
            Guard.InRange(width, 1, 20000, nameof(width)),
            Guard.InRange(height, 1, 20000, nameof(height)),
            metrics ?? throw new ArgumentNullException(nameof(metrics)),
            tonemapMethod,
            Guard.Utc(capturedAtUtc, nameof(capturedAtUtc)));
        frame.SeekMode = seekMode;
        return frame;
    }
}
