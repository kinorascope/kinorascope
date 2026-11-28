using System.Globalization;
using System.Text.Json;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Infrastructure.Media.Probing;

namespace Kinorascope.Infrastructure.Media.Transcoding;

/// <summary>
/// Converts <c>ffprobe -show_format -show_streams -show_chapters</c> JSON (plus the first frame's side data) into a
/// <see cref="TranscodeSource"/>: every audio / subtitle track with language, title, flags and size (Matroska statistics tags),
/// attachments, cover images, chapters, frame count and the HDR10 static metadata in x265 notation.
/// </summary>
internal static class TranscodeSourceParser
{
    /// <summary>Parses a source.</summary>
    /// <param name="path">Source path.</param>
    /// <param name="sizeBytes">File size.</param>
    /// <param name="json">FFprobe JSON with format, streams and chapters.</param>
    /// <param name="firstFrameJson">FFprobe JSON with the first video frame's side data, or <see langword="null"/>.</param>
    /// <returns>The source.</returns>
    /// <exception cref="FormatException">No video stream.</exception>
    public static TranscodeSource Parse(string path, long sizeBytes, string json, string? firstFrameJson)
    {
        var profile = FfprobeJsonParser.Parse(json, firstFrameJson);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var streams = root.TryGetProperty("streams", out var s) ? s.EnumerateArray().ToList() : [];

        var videoIndex = -1;
        long? frames = null;
        long? videoBytes = null;
        JsonElement videoStream = default;
        var tracks = new List<SourceTrack>();
        var attachments = 0;
        var covers = 0;
        int? telemetry = null;
        int? timecodeTrack = null;
        string? timecode = null;
        foreach (var stream in streams)
        {
            var type = Text(stream, "codec_type");
            var index = Int(stream, "index") ?? -1;
            var tags = stream.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Object ? t : default;
            var disposition = stream.TryGetProperty("disposition", out var d) ? d : default;
            timecode ??= TagText(tags, "timecode");
            switch (type)
            {
                // GoPro: the GPMF telemetry track and the timecode track — kept as an attachment of the encode.
                case "data" when Text(stream, "codec_tag_string") == "gpmd" && telemetry is null:
                    telemetry = index;
                    break;
                case "data" when Text(stream, "codec_tag_string") == "tmcd" && timecodeTrack is null:
                    timecodeTrack = index;
                    break;
                case "video" when Int(disposition, "attached_pic") == 1:
                    covers++;
                    break;
                case "video" when videoIndex < 0:
                    videoIndex = index;
                    videoStream = stream;
                    frames = Long(Text(stream, "nb_frames")) ?? Tag(tags, "NUMBER_OF_FRAMES");
                    videoBytes = Tag(tags, "NUMBER_OF_BYTES");
                    break;
                case "audio":
                case "subtitle":
                    tracks.Add(new SourceTrack(
                        index,
                        type == "audio" ? TrackKind.Audio : TrackKind.Subtitle,
                        Text(stream, "codec_name") ?? "unknown",
                        Text(stream, "profile"),
                        Int(stream, "channels") ?? 0,
                        Long(Text(stream, "bit_rate")) ?? Tag(tags, "BPS"),
                        TagText(tags, "language"),
                        TagText(tags, "title"),
                        Int(disposition, "default") == 1,
                        Int(disposition, "forced") == 1,
                        Tag(tags, "NUMBER_OF_BYTES"),
                        type == "audio" ? Int(stream, "sample_rate") : null,
                        type == "audio" ? BitDepth(stream) : null));
                    break;
                case "attachment":
                    attachments++;
                    break;
            }
        }

        if (videoIndex < 0)
        {
            throw new FormatException("No video stream found.");
        }

        var chapters = root.TryGetProperty("chapters", out var c) && c.ValueKind == JsonValueKind.Array ? c.GetArrayLength() : 0;
        var format = root.TryGetProperty("format", out var f) ? f : default;
        var formatTags = format.ValueKind == JsonValueKind.Object && format.TryGetProperty("tags", out var ft) && ft.ValueKind == JsonValueKind.Object ? ft : default;
        var goPro = telemetry is { } telemetryIndex
            ? new GoProRecording(telemetryIndex, timecodeTrack, CreationTime(TagText(formatTags, "creation_time")), timecode,
                Camera: TagText(formatTags, "firmware") is { } firmware ? new GoProCamera(null, firmware) : null, HiLights: ChapterStarts(root))
            : null;
        return new TranscodeSource(path, sizeBytes, profile.Duration, profile.Container, videoIndex, profile.Video, frames, videoBytes,
            Hdr10(firstFrameJson), tracks, attachments, covers, chapters, Timing(videoStream, format), goPro, Rotation(videoStream));
    }

