using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Infrastructure.Media.Transcoding;

/// <summary>
/// Reads what FFprobe does not show of a GoPro clip, straight from the MP4's <c>moov</c> box (read only — Rule #1; a few
/// hundred kilobytes, no decoding): the camera and its settings from the user data's GPMF (<c>udta/GPMF</c> — model, firmware, lens,
/// HyperSmooth, Protune, bit rate, time zone; serial numbers are not read) and the first GPS time in the telemetry track's samples (GPMF
/// <c>GPSU</c>, or <c>GPS9</c> on HERO11 and later), less the sample's place in the clip — the start of the recording by the satellites.
/// </summary>
internal static class GoProMetadataReader
{
    /// <summary>The most telemetry samples searched for a GPS time (one per second — the first ten minutes).</summary>
    internal const int MaximumSamples = 600;

    private const int MaximumPayload = 1 << 20;

    /// <summary>Adds the camera, its time zone and the GPS time to a recording found by FFprobe.</summary>
    /// <param name="path">The clip.</param>
    /// <param name="recording">The recording from FFprobe (tracks, camera clock, timecode).</param>
    /// <returns>The recording with what the file tells.</returns>
    /// <exception cref="IOException">The file could not be read.</exception>
    /// <exception cref="InvalidDataException">The MP4 structure is broken.</exception>
    public static GoProRecording Read(string path, GoProRecording recording)
    {
        ArgumentNullException.ThrowIfNull(recording);
        using var stream = File.OpenRead(path);
        var moov = Boxes(stream, 0, stream.Length).FirstOrDefault(box => box.Type == "moov");
        if (moov is null)
        {
            return recording;
        }

        var children = Boxes(stream, moov.Body, moov.End);
        var userData = children.FirstOrDefault(box => box.Type == "udta") is { } udta
            ? Boxes(stream, udta.Body, udta.End).FirstOrDefault(box => box.Type == "GPMF") is { } gpmf ? ReadBody(stream, gpmf) : null
            : null;
        var settings = userData is null ? null : Settings(userData);
        var camera = settings is null ? recording.Camera : Camera(settings, recording.Camera?.Firmware);
        int? zone = settings is not null && settings.TryGetValue("TZON", out var tz) && tz is short minutes ? minutes : recording.TimeZoneMinutes;
        var gps = children.Where(box => box.Type == "trak").Select(trak => TelemetrySamples(stream, trak)).FirstOrDefault(samples => samples is not null) is { } samples
            ? FirstGpsStart(stream, samples)
            : null;
        return recording with { Camera = camera, TimeZoneMinutes = zone, GpsTimeUtc = gps ?? recording.GpsTimeUtc };
    }

    /// <summary>Returns the leaf items of a GPMF payload (nested containers walked), in order.</summary>
    /// <param name="data">The payload.</param>
    /// <returns>Key, type, structure size, repeat and data of each item.</returns>
    internal static List<GpmfItem> Items(ReadOnlySpan<byte> data)
    {
        var items = new List<GpmfItem>();
        Walk(data, items);
        return items;
    }

    /// <summary>Reads the camera settings of a user-data GPMF payload (first value of each key; strings, 16-bit and 32-bit numbers).</summary>
    /// <param name="data">The payload.</param>
    /// <returns>Key → string or number.</returns>
    internal static Dictionary<string, object> Settings(ReadOnlySpan<byte> data)
    {
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var item in Items(data))
        {
            if (values.ContainsKey(item.Key))
            {
                continue;
            }

            switch (item.Type)
            {
                case 'c':
                    values[item.Key] = Encoding.Latin1.GetString(item.Data).TrimEnd('\0').Trim();
                    break;
                case 's' when item.Data.Length >= 2:
                    values[item.Key] = BinaryPrimitives.ReadInt16BigEndian(item.Data);
                    break;
                case 'L' when item.Data.Length >= 4:
                    values[item.Key] = BinaryPrimitives.ReadUInt32BigEndian(item.Data);
                    break;
            }
        }

