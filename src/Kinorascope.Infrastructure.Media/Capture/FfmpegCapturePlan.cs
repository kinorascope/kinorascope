using System.Globalization;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;

namespace Kinorascope.Infrastructure.Media.Capture;

/// <summary>
/// Builds the FFmpeg arguments for one capture:
/// fast seek, <c>-an -sn -dn</c>, HDR → SDR tonemapping, anamorphic correction, metrics in the same pass,
/// native image + optional AI copy + thumbnail from one decode. Filter arguments never contain drive paths —
/// the metrics file is relative to the per-call working directory.
/// </summary>
internal static class FfmpegCapturePlan
{
    /// <summary>Name of the metrics file inside the per-call working directory.</summary>
    public const string MetricsFileName = "metrics.txt";

    /// <summary>How far before the timestamp a hybrid seek starts decoding (longer than a typical XviD/DivX keyframe interval).</summary>
    public static readonly TimeSpan HybridPreRoll = TimeSpan.FromSeconds(20);

    /// <summary>Longer pre-roll used when the 20 s hybrid frame still looks like a decode artefact (very long keyframe interval).</summary>
    public static readonly TimeSpan ExtendedHybridPreRoll = TimeSpan.FromSeconds(60);

    /// <summary>Returns whether FFmpeg reported a decode that started on a non-keyframe (broken keyframe index).</summary>
    /// <param name="standardError">FFmpeg's stderr.</param>
    /// <returns><see langword="true"/> when the frame must be re-captured with a hybrid seek.</returns>
    public static bool ReportsMissingKeyframe(string? standardError) =>
        standardError is not null && standardError.Contains("no keyframe", StringComparison.OrdinalIgnoreCase);

    /// <summary>The zscale + hable chain to BT.709 (measured on a 2160p HDR10 film: SATAVG 5.4 → 11.7).</summary>
    public const string ZscaleHableChain =
        "zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p";

    /// <summary>libplacebo chain for Dolby Vision profile 5 (needs a Vulkan device).</summary>
    public const string LibplaceboChain =
        "libplacebo=colorspace=bt709:color_primaries=bt709:color_trc=bt709:range=tv:tonemapping=auto:format=yuv420p";

    /// <summary>Decides how a stream must be tonemapped.</summary>
    /// <param name="video">The video stream.</param>
    /// <returns>The method.</returns>
    public static TonemapMethod ChooseTonemap(VideoStreamInfo video)
    {
        ArgumentNullException.ThrowIfNull(video);
        if (video.HdrFormat == HdrFormat.Sdr)
        {
            return TonemapMethod.None;
        }

        // Dolby Vision without a compatible base layer (profile 5) has IPTPQc2 colours only libplacebo understands.
        return video.HdrFormat == HdrFormat.DolbyVision && video.DolbyVisionBaseLayerCompatibilityId == 0
            ? TonemapMethod.Libplacebo
            : TonemapMethod.ZscaleHable;
    }

    /// <summary>Returns the display width (anamorphic sources are widened to their display aspect ratio).</summary>
    /// <param name="video">The video stream.</param>
    /// <returns>Display width in pixels (even).</returns>
    public static int DisplayWidth(VideoStreamInfo video)
    {
        ArgumentNullException.ThrowIfNull(video);
        if (video.DisplayAspectRatio is { } dar && dar.Split(':') is [var n, var d] &&
            double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out var numerator) &&
            double.TryParse(d, NumberStyles.Float, CultureInfo.InvariantCulture, out var denominator) &&
            numerator > 0 && denominator > 0)
        {
            var width = (int)Math.Round(video.Height * numerator / denominator / 2.0) * 2;
            if (width > 0 && Math.Abs(width - video.Width) > 2)
            {
                return width;
            }
        }

