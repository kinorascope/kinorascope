using System.Buffers.Binary;
using Kinorascope.Domain.Health;

namespace Kinorascope.Infrastructure.Media.Health;

/// <summary>
/// Reads what a media file's own container structure says — the real container by its
/// first bytes; AVI: the index (<c>idx1</c> / OpenDML <c>indx</c>), <c>LIST movi</c> past the end (picture missing) or only the RIFF
/// size (index tail missing); Matroska: the Segment past the end, the Cues listed in the SeekHead; MP4: <c>moov</c>, a box past the
/// end, unknown data after the last box. Only a few small reads; the file is opened read-only.
/// </summary>
public static class ContainerStructureReader
{
    private const uint EbmlId = 0x1A45DFA3;
    private const uint SegmentId = 0x18538067;
    private const uint SeekHeadId = 0x114D9B74;
    private const uint SeekId = 0x4DBB;
    private const uint SeekIdId = 0x53AB;
    private const uint SeekPositionId = 0x53AC;
    private const uint CuesId = 0x1C53BB6B;

    /// <summary>Reads a file's structure.</summary>
    /// <param name="path">Absolute path (only read).</param>
    /// <returns>The facts.</returns>
    public static ContainerFacts Read(string path)
    {
        using var stream = File.OpenRead(path);
        return Read(stream);
    }

