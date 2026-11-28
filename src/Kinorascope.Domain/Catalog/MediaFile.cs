using Kinorascope.Domain.Catalog.Scanning;
using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Catalog;

/// <summary>
/// One physical video file of a media item (a movie may have several parts: CD1, CD2…).
/// The file itself is only ever read (Rule #1).
/// </summary>
public sealed class MediaFile : Entity<MediaFileId>
{
    private MediaFile(MediaFileId id, string relativePath, int partNumber, long sizeBytes, DateTime lastWriteUtc)
        : base(id)
    {
        RelativePath = relativePath;
        PartNumber = partNumber;
        SizeBytes = sizeBytes;
        LastWriteUtc = lastWriteUtc;
    }

    /// <summary>Constructor used only by the persistence layer.</summary>
    private MediaFile()
    {
        RelativePath = string.Empty;
    }

    /// <summary>Gets the path relative to the library root.</summary>
    public string RelativePath { get; private set; }

    /// <summary>Gets the part number (1 for single-file items).</summary>
    public int PartNumber { get; private set; }

    /// <summary>Gets the size in bytes at the last scan.</summary>
    public long SizeBytes { get; private set; }

    /// <summary>Gets the last write time (UTC) at the last scan.</summary>
    public DateTime LastWriteUtc { get; private set; }

    /// <summary>Gets the technical profile, when the file was probed successfully.</summary>
    public TechnicalProfile? TechnicalProfile { get; private set; }

    /// <summary>Gets when the file was last probed (UTC).</summary>
    public DateTime? ProbedAtUtc { get; private set; }

    /// <summary>Gets the probe error of the last attempt, when probing failed.</summary>
    public string? ProbeError { get; private set; }

    /// <summary>Gets a value indicating whether the file still has to be probed.</summary>
    public bool NeedsProbe => TechnicalProfile is null && ProbeError is null;

    /// <summary>The file got another extension on disk: the same file, its analysis stays.</summary>
    /// <param name="relativePath">The new path relative to the library root.</param>
    internal void Rename(string relativePath) => RelativePath = Guard.NotBlank(relativePath, nameof(relativePath));

    /// <summary>Creates a file from a scan result.</summary>
    /// <param name="scannedFile">The scanned file.</param>
    /// <param name="partNumber">Part number (1 for single-file items).</param>
    /// <returns>The new file.</returns>
    internal static MediaFile FromScan(ScannedFile scannedFile, int partNumber) =>
        new(
            MediaFileId.New(),
            Guard.NotBlank(scannedFile.RelativePath, nameof(scannedFile.RelativePath)),
            Guard.InRange(partNumber, 1, 99, nameof(partNumber)),
            Guard.NotNegative(scannedFile.SizeBytes, nameof(scannedFile.SizeBytes)),
            scannedFile.LastWriteUtc);

    /// <summary>Returns whether the file on disk differs from the last scan.</summary>
    /// <param name="scannedFile">The current scan result for the same path.</param>
    /// <returns><see langword="true"/> when size or last write time changed.</returns>
    public bool HasChangedOnDisk(ScannedFile scannedFile) =>
        scannedFile.SizeBytes != SizeBytes || scannedFile.LastWriteUtc != LastWriteUtc;

    /// <summary>Stores the new disk state and forgets the (now stale) technical profile.</summary>
    /// <param name="scannedFile">The current scan result for the same path.</param>
    /// <param name="partNumber">The part number derived from the current name.</param>
    internal void UpdateFromScan(ScannedFile scannedFile, int partNumber)
    {
        if (HasChangedOnDisk(scannedFile))
        {
            SizeBytes = scannedFile.SizeBytes;
            LastWriteUtc = scannedFile.LastWriteUtc;
            TechnicalProfile = null;
            ProbedAtUtc = null;
            ProbeError = null;
        }

        PartNumber = partNumber;
    }

    /// <summary>Stores a successful probe result.</summary>
    /// <param name="profile">The technical profile.</param>
    /// <param name="nowUtc">Probe time (UTC).</param>
    internal void RecordProbe(TechnicalProfile profile, DateTime nowUtc)
    {
        TechnicalProfile = profile ?? throw new ArgumentNullException(nameof(profile));
        ProbedAtUtc = nowUtc;
        ProbeError = null;
    }

    /// <summary>Forgets a previous probe failure so the file is probed again (e.g. after a probe fix).</summary>
    internal void ResetProbeFailure()
    {
        if (ProbeError is not null)
        {
            ProbeError = null;
            ProbedAtUtc = null;
        }
    }

    /// <summary>Stores a failed probe attempt; the file is not probed again until it changes on disk.</summary>
    /// <param name="error">The error message.</param>
    /// <param name="nowUtc">Probe time (UTC).</param>
    internal void RecordProbeFailure(string error, DateTime nowUtc)
    {
        TechnicalProfile = null;
        ProbedAtUtc = nowUtc;
        ProbeError = string.IsNullOrWhiteSpace(error) ? "Unknown probe error." : error.Trim();
    }
}