        return video.Width;
    }

    /// <summary>Builds the argument list.</summary>
    /// <param name="sourcePath">Absolute media path (read only).</param>
    /// <param name="timestamp">Seek position.</param>
    /// <param name="kind">Sampled frame or native crop.</param>
    /// <param name="video">Video stream information.</param>
    /// <param name="tonemap">Tonemapping method to apply.</param>
    /// <param name="imagePath">Absolute native image output.</param>
    /// <param name="aiImagePath">Absolute AI image output, or <see langword="null"/> when not needed.</param>
    /// <param name="thumbnailPath">Absolute thumbnail output.</param>
    /// <param name="aiMaxImageEdge">Long edge of the AI image.</param>
    /// <param name="thumbnailWidth">Thumbnail width.</param>
    /// <param name="cropSize">Native crop size.</param>
    /// <param name="seekMode">
    /// <see cref="FrameSeekMode.Fast"/>: input seek to the timestamp. <see cref="FrameSeekMode.Hybrid"/>: input seek
    /// <see cref="HybridPreRoll"/> earlier and a <c>trim</c> at the start of the filter graph, so the decoder starts from a real
    /// keyframe and the metrics see only the requested frame.
    /// </param>
    /// <param name="hybridPreRoll">Pre-roll of a hybrid seek (default <see cref="HybridPreRoll"/>).</param>
    /// <returns>The arguments.</returns>
    public static IReadOnlyList<string> BuildArguments(
        string sourcePath,
        TimeSpan timestamp,
        FrameKind kind,
        VideoStreamInfo video,
        TonemapMethod tonemap,
        string imagePath,
        string? aiImagePath,
        string thumbnailPath,
        int aiMaxImageEdge,
        int thumbnailWidth,
        int cropSize,
        FrameSeekMode seekMode = FrameSeekMode.Fast,
        TimeSpan? hybridPreRoll = null)
    {
        var chain = new List<string>();
        var preRoll = seekMode == FrameSeekMode.Hybrid ? Math.Min((hybridPreRoll ?? HybridPreRoll).TotalSeconds, timestamp.TotalSeconds) : 0;
        if (preRoll > 0)
        {
            chain.Add(string.Create(CultureInfo.InvariantCulture, $"trim=start={preRoll:0.###},setpts=PTS-STARTPTS"));
        }

        switch (tonemap)
        {
            case TonemapMethod.ZscaleHable:
            case TonemapMethod.Unavailable:
                chain.Add(ZscaleHableChain);
                break;
            case TonemapMethod.Libplacebo:
                chain.Add(LibplaceboChain);
                break;
        }

        var displayWidth = DisplayWidth(video);
        if (displayWidth != video.Width)
        {
            chain.Add(string.Create(CultureInfo.InvariantCulture, $"scale={displayWidth}:{video.Height},setsar=1"));
        }

        if (kind == FrameKind.NativeCrop)
        {
            var cropWidth = Math.Min(cropSize, displayWidth) / 2 * 2;
            var cropHeight = Math.Min(cropSize, video.Height) / 2 * 2;
            chain.Add(string.Create(CultureInfo.InvariantCulture,
                $"crop={cropWidth}:{cropHeight}:{(displayWidth - cropWidth) / 2}:{(video.Height - cropHeight) / 2}"));
        }

        chain.Add("signalstats");
        chain.Add("blurdetect=block_width=32:block_height=32");
        chain.Add("blockdetect");
        chain.Add($"metadata=mode=print:file={MetricsFileName}");

        var withAi = aiImagePath is not null && kind == FrameKind.Sampled;
        chain.Add(withAi ? "split=3[full][ai_in][thumb_in]" : "split=2[full][thumb_in]");

        var graph = "[0:v]" + string.Join(',', chain);
        if (withAi)
        {
            var aiScale = displayWidth >= video.Height
                ? string.Create(CultureInfo.InvariantCulture, $"scale={aiMaxImageEdge}:-2")
                : string.Create(CultureInfo.InvariantCulture, $"scale=-2:{aiMaxImageEdge}");
            graph += $";[ai_in]{aiScale}[ai]";
        }

        graph += string.Create(CultureInfo.InvariantCulture, $";[thumb_in]scale={thumbnailWidth}:-2[thumb]");

        var seconds = (timestamp.TotalSeconds - preRoll).ToString("0.###", CultureInfo.InvariantCulture);
        var arguments = new List<string> { "-v", "error", "-nostdin", "-y" };
        if (tonemap == TonemapMethod.Libplacebo)
        {
            arguments.AddRange(["-init_hw_device", "vulkan"]);
        }

        arguments.AddRange(["-ss", seconds, "-i", sourcePath, "-an", "-sn", "-dn", "-filter_complex", graph]);
        arguments.AddRange(["-map", "[full]", "-frames:v", "1", "-q:v", "2", imagePath]);
        if (withAi)
        {
            arguments.AddRange(["-map", "[ai]", "-frames:v", "1", "-q:v", "3", aiImagePath!]);
        }

        arguments.AddRange(["-map", "[thumb]", "-frames:v", "1", "-q:v", "5", thumbnailPath]);
        return arguments;
    }
}
