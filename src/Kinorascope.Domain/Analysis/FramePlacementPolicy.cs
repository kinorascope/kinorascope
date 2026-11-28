using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Analysis;

/// <summary>Duration of one part of a media item.</summary>
/// <param name="FileId">The media file.</param>
/// <param name="PartNumber">Its part number.</param>
/// <param name="Duration">Its duration.</param>
public sealed record PartDuration(MediaFileId FileId, int PartNumber, TimeSpan Duration);

/// <summary>Where one frame is captured.</summary>
/// <param name="Index">1-based frame index.</param>
/// <param name="FileId">The media file.</param>
/// <param name="PartNumber">Its part number.</param>
/// <param name="Timestamp">Position within that file.</param>
public sealed record FramePlacement(int Index, MediaFileId FileId, int PartNumber, TimeSpan Timestamp);

/// <summary>
/// Stratified, reproducible random frame positions: the usable timeline (default 8 %–92 %,
/// multi-part items use the concatenated timeline) is split into N equal segments and one random position is drawn
/// per segment. The seed derives from the media item id and a "roll" counter, so re-rolling gives new positions.
/// </summary>
public sealed class FramePlacementPolicy
{
    private FramePlacementPolicy(double rangeStart, double rangeEnd, TimeSpan retryOffset)
    {
        RangeStart = rangeStart;
        RangeEnd = rangeEnd;
        RetryOffset = retryOffset;
    }

    /// <summary>Gets the default policy: 8 %–92 %, retries 7 s later.</summary>
    public static FramePlacementPolicy Default { get; } = new(0.08, 0.92, TimeSpan.FromSeconds(7));

    /// <summary>Gets the start of the usable range as a fraction of the total duration.</summary>
    public double RangeStart { get; }

    /// <summary>Gets the end of the usable range as a fraction of the total duration.</summary>
    public double RangeEnd { get; }

    /// <summary>Gets how much later a rejected (e.g. black) frame is retried, per attempt.</summary>
    public TimeSpan RetryOffset { get; }

    /// <summary>Creates a policy.</summary>
    /// <param name="rangeStart">Start fraction (0–0.5).</param>
    /// <param name="rangeEnd">End fraction (0.5–1).</param>
    /// <param name="retryOffset">Retry offset per attempt.</param>
    /// <returns>The policy.</returns>
    public static FramePlacementPolicy Create(double rangeStart, double rangeEnd, TimeSpan retryOffset)
    {
        Guard.InRange(rangeStart, 0.0, 0.5, nameof(rangeStart));
        Guard.InRange(rangeEnd, 0.5, 1.0, nameof(rangeEnd));
        if (retryOffset <= TimeSpan.Zero)
        {
            throw new DomainException("Retry offset must be positive.");
        }

        return new FramePlacementPolicy(rangeStart, rangeEnd, retryOffset);
    }

    /// <summary>Derives a stable seed from the item id and the roll counter.</summary>
    /// <param name="itemId">The media item.</param>
    /// <param name="roll">Roll counter (0 for the first capture, incremented by "re-roll frames").</param>
    /// <returns>The seed.</returns>
    public static int SeedFor(MediaItemId itemId, int roll)
    {
        // FNV-1a over the GUID bytes and the roll counter: stable across runs and .NET versions.
        const uint offsetBasis = 2166136261;
        const uint prime = 16777619;
        var hash = offsetBasis;
        foreach (var b in itemId.Value.ToByteArray())
        {
            hash = (hash ^ b) * prime;
        }

        foreach (var b in BitConverter.GetBytes(roll))
        {
            hash = (hash ^ b) * prime;
        }

        return unchecked((int)hash);
    }

    /// <summary>Places <paramref name="frameCount"/> frames on the item's timeline.</summary>
    /// <param name="parts">Durations of the item's parts in part order.</param>
    /// <param name="frameCount">Number of frames (1–5).</param>
    /// <param name="seed">Seed from <see cref="SeedFor"/>.</param>
    /// <returns>The placements in timeline order.</returns>
    public IReadOnlyList<FramePlacement> Place(IReadOnlyList<PartDuration> parts, int frameCount, int seed)
    {
        ArgumentNullException.ThrowIfNull(parts);
        Guard.InRange(frameCount, 1, 5, nameof(frameCount));
        var ordered = parts.Where(p => p.Duration > TimeSpan.Zero).OrderBy(p => p.PartNumber).ToList();
        if (ordered.Count == 0)
        {
            throw new DomainException("Cannot place frames on an item without a known duration.");
        }

        var total = ordered.Sum(p => p.Duration.TotalSeconds);
        var usableStart = total * RangeStart;
        var segment = total * (RangeEnd - RangeStart) / frameCount;
        var random = new Random(seed);

        var placements = new List<FramePlacement>(frameCount);
        for (var i = 0; i < frameCount; i++)
        {
            // Stay inside the inner 80 % of each segment so neighbouring frames are never adjacent.
            var position = usableStart + (segment * (i + 0.1 + (random.NextDouble() * 0.8)));
            placements.Add(MapToPart(ordered, i + 1, position));
        }

        return placements;
    }

    /// <summary>Returns the timestamp for a retry after a rejected frame, kept inside the part.</summary>
    /// <param name="placement">The original placement.</param>
    /// <param name="attempt">Retry attempt (1-based).</param>
    /// <param name="partDuration">Duration of the part.</param>
    /// <returns>The retry timestamp.</returns>
    public TimeSpan RetryTimestamp(FramePlacement placement, int attempt, TimeSpan partDuration)
    {
        ArgumentNullException.ThrowIfNull(placement);
        var candidate = placement.Timestamp + (RetryOffset * attempt);
        var latest = partDuration - TimeSpan.FromSeconds(1);
        return candidate < latest ? candidate : TimeSpan.FromSeconds(Math.Max(0, latest.TotalSeconds - (RetryOffset.TotalSeconds * attempt)));
    }

    private static FramePlacement MapToPart(List<PartDuration> parts, int index, double positionSeconds)
    {
        var offset = 0.0;
        foreach (var part in parts)
        {
            var end = offset + part.Duration.TotalSeconds;
            if (positionSeconds < end || part == parts[^1])
            {
                var local = Math.Clamp(positionSeconds - offset, 0, Math.Max(0, part.Duration.TotalSeconds - 1));
                return new FramePlacement(index, part.FileId, part.PartNumber, TimeSpan.FromSeconds(Math.Round(local, 3)));
            }

            offset = end;
        }

        throw new InvalidOperationException("Unreachable: the last part always matches.");
    }
}
