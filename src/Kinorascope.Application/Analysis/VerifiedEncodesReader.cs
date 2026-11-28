using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Application.Analysis;

/// <summary>
/// Reads the re-encodes this app made and verified against their originals (the encode history): finished, every picture in its place
/// and a VMAF measured. The technical score of a library file of exactly such an output's size uses the measurement.
/// </summary>
/// <param name="entries">The encode history.</param>
public sealed class VerifiedEncodesReader(ITranscodeEntryRepository entries)
{
    /// <summary>Reads.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The verified encodes.</returns>
    public async Task<VerifiedEncodes> ReadAsync(CancellationToken cancellationToken)
    {
        var finished = await entries.GetFinishedAsync(null, 100_000, cancellationToken).ConfigureAwait(false);
        return From(finished);
    }

    /// <summary>Picks the verified outputs from finished entries.</summary>
    /// <param name="finished">Finished entries.</param>
    /// <returns>The verified encodes.</returns>
    internal static VerifiedEncodes From(IEnumerable<TranscodeEntry> finished) =>
        VerifiedEncodes.From(finished
            .Where(entry => entry.State is TranscodeState.Completed or TranscodeState.CompletedWithWarnings &&
                            entry.Result is { OutputBytes: > 0, VmafMean: not null, NotVerified.Count: 0 })
            .Select(entry => (entry.Result!.OutputBytes, entry.Result.VmafMean!.Value)));
}