    /// <summary>Reads the video's display rotation (the display matrix FFprobe reports among the stream's side data).</summary>
    /// <param name="video">The video stream.</param>
    /// <returns>The rotation in degrees, 0 when none.</returns>
    internal static int Rotation(JsonElement video)
    {
        if (video.ValueKind != JsonValueKind.Object || !video.TryGetProperty("side_data_list", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return 0;
        }

        return list.EnumerateArray().Select(entry => Rational(Text(entry, "rotation"))).OfType<double>().Select(degrees => (int)Math.Round(degrees)).FirstOrDefault();
    }

    /// <summary>
    /// Reads the chapter starts (a GoPro clip's HiLight marks — FFmpeg reads them as chapters from the camera's own box, each up to the next or
    /// the end; mkvmerge does not read them).
    /// </summary>
    /// <param name="root">The FFprobe JSON root.</param>
    /// <returns>The starts in order, or <see langword="null"/> without chapters.</returns>
    internal static IReadOnlyList<TimeSpan>? ChapterStarts(JsonElement root)
    {
        if (!root.TryGetProperty("chapters", out var chapters) || chapters.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var starts = chapters.EnumerateArray()
            .Select(chapter => Rational(Text(chapter, "start_time")))
            .OfType<double>()
            .Where(seconds => seconds >= 0)
            .Select(TimeSpan.FromSeconds)
            .Order()
            .ToList();
        return starts.Count > 0 ? starts : null;
    }

    /// <summary>Reads a container's creation time (<c>2026-03-16T12:51:44.000000Z</c>) as UTC.</summary>
    /// <param name="value">The tag's value.</param>
    /// <returns>The time, or <see langword="null"/>.</returns>
    internal static DateTime? CreationTime(string? value) =>
        DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var time) ? time : null;

    /// <summary>Reads the exact frame rate and the start times of the video (for encoding in parts).</summary>
    /// <param name="video">The video stream.</param>
    /// <param name="format">The format section.</param>
    /// <returns>The timing, or <see langword="null"/> when the frame rate is not reported.</returns>
    internal static VideoTiming? Timing(JsonElement video, JsonElement format)
    {
        if (Fraction(Text(video, "r_frame_rate")) is not { } rate)
        {
            return null;
        }

        // Constant frame rate: the average agrees with the real (base) rate within 0.1 % (VFR files differ much more).
        var average = Fraction(Text(video, "avg_frame_rate"));
        var real = (double)rate.Numerator / rate.Denominator;
        var isConstant = average is { } avg && Math.Abs(((double)avg.Numerator / avg.Denominator) - real) <= real * 0.001;
        var videoStart = Rational(Text(video, "start_time")) ?? 0;
        var fileStart = Rational(Text(format, "start_time")) ?? videoStart;
        return new VideoTiming(rate.Numerator, rate.Denominator, isConstant, videoStart, Math.Min(fileStart, videoStart));
    }

    private static (long Numerator, long Denominator)? Fraction(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var parts = value.Split('/');
        return parts.Length == 2 &&
               long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var numerator) &&
               long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var denominator) &&
               numerator > 0 && denominator > 0
            ? (numerator, denominator)
            : null;
    }

    /// <summary>Reads the mastering display and content light level of the first frame in x265 notation.</summary>
    /// <param name="firstFrameJson">FFprobe frame JSON.</param>
    /// <returns>The metadata, or <see langword="null"/> when the frame has none.</returns>
    internal static Hdr10Metadata? Hdr10(string? firstFrameJson)
    {
        if (string.IsNullOrWhiteSpace(firstFrameJson))
        {
            return null;
        }

        using var document = JsonDocument.Parse(firstFrameJson);
        if (!document.RootElement.TryGetProperty("frames", out var frames) || frames.GetArrayLength() == 0)
        {
            return null;
        }

        string? masterDisplay = null;
        string? maxCll = null;
        foreach (var frame in frames.EnumerateArray())
        {
            if (!frame.TryGetProperty("side_data_list", out var list))
            {
                continue;
            }

            foreach (var entry in list.EnumerateArray())
            {
                var type = Text(entry, "side_data_type") ?? string.Empty;
                if (type.Equals("Mastering display metadata", StringComparison.OrdinalIgnoreCase) && masterDisplay is null)
                {
                    masterDisplay = MasterDisplay(entry);
                }
                else if (type.Equals("Content light level metadata", StringComparison.OrdinalIgnoreCase) && maxCll is null &&
                         Int(entry, "max_content") is { } content && Int(entry, "max_average") is { } average)
                {
                    maxCll = string.Create(CultureInfo.InvariantCulture, $"{content},{average}");
                }
            }
        }

        return masterDisplay is null && maxCll is null ? null : new Hdr10Metadata(masterDisplay, maxCll);
    }

    private static string? MasterDisplay(JsonElement entry)
    {
        // Chromaticity in units of 0.00002, luminance in units of 0.0001 cd/m² (x265 --master-display).
        var values = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var name in new[] { "red_x", "red_y", "green_x", "green_y", "blue_x", "blue_y", "white_point_x", "white_point_y" })
        {
            if (Rational(Text(entry, name)) is not { } value)
            {
                return null;
            }

            values[name] = (long)Math.Round(value * 50000);
        }

        if (Rational(Text(entry, "max_luminance")) is not { } max || Rational(Text(entry, "min_luminance")) is not { } min)
        {
            return null;
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"G({values["green_x"]},{values["green_y"]})B({values["blue_x"]},{values["blue_y"]})R({values["red_x"]},{values["red_y"]})" +
            $"WP({values["white_point_x"]},{values["white_point_y"]})L({(long)Math.Round(max * 10000)},{(long)Math.Round(min * 10000)})");
    }

    private static double? Rational(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var parts = value.Split('/');
        if (parts.Length == 2 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var numerator) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var denominator) &&
            denominator != 0)
        {
            return numerator / denominator;
        }

        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var plain) ? plain : null;
    }

    /// <summary>Reads a Matroska statistics tag (<c>NAME</c> or <c>NAME-eng</c>) as a number.</summary>
    private static long? Tag(JsonElement tags, string name)
    {
        if (tags.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var property in tags.EnumerateObject())
        {
            if ((property.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || property.Name.StartsWith(name + "-", StringComparison.OrdinalIgnoreCase)) &&
                property.Value.ValueKind == JsonValueKind.String)
            {
                return Long(property.Value.GetString());
            }
        }

        return null;
    }

    private static string? TagText(JsonElement tags, string name)
    {
        if (tags.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var property in tags.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
            {
                return property.Value.GetString() is { Length: > 0 } text ? text : null;
            }
        }

        return null;
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            }
            : null;

    /// <summary>
    /// Bits per sample of an audio stream: FFprobe's <c>bits_per_raw_sample</c> (TrueHD, FLAC, DTS-HD MA), otherwise
    /// <c>bits_per_sample</c> (PCM); 0 (lossy formats) is none.
    /// </summary>
    private static int? BitDepth(JsonElement stream) =>
        Int(stream, "bits_per_raw_sample") is > 0 and var raw ? raw : Int(stream, "bits_per_sample") is > 0 and var plain ? plain : null;

    private static int? Int(JsonElement element, string name) =>
        Text(element, name) is { } text && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static long? Long(string? value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;
}
