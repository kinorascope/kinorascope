using Kinorascope.Domain.Health;

namespace Kinorascope.Infrastructure.Media.Health;

/// <summary>
/// Finds zero-filled data — a download preallocated at its full size whose parts never arrived:
/// 64 blocks of 64 KiB at even positions plus the first and the last four (the unfinished tails sit at the very end). No block of 40
/// good files was zeros; ≈ 0.3–0.6 s per file on the user's HDDs. Only reads.
/// </summary>
public static class ZeroBlockSampler
{
    /// <summary>Size of one sampled block.</summary>
    public const int BlockSize = 65_536;

    /// <summary>Blocks at even positions.</summary>
    public const int EvenSamples = 64;

    /// <summary>Scans a file.</summary>
    /// <param name="path">Absolute path (only read).</param>
    /// <returns>The zero blocks found.</returns>
    public static ZeroScan Scan(string path)
    {
        using var stream = File.OpenRead(path);
        return Scan(stream);
    }

    /// <summary>Scans a stream.</summary>
    /// <param name="stream">A seekable stream (only read).</param>
    /// <returns>The zero blocks found.</returns>
    public static ZeroScan Scan(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var size = stream.Length;
        if (size == 0)
        {
            return new ZeroScan(0, 0, null, false);
        }

        var even = Enumerable.Range(0, EvenSamples).Select(i => size * i / EvenSamples).Distinct().ToList();
        var tail = Enumerable.Range(1, 4).Select(k => Math.Max(0, size - ((long)BlockSize * k))).Distinct().Where(position => !even.Contains(position)).ToList();
        var buffer = new byte[BlockSize];
        var zeros = 0;
        long? first = null;
        var startsWithZeros = false;
        foreach (var position in even)
        {
            if (IsZero(stream, position, size, buffer))
            {
                zeros++;
                first ??= position;
                startsWithZeros |= position == 0;
            }
        }

        var endsWithZeros = false;
        foreach (var position in tail.Order())
        {
            if (IsZero(stream, position, size, buffer))
            {
                endsWithZeros = true;
                first = first is { } known ? Math.Min(known, position) : position;
            }
        }

        return new ZeroScan(even.Count, zeros, first is { } at ? (double)at / size : null, startsWithZeros, endsWithZeros);
    }

    private static bool IsZero(Stream stream, long position, long size, byte[] buffer)
    {
        stream.Position = position;
        var read = stream.ReadAtLeast(buffer, (int)Math.Min(BlockSize, size - position), throwOnEndOfStream: false);
        return read > 0 && !buffer.AsSpan(0, read).ContainsAnyExcept((byte)0);
    }
}
