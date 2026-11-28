using System.Globalization;
using System.Text.Json;
using Kinorascope.Domain.Catalog;

namespace Kinorascope.Infrastructure.Media.Probing;

/// <summary>
/// Converts <c>ffprobe -show_format -show_streams</c> JSON into a <see cref="TechnicalProfile"/>.
/// HDR detection: Dolby Vision from the <c>DOVI configuration record</c> stream side data, PQ (<c>smpte2084</c>) → HDR10 or
/// HDR10+ (when the first frame carries SMPTE 2094-40 dynamic metadata), <c>arib-std-b67</c> → HLG.
/// </summary>
internal static class FfprobeJsonParser
{
    /// <summary>Returns whether the video stream uses the PQ transfer (then the first frame is inspected for HDR10+).</summary>
    /// <param name="formatAndStreamsJson">FFprobe JSON.</param>
    /// <returns><see langword="true"/> for PQ streams.</returns>
    public static bool UsesPqTransfer(string formatAndStreamsJson)
    {
        using var document = JsonDocument.Parse(formatAndStreamsJson);
        return FindVideoStream(document.RootElement) is { } video &&
               string.Equals(GetString(video, "color_transfer"), "smpte2084", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Parses the profile.</summary>
    /// <param name="formatAndStreamsJson">FFprobe JSON with format and streams.</param>
    /// <param name="firstFrameJson">FFprobe JSON with the first frame's side data (optional).</param>
    /// <returns>The profile.</returns>
    /// <exception cref="FormatException">The JSON has no video stream or no usable data.</exception>
    public static TechnicalProfile Parse(string formatAndStreamsJson, string? firstFrameJson)
    {
        using var document = JsonDocument.Parse(formatAndStreamsJson);
        var root = document.RootElement;
        var format = root.TryGetProperty("format", out var f) ? f : default;
        var video = FindVideoStream(root) ?? throw new FormatException("No video stream found.");

        var streams = root.TryGetProperty("streams", out var s) ? s.EnumerateArray().ToList() : [];
        var audio = streams
            .Where(stream => GetString(stream, "codec_type") == "audio")
            .Select(stream => new AudioStreamInfo(
                GetString(stream, "codec_name") ?? "unknown",
                GetInt(stream, "channels") ?? 0,
                stream.TryGetProperty("tags", out var tags) ? GetString(tags, "language") : null))
            .ToList();
        var subtitleCount = streams.Count(stream => GetString(stream, "codec_type") == "subtitle");

        var duration = ParseDouble(GetString(format, "duration")) ?? ParseDouble(GetString(video, "duration")) ?? 0;
        var overallBitrate = ParseLong(GetString(format, "bit_rate"));
        var videoInfo = ParseVideo(video, firstFrameJson);

        return new TechnicalProfile(
            GetString(format, "format_name") ?? "unknown",
            TimeSpan.FromSeconds(duration),
            overallBitrate,
            videoInfo,
            audio,
            subtitleCount);
    }

    private static VideoStreamInfo ParseVideo(JsonElement video, string? firstFrameJson)
    {
        var pixelFormat = GetString(video, "pix_fmt");
        var transfer = GetString(video, "color_transfer");
        var (hdr, dvProfile, dvCompatibility) = DetectHdr(video, transfer, firstFrameJson);

        return new VideoStreamInfo(
            GetString(video, "codec_name") ?? "unknown",
            GetString(video, "profile"),
            GetInt(video, "width") ?? 0,
            GetInt(video, "height") ?? 0,
            ParseFrameRate(GetString(video, "avg_frame_rate")) ?? ParseFrameRate(GetString(video, "r_frame_rate")) ?? 0,
            BitDepth(pixelFormat, GetString(video, "bits_per_raw_sample")),
            pixelFormat,
            GetString(video, "color_primaries"),
            transfer,
            hdr,
            dvProfile,
            dvCompatibility,
            GetString(video, "display_aspect_ratio"),
            GetString(video, "field_order"),
            ParseLong(GetString(video, "bit_rate")) ?? StreamTagBitrate(video));
    }

    private static (HdrFormat Format, int? DvProfile, int? DvCompatibility) DetectHdr(JsonElement video, string? transfer, string? firstFrameJson)
    {
        if (video.TryGetProperty("side_data_list", out var sideData))
        {
            foreach (var entry in sideData.EnumerateArray())
            {
                if (string.Equals(GetString(entry, "side_data_type"), "DOVI configuration record", StringComparison.OrdinalIgnoreCase))
                {
                    return (HdrFormat.DolbyVision, GetInt(entry, "dv_profile"), GetInt(entry, "dv_bl_signal_compatibility_id"));
                }
            }
        }

        if (string.Equals(transfer, "smpte2084", StringComparison.OrdinalIgnoreCase))
        {
            return (HasDynamicHdr10PlusMetadata(firstFrameJson) ? HdrFormat.Hdr10Plus : HdrFormat.Hdr10, null, null);
        }

        return string.Equals(transfer, "arib-std-b67", StringComparison.OrdinalIgnoreCase)
            ? (HdrFormat.Hlg, null, null)
            : (HdrFormat.Sdr, null, null);
    }

    private static bool HasDynamicHdr10PlusMetadata(string? firstFrameJson)
    {
        if (string.IsNullOrWhiteSpace(firstFrameJson))
        {
            return false;
        }

        using var document = JsonDocument.Parse(firstFrameJson);
        if (!document.RootElement.TryGetProperty("frames", out var frames))
        {
            return false;
        }

        return frames.EnumerateArray()
            .Where(frame => frame.TryGetProperty("side_data_list", out _))
            .SelectMany(frame => frame.GetProperty("side_data_list").EnumerateArray())
            .Select(entry => GetString(entry, "side_data_type") ?? string.Empty)
            .Any(type => type.Contains("2094-40", StringComparison.OrdinalIgnoreCase) ||
                         type.Contains("HDR10+", StringComparison.OrdinalIgnoreCase));
    }

    private static JsonElement? FindVideoStream(JsonElement root)
    {
        if (!root.TryGetProperty("streams", out var streams))
        {
            return null;
        }

        // Skip attached pictures (cover art) that are reported as video streams.
        foreach (var stream in streams.EnumerateArray())
        {
            var isAttachedPicture = stream.TryGetProperty("disposition", out var disposition) &&
                                    GetInt(disposition, "attached_pic") == 1;
            if (GetString(stream, "codec_type") == "video" && !isAttachedPicture)
            {
                return stream;
            }
        }

        return null;
    }

    private static long? StreamTagBitrate(JsonElement video)
    {
        if (!video.TryGetProperty("tags", out var tags) || tags.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        // Matroska writes statistics tags such as "BPS" or "BPS-eng".
        foreach (var property in tags.EnumerateObject())
        {
            if (property.Name.Equals("BPS", StringComparison.OrdinalIgnoreCase) ||
                property.Name.StartsWith("BPS-", StringComparison.OrdinalIgnoreCase))
            {
                return ParseLong(property.Value.GetString());
            }
        }

        return null;
    }

    private static int BitDepth(string? pixelFormat, string? bitsPerRawSample)
    {
        if (pixelFormat is not null)
        {
            if (pixelFormat.Contains("12", StringComparison.Ordinal))
            {
                return 12;
            }

            if (pixelFormat.Contains("10", StringComparison.Ordinal))
            {
                return 10;
            }
        }

        return int.TryParse(bitsPerRawSample, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bits) && bits > 0 ? bits : 8;
    }

    private static double? ParseFrameRate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var parts = value.Split('/');
        if (parts.Length == 2 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var numerator) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var denominator) &&
            denominator > 0)
        {
            var rate = numerator / denominator;
            return rate > 0 ? Math.Round(rate, 3) : null;
        }

        return ParseDouble(value);
    }

    private static string? GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            }
            : null;

    private static int? GetInt(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.Number when value.TryGetInt32(out var number) => number,
                JsonValueKind.String when int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
                _ => null,
            }
            : null;

    private static double? ParseDouble(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static long? ParseLong(string? value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;
}