        return values;
    }

    /// <summary>Returns the GPS time of a telemetry sample: <c>GPSU</c> (UTC text), otherwise the first <c>GPS9</c> record.</summary>
    /// <param name="payload">The sample.</param>
    /// <returns>The time, or <see langword="null"/> without GPS.</returns>
    internal static DateTime? GpsTime(ReadOnlySpan<byte> payload)
    {
        DateTime? gps9 = null;
        foreach (var item in Items(payload))
        {
            if (item.Key == "GPSU" && item.Data.Length >= 16 &&
                DateTime.TryParseExact(Encoding.Latin1.GetString(item.Data, 0, 16), "yyMMddHHmmss.fff", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc))
            {
                return utc;
            }

            // GPS9 (lllllllSS): latitude, longitude, altitude, 2D and 3D speed, days since 2000, milliseconds since midnight, DOP, fix.
            if (item.Key == "GPS9" && gps9 is null && item.Data.Length >= 28)
            {
                var days = BinaryPrimitives.ReadInt32BigEndian(item.Data.AsSpan(20));
                var milliseconds = BinaryPrimitives.ReadInt32BigEndian(item.Data.AsSpan(24));
                if (days is > 0 and < 40_000 && milliseconds is >= 0 and < 86_400_000)
                {
                    gps9 = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(days).AddMilliseconds(milliseconds);
                }
            }
        }

        return gps9;
    }

    private static GoProCamera Camera(Dictionary<string, object> settings, string? firmware)
    {
        string? Text(string key) => settings.TryGetValue(key, out var value) && value is string { Length: > 0 } text ? text : null;
        bool? YesNo(string key) => Text(key) switch { "Y" => true, "N" => false, _ => null };
        return new GoProCamera(
            Text("MINF"),
            Text("FMWR") ?? firmware,
            Text("VFOV") is { } lens ? GoProPolicy.LensName(lens) : null,
            YesNo("EISE"),
            YesNo("PRTN"),
            Text("PTCL"),
            Text("PTSH"),
            Text("PTWB"),
            Text("BITR"));
    }

    private static void Walk(ReadOnlySpan<byte> data, List<GpmfItem> items)
    {
        var position = 0;
        while (position + 8 <= data.Length)
        {
            var key = Encoding.ASCII.GetString(data.Slice(position, 4));
            if (key == "\0\0\0\0")
            {
                return;
            }

            var type = (char)data[position + 4];
            var size = data[position + 5];
            var repeat = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(position + 6, 2));
            var length = size * repeat;
            var body = position + 8;
            if (body + length > data.Length)
            {
                return;
            }

            if (type == '\0')
            {
                Walk(data.Slice(body, length), items);
            }
            else
            {
                items.Add(new GpmfItem(key, type, size, repeat, data.Slice(body, length).ToArray()));
            }

            position = body + ((length + 3) & ~3);
        }
    }

    /// <summary>The first samples of a <c>gpmd</c> track: file offset, size and time in seconds from the clip's start.</summary>
    private static List<(long Offset, int Size, double Seconds)>? TelemetrySamples(Stream stream, Box trak)
    {
        var mdia = Boxes(stream, trak.Body, trak.End).FirstOrDefault(box => box.Type == "mdia");
        if (mdia is null)
        {
            return null;
        }

        var mdiaChildren = Boxes(stream, mdia.Body, mdia.End);
        var stbl = mdiaChildren.FirstOrDefault(box => box.Type == "minf") is { } minf
            ? Boxes(stream, minf.Body, minf.End).FirstOrDefault(box => box.Type == "stbl")
            : null;
        var mdhd = mdiaChildren.FirstOrDefault(box => box.Type == "mdhd");
        if (stbl is null || mdhd is null)
        {
            return null;
        }

        var tables = Boxes(stream, stbl.Body, stbl.End).GroupBy(box => box.Type, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        if (!tables.TryGetValue("stsd", out var stsd) || ReadBody(stream, stsd) is not { Length: >= 16 } description ||
            Encoding.ASCII.GetString(description, 12, 4) != "gpmd")
        {
            return null;
        }

        var header = ReadBody(stream, mdhd);
        var timescale = header[0] == 1 ? BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(20)) : BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(12));
        if (timescale == 0 || !tables.TryGetValue("stsz", out var stsz) || !tables.TryGetValue("stsc", out var stsc) || !tables.TryGetValue("stts", out var stts))
        {
            return null;
        }

        var sizesBox = ReadBody(stream, stsz);
        var fixedSize = BinaryPrimitives.ReadUInt32BigEndian(sizesBox.AsSpan(4));
        var count = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(sizesBox.AsSpan(8)), MaximumSamples);
        var sizes = Enumerable.Range(0, count).Select(i => (int)(fixedSize != 0 ? fixedSize : BinaryPrimitives.ReadUInt32BigEndian(sizesBox.AsSpan(12 + (4 * i))))).ToList();

        var offsets = new List<long>();
        if (tables.TryGetValue("stco", out var stco))
        {
            var body = ReadBody(stream, stco);
            offsets.AddRange(Enumerable.Range(0, (int)BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(4))).Select(i => (long)BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(8 + (4 * i)))));
        }
        else if (tables.TryGetValue("co64", out var co64))
        {
            var body = ReadBody(stream, co64);
            offsets.AddRange(Enumerable.Range(0, (int)BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(4))).Select(i => (long)BinaryPrimitives.ReadUInt64BigEndian(body.AsSpan(8 + (8 * i)))));
        }

        var chunks = ReadBody(stream, stsc);
        var runs = Enumerable.Range(0, (int)BinaryPrimitives.ReadUInt32BigEndian(chunks.AsSpan(4)))
            .Select(i => (First: (int)BinaryPrimitives.ReadUInt32BigEndian(chunks.AsSpan(8 + (12 * i))), Samples: (int)BinaryPrimitives.ReadUInt32BigEndian(chunks.AsSpan(12 + (12 * i)))))
            .ToList();
        var times = ReadBody(stream, stts);
        var deltas = Enumerable.Range(0, (int)BinaryPrimitives.ReadUInt32BigEndian(times.AsSpan(4)))
            .Select(i => (Count: BinaryPrimitives.ReadUInt32BigEndian(times.AsSpan(8 + (8 * i))), Delta: BinaryPrimitives.ReadUInt32BigEndian(times.AsSpan(12 + (8 * i)))))
            .ToList();

        var samples = new List<(long Offset, int Size, double Seconds)>();
        var sample = 0;
        long ticks = 0;
        var delta = 0;
        uint usedOfDelta = 0;
        for (var chunk = 1; chunk <= offsets.Count && sample < count; chunk++)
        {
            var perChunk = runs.LastOrDefault(run => run.First <= chunk).Samples;
            var offset = offsets[chunk - 1];
            for (var i = 0; i < perChunk && sample < count; i++, sample++)
            {
                samples.Add((offset, sizes[sample], (double)ticks / timescale));
                offset += sizes[sample];
                if (delta < deltas.Count)
                {
                    ticks += deltas[delta].Delta;
                    if (++usedOfDelta >= deltas[delta].Count)
                    {
                        delta++;
                        usedOfDelta = 0;
                    }
                }
            }
        }

        return samples;
    }

    private static DateTime? FirstGpsStart(Stream stream, List<(long Offset, int Size, double Seconds)> samples)
    {
        var buffer = new byte[MaximumPayload];
        foreach (var (offset, size, seconds) in samples)
        {
            if (size <= 0 || size > MaximumPayload || offset + size > stream.Length)
            {
                continue;
            }

            stream.Position = offset;
            stream.ReadExactly(buffer, 0, size);
            if (GpsTime(buffer.AsSpan(0, size)) is { } gps && !GoProPolicy.IsReceiverStart(gps))
            {
                return gps.AddSeconds(-seconds);
            }
        }

        return null;
    }

    private static byte[] ReadBody(Stream stream, Box box)
    {
        var length = box.End - box.Body;
        if (length is < 0 or > MaximumPayload)
        {
            throw new InvalidDataException($"The MP4 box {box.Type} is {length} bytes long.");
        }

        var data = new byte[length];
        stream.Position = box.Body;
        stream.ReadExactly(data);
        return data;
    }

    private static List<Box> Boxes(Stream stream, long start, long end)
    {
        var boxes = new List<Box>();
        var header = new byte[16];
        var position = start;
        while (position + 8 <= end)
        {
            stream.Position = position;
            stream.ReadExactly(header, 0, 8);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var type = Encoding.Latin1.GetString(header, 4, 4);
            var headerLength = 8;
            if (size == 1)
            {
                stream.ReadExactly(header, 8, 8);
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8));
                headerLength = 16;
            }
            else if (size == 0)
            {
                size = end - position;
            }

            if (size < headerLength || position + size > end)
            {
                break;
            }

            boxes.Add(new Box(type, position + headerLength, position + size));
            position += size;
        }

        return boxes;
    }

    /// <summary>An MP4 box: its type, where its body starts and where it ends.</summary>
    private sealed record Box(string Type, long Body, long End);
}

/// <summary>One GPMF item (key-length-value).</summary>
/// <param name="Key">Four-character key, e.g. <c>GPSU</c>.</param>
/// <param name="Type">Type character (<c>c</c> text, <c>s</c> int16, <c>L</c> uint32, <c>U</c> UTC time …).</param>
/// <param name="StructSize">Size of one value.</param>
/// <param name="Repeat">Number of values.</param>
/// <param name="Data">The values.</param>
internal sealed record GpmfItem(string Key, char Type, int StructSize, int Repeat, byte[] Data);