    /// <summary>Reads a stream's structure.</summary>
    /// <param name="stream">A seekable stream (only read).</param>
    /// <returns>The facts.</returns>
    public static ContainerFacts Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var head = ReadAt(stream, 0, 16);
        var kind = Sniff(head);
        return kind switch
        {
            ContainerKind.Avi => Avi(stream),
            ContainerKind.Matroska => Matroska(stream),
            ContainerKind.Mp4 => Mp4(stream),
            _ => new ContainerFacts(kind),
        };
    }

    /// <summary>Tells the container by its first bytes.</summary>
    /// <param name="head">The first 16 bytes (or fewer).</param>
    /// <returns>The container.</returns>
    public static ContainerKind Sniff(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8))
        {
            return head[8..12].SequenceEqual("AVI "u8) ? ContainerKind.Avi : head[8..12].SequenceEqual("CDXA"u8) ? ContainerKind.Cdxa : ContainerKind.Unknown;
        }

        if (head.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(head) == EbmlId)
        {
            return ContainerKind.Matroska;
        }

        if (head.Length >= 8 && (head[4..8].SequenceEqual("ftyp"u8) || head[4..8].SequenceEqual("moov"u8) || head[4..8].SequenceEqual("mdat"u8) || head[4..8].SequenceEqual("free"u8)))
        {
            return ContainerKind.Mp4;
        }

        if (head.Length >= 4 && head[..4].SequenceEqual("OggS"u8))
        {
            return ContainerKind.Ogg;
        }

        if (head.Length >= 4 && head[0] == 0 && head[1] == 0 && head[2] == 1 && head[3] is 0xBA or 0xB3)
        {
            return ContainerKind.MpegPs;
        }

        if (head.Length >= 1 && head[0] == 0x47)
        {
            return ContainerKind.MpegTs;
        }

        if (head.Length >= 4 && head[..4].SequenceEqual(new byte[] { 0x30, 0x26, 0xB2, 0x75 }))
        {
            return ContainerKind.Asf;
        }

        if (head.Length >= 3 && head[..3].SequenceEqual("FLV"u8))
        {
            return ContainerKind.Flv;
        }

        return head.Length > 0 && !head.ContainsAnyExcept((byte)0) ? ContainerKind.Zeros : ContainerKind.Unknown;
    }

    private static ContainerFacts Avi(Stream stream)
    {
        var size = stream.Length;
        var riff = BinaryPrimitives.ReadUInt32LittleEndian(ReadAt(stream, 4, 4));
        var declaredEnd = 8L + riff;
        long? moviEnd = null;
        bool hasIdx1 = false, hasIndx = false;
        var position = 12L;
        while (position + 8 <= Math.Min(size, declaredEnd))
        {
            var header = ReadAt(stream, position, 12);
            if (header.Length < 8)
            {
                break;
            }

            var id = header.AsSpan(0, 4);
            var chunk = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
            var data = position + 8;
            if (id.SequenceEqual("LIST"u8) && header.Length >= 12)
            {
                var form = header.AsSpan(8, 4);
                if (form.SequenceEqual("hdrl"u8))
                {
                    hasIndx = ReadAt(stream, data, (int)Math.Min(chunk, 65_536)).AsSpan().IndexOf("indx"u8) >= 0;
                }
                else if (form.SequenceEqual("movi"u8))
                {
                    moviEnd = data + chunk;
                }
            }
            else if (id.SequenceEqual("idx1"u8))
            {
                hasIdx1 = chunk > 0;
            }
            else if (!id.ContainsAnyExcept((byte)0))
            {
                break; // zeros after the picture: an unfinished download (the zero sampler measures it)
            }

            if (data + chunk > size)
            {
                break;
            }

            position = data + chunk + (chunk & 1);
        }

        var missingPicture = moviEnd is { } end && end > size ? end - size : 0;
        var missingIndex = missingPicture == 0 && declaredEnd > size ? declaredEnd - size : 0;
        return new ContainerFacts(ContainerKind.Avi, hasIdx1 || hasIndx, missingPicture, missingIndex);
    }

    private static ContainerFacts Matroska(Stream stream)
    {
        var size = stream.Length;
        var head = ReadAt(stream, 0, 4096);
        var position = 0;
        if (!TryElement(head, ref position, out var id, out var length, out _) || id != EbmlId)
        {
            return new ContainerFacts(ContainerKind.Matroska);
        }

        position += (int)length;
        if (!TryElement(head, ref position, out id, out var segmentSize, out var unknownSize) || id != SegmentId)
        {
            return new ContainerFacts(ContainerKind.Matroska);
        }

        var segmentStart = position;
        var segmentEnd = segmentStart + (long)Math.Min(segmentSize, long.MaxValue / 2);
        var missing = !unknownSize && segmentEnd > size ? segmentEnd - size : 0;
        bool? hasCues = null;
        var cuesPastEnd = false;
        if (TryElement(head, ref position, out id, out var seekHeadSize, out _) && id == SeekHeadId)
        {
            hasCues = false;
            var end = (int)Math.Min(position + (long)seekHeadSize, head.Length);
            while (position < end)
            {
                if (!TryElement(head, ref position, out var entryId, out var entrySize, out _))
                {
                    break;
                }

                var entryEnd = position + (int)entrySize;
                if (entryId == SeekId)
                {
                    uint target = 0;
                    long offset = -1;
                    var inner = position;
                    while (inner < entryEnd && inner < head.Length)
                    {
                        if (!TryElement(head, ref inner, out var fieldId, out var fieldSize, out _) || inner + (int)fieldSize > head.Length)
                        {
                            break;
                        }

                        var value = 0L;
                        foreach (var b in head.AsSpan(inner, (int)fieldSize))
                        {
                            value = (value << 8) | b;
                        }

                        if (fieldId == SeekIdId)
                        {
                            target = (uint)value;
                        }
                        else if (fieldId == SeekPositionId)
                        {
                            offset = value;
                        }

                        inner += (int)fieldSize;
                    }

                    if (target == CuesId)
                    {
                        hasCues = true;
                        cuesPastEnd = offset >= 0 && segmentStart + offset >= size;
                    }
                }

                position = entryEnd;
            }
        }

        // Only a little missing at the end (the Cues): the picture is complete — an episode that missed 126 KB.
        var pictureMissing = missing > 1_000_000 ? missing : 0;
        var indexMissing = missing is > 0 and <= 1_000_000 ? missing : 0;
        return new ContainerFacts(ContainerKind.Matroska, hasCues is null ? null : hasCues.Value && !cuesPastEnd, pictureMissing, indexMissing);
    }

    private static ContainerFacts Mp4(Stream stream)
    {
        var size = stream.Length;
        var position = 0L;
        var boxes = 0;
        bool sawMoov = false;
        while (position + 8 <= size && boxes++ < 256)
        {
            var header = ReadAt(stream, position, 16);
            var length = (long)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(0, 4));
            var type = header.AsSpan(4, 4);
            if (!IsBoxType(type))
            {
                return new ContainerFacts(ContainerKind.Mp4, sawMoov, TrailingBytes: size - position); // a real MP4: garbage after 'free'
            }

            if (length == 1 && header.Length >= 16)
            {
                length = (long)BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8, 8));
            }
            else if (length == 0)
            {
                length = size - position;
            }

            if (length < 8)
            {
                return new ContainerFacts(ContainerKind.Mp4, sawMoov, TrailingBytes: size - position);
            }

            sawMoov |= type.SequenceEqual("moov"u8);
            if (position + length > size)
            {
                var missing = position + length - size;
                return type.SequenceEqual("mdat"u8)
                    ? new ContainerFacts(ContainerKind.Mp4, sawMoov, MissingPictureBytes: missing)
                    : new ContainerFacts(ContainerKind.Mp4, sawMoov, MissingIndexBytes: missing);
            }

            position += length;
        }

        return new ContainerFacts(ContainerKind.Mp4, sawMoov);
    }

    private static bool IsBoxType(ReadOnlySpan<byte> type)
    {
        foreach (var b in type)
        {
            if (b is < 0x20 or > 0x7E)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Reads an EBML element header (ID with its marker, size without) at a position of the buffer.</summary>
    private static bool TryElement(byte[] data, ref int position, out uint id, out ulong size, out bool unknownSize)
    {
        id = 0;
        size = 0;
        unknownSize = false;
        if (!TryVint(data, ref position, keepMarker: true, out var idValue, out _) || !TryVint(data, ref position, keepMarker: false, out size, out unknownSize))
        {
            return false;
        }

        id = (uint)idValue;
        return true;
    }

    private static bool TryVint(byte[] data, ref int position, bool keepMarker, out ulong value, out bool allOnes)
    {
        value = 0;
        allOnes = false;
        if (position >= data.Length)
        {
            return false;
        }

        var first = data[position];
        var length = 1;
        var mask = 0x80;
        while (length <= 8 && (first & mask) == 0)
        {
            mask >>= 1;
            length++;
        }

        if (length > 8 || position + length > data.Length)
        {
            return false;
        }

        value = keepMarker ? first : (ulong)(first & (mask - 1));
        for (var i = 1; i < length; i++)
        {
            value = (value << 8) | data[position + i];
        }

        allOnes = !keepMarker && value == (1UL << (7 * length)) - 1;
        position += length;
        return true;
    }

    private static byte[] ReadAt(Stream stream, long offset, int count)
    {
        if (offset >= stream.Length || count <= 0)
        {
            return [];
        }

        stream.Position = offset;
        var buffer = new byte[(int)Math.Min(count, stream.Length - offset)];
        stream.ReadExactly(buffer);
        return buffer;
    }
}
