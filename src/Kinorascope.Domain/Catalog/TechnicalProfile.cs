namespace Kinorascope.Domain.Catalog;

/// <summary>
/// Technical metadata of one media file as reported by FFprobe.
/// </summary>
/// <param name="Container">Container format name, e.g. <c>matroska,webm</c> or <c>avi</c>.</param>
/// <param name="Duration">Playback duration.</param>
/// <param name="OverallBitrate">Overall bitrate in bits per second, when known.</param>
/// <param name="Video">The primary video stream.</param>
/// <param name="AudioStreams">All audio streams.</param>
/// <param name="SubtitleStreamCount">Number of embedded subtitle streams.</param>
public sealed record TechnicalProfile(
    string Container,
    TimeSpan Duration,
    long? OverallBitrate,
    VideoStreamInfo Video,
    IReadOnlyList<AudioStreamInfo> AudioStreams,
    int SubtitleStreamCount)
{
    /// <summary>Gets the resolution class of the video stream.</summary>
    public ResolutionClass ResolutionClass => ResolutionClassifier.Classify(Video.Width, Video.Height);

    /// <summary>
    /// Gets the bits per pixel per frame (video bitrate, or overall bitrate when unknown, divided by
    /// width × height × fps) — a classic encode-quality indicator. <see langword="null"/> when it cannot be computed.
    /// </summary>
    public double? BitsPerPixel
    {
        get
        {
            var bitrate = Video.Bitrate ?? OverallBitrate;
            var pixelsPerSecond = (double)Video.Width * Video.Height * Video.FrameRate;
            return bitrate is > 0 && pixelsPerSecond > 0 ? bitrate.Value / pixelsPerSecond : null;
        }
    }

    /// <summary>Gets the video format label used by the catalogue badge, e.g. <c>2160p HDR10</c>, <c>2160p DV P7</c>, <c>288p</c>.</summary>
    public string FormatLabel => Video.FormatLabel;
}

/// <summary>Primary video stream of a file.</summary>
/// <param name="Codec">Codec name, e.g. <c>hevc</c>, <c>mpeg4</c>, <c>av1</c>.</param>
/// <param name="Profile">Codec profile, e.g. <c>Main 10</c>.</param>
/// <param name="Width">Coded width in pixels.</param>
/// <param name="Height">Coded height in pixels.</param>
/// <param name="FrameRate">Average frame rate.</param>
/// <param name="BitDepth">Bit depth (8, 10, 12).</param>
/// <param name="PixelFormat">Pixel format, e.g. <c>yuv420p10le</c>.</param>
/// <param name="ColorPrimaries">Colour primaries, e.g. <c>bt2020</c>.</param>
/// <param name="ColorTransfer">Transfer characteristics, e.g. <c>smpte2084</c>.</param>
/// <param name="HdrFormat">Dynamic-range format.</param>
/// <param name="DolbyVisionProfile">Dolby Vision profile, when present.</param>
/// <param name="DolbyVisionBaseLayerCompatibilityId">Dolby Vision base-layer compatibility id (0 = none, i.e. profile 5).</param>
/// <param name="DisplayAspectRatio">Display aspect ratio, e.g. <c>16:9</c>.</param>
/// <param name="FieldOrder">Field order (<c>progressive</c>, <c>tt</c>, …), when reported.</param>
/// <param name="Bitrate">Video stream bitrate in bits per second, when known.</param>
public sealed record VideoStreamInfo(
    string Codec,
    string? Profile,
    int Width,
    int Height,
    double FrameRate,
    int BitDepth,
    string? PixelFormat,
    string? ColorPrimaries,
    string? ColorTransfer,
    HdrFormat HdrFormat,
    int? DolbyVisionProfile,
    int? DolbyVisionBaseLayerCompatibilityId,
    string? DisplayAspectRatio,
    string? FieldOrder,
    long? Bitrate)
{
    /// <summary>Gets a value indicating whether the stream uses a high dynamic range format.</summary>
    public bool IsHdr => HdrFormat != HdrFormat.Sdr;

    /// <summary>Gets a value indicating whether the stream is interlaced (when reported).</summary>
    public bool IsInterlaced => FieldOrder is { } order &&
                                !order.Equals("progressive", StringComparison.OrdinalIgnoreCase) &&
                                !order.Equals("unknown", StringComparison.OrdinalIgnoreCase);

    /// <summary>Gets the badge label, e.g. <c>2160p HDR10</c>.</summary>
    public string FormatLabel
    {
        get
        {
            var lines = ResolutionClassifier.NominalLines(Width, Height);
            var hdr = HdrFormat switch
            {
                HdrFormat.Hdr10 => " HDR10",
                HdrFormat.Hdr10Plus => " HDR10+",
                HdrFormat.Hlg => " HLG",
                HdrFormat.DolbyVision => DolbyVisionProfile is { } profile ? $" DV P{profile}" : " DV",
                _ => string.Empty,
            };
            return $"{lines}p{hdr}";
        }
    }
}

/// <summary>One audio stream of a file.</summary>
/// <param name="Codec">Codec name, e.g. <c>ac3</c>, <c>mp3</c>.</param>
/// <param name="Channels">Number of channels.</param>
/// <param name="Language">Language tag, when present.</param>
public sealed record AudioStreamInfo(string Codec, int Channels, string? Language);
