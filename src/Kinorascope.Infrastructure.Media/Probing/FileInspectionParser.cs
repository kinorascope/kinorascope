using System.Globalization;
using System.Text.Json;
using Kinorascope.Application.Catalog;

namespace Kinorascope.Infrastructure.Media.Probing;

/// <summary>
/// Turns FFprobe's full report of a file (format, streams, chapters), the first video frame's side data (HDR metadata) and the encoder's
/// signature into the file's details: every field FFprobe reports, named, and every tag as written. Pure.
/// </summary>
public static class FileInspectionParser
{
    private static readonly HashSet<string> GeneralTagsTaken = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> StreamTagsTaken = new(StringComparer.OrdinalIgnoreCase) { "language", "title", "filename", "mimetype" };

    /// <summary>Builds the details.</summary>
    /// <param name="path">The file.</param>
    /// <param name="probeJson">FFprobe's <c>-show_format -show_streams -show_chapters</c> JSON.</param>
    /// <param name="frameJson">FFprobe's first video frame (<c>-show_frames</c>) JSON, or <see langword="null"/>.</param>
    /// <param name="head">The file's first bytes (the encoder's signature).</param>
    /// <returns>The details.</returns>
    public static FileInspection Parse(string path, string probeJson, string? frameJson, ReadOnlySpan<byte> head)
    {
        using var probe = JsonDocument.Parse(probeJson);
        var root = probe.RootElement;
        var sections = new List<FileDetailSection>();
        string? writingLibrary = null;

        if (root.TryGetProperty("format", out var format))
        {
            sections.Add(General(format));
        }

        var counts = new Dictionary<FileSectionKind, int>();
        var firstVideo = true;
        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var stream in streams.EnumerateArray())
            {
                var kind = (Text(stream, "codec_type"), Disposition(stream, "attached_pic")) switch
                {
                    ("video", false) => FileSectionKind.Video,
                    ("video", true) => FileSectionKind.Attachment,
                    ("audio", _) => FileSectionKind.Audio,
                    ("subtitle", _) => FileSectionKind.Subtitle,
                    ("attachment", _) => FileSectionKind.Attachment,
                    _ => FileSectionKind.Data,
                };
                counts[kind] = counts.GetValueOrDefault(kind) + 1;
                var lines = kind switch
                {
                    FileSectionKind.Video => Video(stream, firstVideo ? frameJson : null),
                    FileSectionKind.Audio => Audio(stream),
                    FileSectionKind.Subtitle => Subtitle(stream),
                    FileSectionKind.Attachment => Attachment(stream),
                    _ => Other(stream),
                };
                if (kind == FileSectionKind.Video && firstVideo)
                {
                    writingLibrary = Tag(stream, "ENCODER") ?? Tag(stream, "encoder");
                    firstVideo = false;
                }

                sections.Add(new FileDetailSection(kind, counts[kind], lines));
            }
        }

        if (root.TryGetProperty("chapters", out var chapters) && chapters.ValueKind == JsonValueKind.Array && chapters.GetArrayLength() > 0)
        {
            var lines = chapters.EnumerateArray()
                .Select(chapter => new FileDetailLine(FileFact.Chapter,
                    $"{Clock(Number(chapter, "start_time") ?? 0)}  {Tag(chapter, "title") ?? string.Empty}".TrimEnd()))
                .ToList();
            sections.Add(new FileDetailSection(FileSectionKind.Chapters, 0, lines));
        }

        var encoder = EncoderSignature.Read(head, writingLibrary);
        if (encoder.Count > 0)
        {
            // After the general part: where the encoder's settings are expected.
            sections.Insert(Math.Min(1, sections.Count), new FileDetailSection(FileSectionKind.Encoder, 0, encoder));
        }

        return new FileInspection(path, sections);
    }

    private static FileDetailSection General(JsonElement format)
    {
        var lines = new List<FileDetailLine>();
        Add(lines, FileFact.Format, Join(Text(format, "format_long_name"), Text(format, "format_name") is { } name ? $"({name})" : null));
        if (Long(format, "size") is { } size)
        {
            lines.Add(new FileDetailLine(FileFact.Size, string.Format(CultureInfo.CurrentCulture, "{0:N0} bytes · {1:0.00} GB", size, size / 1e9)));
        }

        if (Number(format, "duration") is { } duration)
        {
            lines.Add(new FileDetailLine(FileFact.Duration, Clock(duration)));
        }

        if (Long(format, "bit_rate") is { } bitrate)
        {
            lines.Add(new FileDetailLine(FileFact.Bitrate, Kbps(bitrate)));
        }

        AddTags(lines, format, GeneralTagsTaken);
        return new FileDetailSection(FileSectionKind.General, 0, lines);
    }

    private static List<FileDetailLine> Video(JsonElement stream, string? frameJson)
    {
        var lines = new List<FileDetailLine>();
        AddCodec(lines, stream);
        Add(lines, FileFact.Profile, Text(stream, "profile"));
        if (Long(stream, "level") is { } level && level > 0)
        {
            var codec = Text(stream, "codec_name");
            Add(lines, FileFact.Level, codec switch
            {
                "hevc" => string.Format(CultureInfo.InvariantCulture, "{0:0.#}", level / 30.0),
                "h264" => string.Format(CultureInfo.InvariantCulture, "{0:0.#}", level / 10.0),
                _ => level.ToString(CultureInfo.InvariantCulture),
            });
        }

        if (Long(stream, "width") is { } width && Long(stream, "height") is { } height)
        {
            var coded = Long(stream, "coded_width") is { } cw && Long(stream, "coded_height") is { } ch && (cw != width || ch != height)
                ? string.Create(CultureInfo.InvariantCulture, $" (coded {cw} × {ch})")
                : string.Empty;
            lines.Add(new FileDetailLine(FileFact.Resolution, string.Create(CultureInfo.InvariantCulture, $"{width} × {height}{coded}")));
        }

        Add(lines, FileFact.AspectRatio, Join(Text(stream, "display_aspect_ratio") is { } dar ? $"DAR {dar}" : null,
            Text(stream, "sample_aspect_ratio") is { } sar ? $"SAR {sar}" : null));
        var rate = Fraction(Text(stream, "r_frame_rate"));
        var average = Fraction(Text(stream, "avg_frame_rate"));
        if (rate is { } r && r > 0)
        {
            var text = string.Format(CultureInfo.CurrentCulture, "{0:0.###} fps ({1})", r, Text(stream, "r_frame_rate"));
            if (average is { } a && a > 0 && Math.Abs(a - r) > 0.001)
            {
                text += string.Format(CultureInfo.CurrentCulture, " · average {0:0.###} fps", a);
            }

            lines.Add(new FileDetailLine(FileFact.FrameRate, text));
        }

        Add(lines, FileFact.FrameCount, Text(stream, "nb_frames") ?? Tag(stream, "NUMBER_OF_FRAMES"));
        Add(lines, FileFact.BitDepth, Text(stream, "bits_per_raw_sample") is { } depth && depth != "0" ? $"{depth} bit" : null);
        Add(lines, FileFact.PixelFormat, Text(stream, "pix_fmt"));
        Add(lines, FileFact.Colour, Join(
            Text(stream, "color_range") is { } range ? $"range {range}" : null,
            Text(stream, "color_space") is { } space ? $"matrix {space}" : null,
            Text(stream, "color_primaries") is { } primaries ? $"primaries {primaries}" : null,
            Text(stream, "color_transfer") is { } transfer ? $"transfer {transfer}" : null));
        Add(lines, FileFact.ChromaLocation, Text(stream, "chroma_location"));
        Add(lines, FileFact.FieldOrder, Text(stream, "field_order"));
        AddDolbyVision(lines, stream);
        AddFrameSideData(lines, frameJson);
        AddStreamCommon(lines, stream);
        return lines;
    }

    private static List<FileDetailLine> Audio(JsonElement stream)
    {
        var lines = new List<FileDetailLine>();
        AddCodec(lines, stream);
        Add(lines, FileFact.Profile, Text(stream, "profile"));
        if (Long(stream, "channels") is { } channels)
        {
            lines.Add(new FileDetailLine(FileFact.Channels,
                Text(stream, "channel_layout") is { } layout ? string.Create(CultureInfo.InvariantCulture, $"{channels} ({layout})") : channels.ToString(CultureInfo.InvariantCulture)));
        }

        if (Long(stream, "sample_rate") is { } sampleRate)
        {
            lines.Add(new FileDetailLine(FileFact.SampleRate, string.Format(CultureInfo.CurrentCulture, "{0:N0} Hz", sampleRate)));
        }

        Add(lines, FileFact.BitDepth, Join(
            Text(stream, "bits_per_raw_sample") is { } raw && raw != "0" ? $"{raw} bit" : null,
            Text(stream, "sample_fmt") is { } sampleFormat ? $"({sampleFormat})" : null));
        if (Number(stream, "start_time") is { } start && Math.Abs(start) >= 0.0005)
        {
            lines.Add(new FileDetailLine(FileFact.Delay, string.Format(CultureInfo.CurrentCulture, "{0:N0} ms", start * 1000)));
        }

        AddStreamCommon(lines, stream);
        return lines;
    }

    private static List<FileDetailLine> Subtitle(JsonElement stream)
    {
        var lines = new List<FileDetailLine>();
        AddCodec(lines, stream);
        Add(lines, FileFact.FrameCount, Tag(stream, "NUMBER_OF_FRAMES"));
        AddStreamCommon(lines, stream);
        return lines;
    }

    private static List<FileDetailLine> Attachment(JsonElement stream)
    {
        var lines = new List<FileDetailLine>();
        AddCodec(lines, stream);
        Add(lines, FileFact.FileName, Tag(stream, "filename"));
        Add(lines, FileFact.MimeType, Tag(stream, "mimetype"));
        AddStreamCommon(lines, stream);
        return lines;
    }

    private static List<FileDetailLine> Other(JsonElement stream)
    {
        var lines = new List<FileDetailLine>();
        AddCodec(lines, stream);
        AddStreamCommon(lines, stream);
        return lines;
    }

    private static void AddCodec(List<FileDetailLine> lines, JsonElement stream) =>
        Add(lines, FileFact.Codec, Join(Text(stream, "codec_long_name"), Text(stream, "codec_name") is { } name ? $"({name})" : null,
            Text(stream, "codec_tag_string") is { } tag && !tag.StartsWith("[0]", StringComparison.Ordinal) ? $"· {tag}" : null));

    private static void AddStreamCommon(List<FileDetailLine> lines, JsonElement stream)
    {
        if (Long(stream, "bit_rate") is { } bitrate)
        {
            lines.Add(new FileDetailLine(FileFact.Bitrate, Kbps(bitrate)));
        }
        else if (Tag(stream, "BPS") is { } bps && long.TryParse(bps, NumberStyles.Integer, CultureInfo.InvariantCulture, out var statistic))
        {
            lines.Add(new FileDetailLine(FileFact.Bitrate, Kbps(statistic)));
        }

        if (Tag(stream, "NUMBER_OF_BYTES") is { } bytes && long.TryParse(bytes, NumberStyles.Integer, CultureInfo.InvariantCulture, out var size))
        {
            lines.Add(new FileDetailLine(FileFact.StreamSize, string.Format(CultureInfo.CurrentCulture, "{0:N0} bytes · {1:0.00} GB", size, size / 1e9)));
        }

        Add(lines, FileFact.Language, Tag(stream, "language"));
        Add(lines, FileFact.Title, Tag(stream, "title"));
        if (stream.TryGetProperty("disposition", out var disposition) && disposition.ValueKind == JsonValueKind.Object)
        {
            var set = disposition.EnumerateObject().Where(flag => flag.Value.ValueKind == JsonValueKind.Number && flag.Value.GetInt32() == 1)
                .Select(flag => flag.Name.Replace('_', ' ')).ToList();
            Add(lines, FileFact.Flags, set.Count == 0 ? null : string.Join(", ", set));
        }

        AddTags(lines, stream, StreamTagsTaken);
    }

    private static void AddDolbyVision(List<FileDetailLine> lines, JsonElement stream)
    {
        if (!stream.TryGetProperty("side_data_list", out var sideData) || sideData.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var data in sideData.EnumerateArray())
        {
            if (Text(data, "side_data_type") is { } type && type.Contains("DOVI", StringComparison.OrdinalIgnoreCase))
            {
                var layers = new[] { ("rpu_present_flag", "RPU"), ("el_present_flag", "EL"), ("bl_present_flag", "BL") }
                    .Where(layer => Long(data, layer.Item1) == 1).Select(layer => layer.Item2);
                lines.Add(new FileDetailLine(FileFact.DolbyVision, Join(
                    Long(data, "dv_profile") is { } profile ? $"profile {profile}" : null,
                    Long(data, "dv_level") is { } level ? $"level {level}" : null,
                    Long(data, "dv_bl_signal_compatibility_id") is { } compatibility ? $"BL compatibility {compatibility}" : null,
                    string.Join(" + ", layers)) ?? type));
            }
        }
    }

    private static void AddFrameSideData(List<FileDetailLine> lines, string? frameJson)
    {
        if (frameJson is null)
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(frameJson);
            if (!document.RootElement.TryGetProperty("frames", out var frames) || frames.ValueKind != JsonValueKind.Array || frames.GetArrayLength() == 0 ||
                !frames[0].TryGetProperty("side_data_list", out var sideData) || sideData.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var data in sideData.EnumerateArray())
            {
                var type = Text(data, "side_data_type") ?? string.Empty;
                if (type.StartsWith("Mastering display", StringComparison.OrdinalIgnoreCase))
                {
                    string Point(string x, string y) => string.Format(CultureInfo.InvariantCulture, "{0:0.0000},{1:0.0000}", Fraction(Text(data, x)) ?? 0, Fraction(Text(data, y)) ?? 0);
                    lines.Add(new FileDetailLine(FileFact.MasteringDisplay, string.Format(CultureInfo.CurrentCulture,
                        "R {0} · G {1} · B {2} · white {3} · {4:0.####}–{5:0.#} cd/m²",
                        Point("red_x", "red_y"), Point("green_x", "green_y"), Point("blue_x", "blue_y"), Point("white_point_x", "white_point_y"),
                        Fraction(Text(data, "min_luminance")) ?? 0, Fraction(Text(data, "max_luminance")) ?? 0)));
                }
                else if (type.StartsWith("Content light level", StringComparison.OrdinalIgnoreCase))
                {
                    lines.Add(new FileDetailLine(FileFact.ContentLightLevel, string.Format(CultureInfo.CurrentCulture,
                        "MaxCLL {0} · MaxFALL {1} cd/m²", Long(data, "max_content") ?? 0, Long(data, "max_average") ?? 0)));
                }
                else if (type.Contains("2094-40", StringComparison.OrdinalIgnoreCase) || type.Contains("HDR10+", StringComparison.OrdinalIgnoreCase))
                {
                    lines.Add(new FileDetailLine(FileFact.Hdr10Plus, type));
                }
                else if (type.Contains("Dolby Vision", StringComparison.OrdinalIgnoreCase) && !lines.Any(line => line.Fact == FileFact.DolbyVision))
                {
                    lines.Add(new FileDetailLine(FileFact.DolbyVision, type));
                }
            }
        }
        catch (JsonException)
        {
            // The first frame could not be read: the stream's own fields stay.
        }
    }

    private static void AddTags(List<FileDetailLine> lines, JsonElement element, HashSet<string> taken)
    {
        if (!element.TryGetProperty("tags", out var tags) || tags.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var tag in tags.EnumerateObject())
        {
            if (!taken.Contains(tag.Name) && tag.Value.ValueKind == JsonValueKind.String && tag.Value.GetString() is { Length: > 0 } value)
            {
                lines.Add(new FileDetailLine(FileFact.Tag, value, tag.Name));
            }
        }
    }

    private static void Add(List<FileDetailLine> lines, FileFact fact, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            lines.Add(new FileDetailLine(fact, value));
        }
    }

    private static string? Join(params string?[] parts)
    {
        var present = parts.Where(part => !string.IsNullOrWhiteSpace(part)).ToList();
        return present.Count == 0 ? null : string.Join(' ', present);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() is { Length: > 0 } text && text != "unknown" ? text : null,
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        } : null;

    private static string? Tag(JsonElement element, string name)
    {
        if (!element.TryGetProperty("tags", out var tags) || tags.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var tag in tags.EnumerateObject())
        {
            if (string.Equals(tag.Name, name, StringComparison.OrdinalIgnoreCase) && tag.Value.ValueKind == JsonValueKind.String)
            {
                return tag.Value.GetString() is { Length: > 0 } value ? value : null;
            }
        }

        return null;
    }

    private static bool Disposition(JsonElement stream, string name) =>
        stream.TryGetProperty("disposition", out var disposition) && disposition.TryGetProperty(name, out var flag) &&
        flag.ValueKind == JsonValueKind.Number && flag.GetInt32() == 1;

    private static long? Long(JsonElement element, string name) =>
        Text(element, name) is { } text && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static double? Number(JsonElement element, string name) =>
        Text(element, name) is { } text && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static double? Fraction(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var parts = text.Split('/');
        return parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var numerator) &&
               double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var denominator) && denominator != 0
            ? numerator / denominator
            : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var plain) ? plain : null;
    }

    private static string Kbps(long bitsPerSecond) => string.Format(CultureInfo.CurrentCulture, "{0:N0} kbit/s", bitsPerSecond / 1000.0);

    private static string Clock(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss\.fff" : @"m\:ss\.fff", CultureInfo.InvariantCulture);
    }
}
