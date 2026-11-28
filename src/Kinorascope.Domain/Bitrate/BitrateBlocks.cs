using System.IO.Compression;

namespace Kinorascope.Domain.Bitrate;

/// <summary>
/// The stored form of a measurement (format 1): varints, Brotli-compressed — about 30 KB per hour of video kept per second, 0.25 MB per
/// hour kept per frame.
/// <list type="bullet">
/// <item>Video, per frame: version, detail, frame count, the start time (ms), then per frame the time step in ms (zig-zag) and
/// <c>size &lt;&lt; 1 | key</c>.</item>
/// <item>Video, per second: version, detail, second count, the start time (ms), then per second its bytes, frames and key frames.</item>
/// <item>Audio: version, track count, then per track its audio index, value count and one <see cref="LoudnessScale"/> byte per 0.1 s.</item>
/// </list>
/// Pure (in-memory only).
/// </summary>
public static class BitrateBlocks
{
    private const byte Version = 1;
    private const int Quality = 9;
    private const int Window = 22;

    /// <summary>Encodes the video of a measurement.</summary>
    /// <param name="frames">The measured frames.</param>
    /// <param name="duration">The file's length.</param>
    /// <param name="detail">How fine it is kept.</param>
    /// <returns>The block.</returns>
    public static byte[] EncodeVideo(MeasuredFrames frames, double duration, BitrateDetail detail)
    {
        ArgumentNullException.ThrowIfNull(frames);
        var writer = new VarintWriter();
        writer.Byte(Version);
        writer.Byte((byte)detail);
        if (detail == BitrateDetail.PerFrame)
        {
            writer.Unsigned((ulong)frames.Count);
            writer.Unsigned((ulong)Math.Max(0, Math.Round(frames.StartSeconds * 1000)));
            long previous = 0;
            for (var i = 0; i < frames.Count; i++)
            {
                var ms = (long)Math.Round(frames.Times[i] * 1000);
                writer.Signed(ms - previous);
                previous = ms;
                writer.Unsigned(((ulong)Math.Max(0, frames.Sizes[i]) << 1) | (frames.Keys[i] ? 1UL : 0UL));
            }
        }
        else
        {
            var series = BitrateSeries.FromFrames(frames, duration, keepFrames: false);
            writer.Unsigned((ulong)series.Seconds);
            writer.Unsigned((ulong)Math.Max(0, Math.Round(frames.StartSeconds * 1000)));
            for (var second = 0; second < series.Seconds; second++)
            {
                writer.Unsigned((ulong)series.SecondBytes[second]);
                writer.Unsigned((ulong)series.SecondFrames[second]);
                writer.Unsigned((ulong)series.SecondKeys[second]);
            }
        }

        return Compress(writer.ToArray());
    }

    /// <summary>Decodes a video block.</summary>
    /// <param name="block">The block.</param>
    /// <param name="duration">The file's length.</param>
    /// <param name="frameRate">The nominal frame rate.</param>
    /// <returns>The series.</returns>
    /// <exception cref="InvalidDataException">The block is not a known format.</exception>
    public static BitrateSeries DecodeVideo(byte[] block, double duration, double frameRate)
    {
        ArgumentNullException.ThrowIfNull(block);
        var reader = new VarintReader(Decompress(block));
        if (reader.Byte() != Version)
        {
            throw new InvalidDataException("Unknown bitrate block version.");
        }

        var detail = (BitrateDetail)reader.Byte();
        var count = (int)reader.Unsigned();
        var start = reader.Unsigned() / 1000.0;
        if (detail == BitrateDetail.PerFrame)
        {
            var times = new double[count];
            var sizes = new int[count];
            var keys = new bool[count];
            long ms = 0;
            for (var i = 0; i < count; i++)
            {
                ms += reader.Signed();
                times[i] = ms / 1000.0;
                var value = reader.Unsigned();
                sizes[i] = (int)(value >> 1);
                keys[i] = (value & 1) == 1;
            }

            return BitrateSeries.FromFrames(new MeasuredFrames(frameRate, start, times, sizes, keys), duration, keepFrames: true);
        }

        var bytes = new long[count];
        var frames = new int[count];
        var keyFrames = new int[count];
        for (var second = 0; second < count; second++)
        {
            bytes[second] = (long)reader.Unsigned();
            frames[second] = (int)reader.Unsigned();
            keyFrames[second] = (int)reader.Unsigned();
        }

        return new BitrateSeries(duration, frameRate, bytes, frames, keyFrames, null);
    }

