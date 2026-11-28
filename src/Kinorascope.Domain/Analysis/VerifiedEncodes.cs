using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Analysis;

/// <summary>
/// The re-encodes this app made and verified against their originals, keyed by the output's exact size. A library file of exactly
/// that size is such an encode — moved over its original or kept beside it — and its picture was measured, so the technical score
/// need not guess from the bitrate whether it is starved (<see cref="TechnicalScoringPolicy"/>).
/// </summary>
public sealed class VerifiedEncodes
{
    private readonly Dictionary<long, double> _vmafBySize;

    private VerifiedEncodes(Dictionary<long, double> vmafBySize) => _vmafBySize = vmafBySize;

    /// <summary>Gets an empty set (no encode is known).</summary>
    public static VerifiedEncodes None { get; } = new([]);

    /// <summary>Gets the number of distinct output sizes.</summary>
    public int Count => _vmafBySize.Count;

    /// <summary>Builds the set; when two outputs have the same size, the lower VMAF counts.</summary>
    /// <param name="outputs">Each verified output's size in bytes with the mean VMAF its verification measured.</param>
    /// <returns>The set.</returns>
    public static VerifiedEncodes From(IEnumerable<(long OutputBytes, double VmafMean)> outputs)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        var bySize = new Dictionary<long, double>();
        foreach (var (bytes, vmaf) in outputs)
        {
            if (bytes <= 0)
            {
                throw new DomainException("A verified encode needs its output size.");
            }

            if (double.IsNaN(vmaf) || vmaf is < 0 or > 100)
            {
                throw new DomainException("A verified encode's VMAF is between 0 and 100.");
            }

            bySize[bytes] = bySize.TryGetValue(bytes, out var known) ? Math.Min(known, vmaf) : vmaf;
        }

        return new VerifiedEncodes(bySize);
    }

    /// <summary>Returns the VMAF measured for the encode of exactly this size.</summary>
    /// <param name="sizeBytes">A file's size in bytes.</param>
    /// <returns>The mean VMAF, or <see langword="null"/> when no verified encode has this size.</returns>
    public double? VmafOf(long sizeBytes) => _vmafBySize.TryGetValue(sizeBytes, out var vmaf) ? vmaf : null;
}