    /// <summary>Encodes the loudness of the measured tracks.</summary>
    /// <param name="tracks">The tracks.</param>
    /// <returns>The block.</returns>
    public static byte[] EncodeAudio(IReadOnlyList<MeasuredLoudness> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        var writer = new VarintWriter();
        writer.Byte(Version);
        writer.Unsigned((ulong)tracks.Count);
        foreach (var track in tracks)
        {
            writer.Unsigned((ulong)track.AudioIndex);
            writer.Unsigned((ulong)track.Momentary.Count);
            foreach (var value in track.Momentary)
            {
                writer.Byte(value);
            }
        }

        return Compress(writer.ToArray());
    }

    /// <summary>Decodes an audio block.</summary>
    /// <param name="block">The block (empty: no track).</param>
    /// <returns>The tracks.</returns>
    /// <exception cref="InvalidDataException">The block is not a known format.</exception>
    public static IReadOnlyList<MeasuredLoudness> DecodeAudio(byte[] block)
    {
        ArgumentNullException.ThrowIfNull(block);
        if (block.Length == 0)
        {
            return [];
        }

        var reader = new VarintReader(Decompress(block));
        if (reader.Byte() != Version)
        {
            throw new InvalidDataException("Unknown loudness block version.");
        }

        var tracks = new List<MeasuredLoudness>();
        var count = (int)reader.Unsigned();
        for (var i = 0; i < count; i++)
        {
            var index = (int)reader.Unsigned();
            var values = new byte[(int)reader.Unsigned()];
            for (var j = 0; j < values.Length; j++)
            {
                values[j] = reader.Byte();
            }

            tracks.Add(new MeasuredLoudness(index, values));
        }

        return tracks;
    }

    private static byte[] Compress(byte[] raw)
    {
        var destination = new byte[BrotliEncoder.GetMaxCompressedLength(raw.Length)];
        if (!BrotliEncoder.TryCompress(raw, destination, out var written, Quality, Window))
        {
            throw new InvalidOperationException("Brotli could not compress the block.");
        }

        return destination[..written];
    }

    private static byte[] Decompress(byte[] block)
    {
        using var input = new MemoryStream(block, writable: false);
        using var brotli = new BrotliStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        brotli.CopyTo(output);
        return output.ToArray();
    }

    private sealed class VarintWriter
    {
        private byte[] _buffer = new byte[4096];
        private int _length;

        public void Byte(byte value)
        {
            if (_length == _buffer.Length)
            {
                Array.Resize(ref _buffer, _buffer.Length * 2);
            }

            _buffer[_length++] = value;
        }

        public void Unsigned(ulong value)
        {
            while (value >= 0x80)
            {
                Byte((byte)(value | 0x80));
                value >>= 7;
            }

            Byte((byte)value);
        }

        public void Signed(long value) => Unsigned((ulong)((value << 1) ^ (value >> 63)));

        public byte[] ToArray() => _buffer[.._length];
    }

    private sealed class VarintReader(byte[] buffer)
    {
        private int _position;

        public byte Byte() => _position < buffer.Length ? buffer[_position++] : throw new InvalidDataException("The block ends early.");

        public ulong Unsigned()
        {
            ulong value = 0;
            var shift = 0;
            while (true)
            {
                var next = Byte();
                value |= (ulong)(next & 0x7F) << shift;
                if ((next & 0x80) == 0)
                {
                    return value;
                }

                shift += 7;
                if (shift > 63)
                {
                    throw new InvalidDataException("A number in the block is too long.");
                }
            }
        }

        public long Signed()
        {
            var raw = Unsigned();
            return (long)(raw >> 1) ^ -(long)(raw & 1);
        }
    }
}
