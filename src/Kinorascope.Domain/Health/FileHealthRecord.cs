using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Health;

/// <summary>
/// The health check of one media file: the size and last write of the file it was checked at (a changed file is
/// checked again), when and how far, the findings and the user's ignores (one finding kind of this file). The user's ignores stay
/// across checks.
/// </summary>
public sealed class FileHealthRecord : AggregateRoot<FileHealthRecordId>
{
    private List<HealthFinding> _findings = [];
    private List<HealthFindingKind> _ignored = [];

    private FileHealthRecord(FileHealthRecordId id, MediaFileId fileId, MediaItemId itemId)
        : base(id)
    {
        FileId = fileId;
        ItemId = itemId;
    }

    private FileHealthRecord()
    {
    }

    /// <summary>Gets the media file.</summary>
    public MediaFileId FileId { get; private set; }

    /// <summary>Gets the catalogue item the file belongs to.</summary>
    public MediaItemId ItemId { get; private set; }

    /// <summary>Gets the file size the check saw.</summary>
    public long CheckedSizeBytes { get; private set; }

    /// <summary>Gets the file's last write (UTC) the check saw.</summary>
    public DateTime CheckedLastWriteUtc { get; private set; }

    /// <summary>Gets when the file was checked (UTC).</summary>
    public DateTime CheckedAtUtc { get; private set; }

    /// <summary>Gets how far the last check went.</summary>
    public HealthCheckLevel Level { get; private set; }

    /// <summary>Gets why the last check could not run, or <see langword="null"/>.</summary>
    public string? LastError { get; private set; }

    /// <summary>Gets every finding of the last check.</summary>
    public IReadOnlyList<HealthFinding> Findings => _findings;

    /// <summary>Gets the finding kinds the user ignores for this file.</summary>
    public IReadOnlyList<HealthFindingKind> Ignored => _ignored;

    /// <summary>Gets the findings the user does not ignore.</summary>
    public IReadOnlyList<HealthFinding> Open => [.. _findings.Where(finding => !_ignored.Contains(finding.Kind))];

    /// <summary>Gets the worst open finding's severity, or <see langword="null"/> when the file is fine.</summary>
    public HealthSeverity? Verdict => FileHealthPolicy.Verdict(Open);

    /// <summary>Starts the record of a file.</summary>
    /// <param name="fileId">The media file.</param>
    /// <param name="itemId">Its item.</param>
    /// <returns>The record (not checked yet).</returns>
    public static FileHealthRecord Start(MediaFileId fileId, MediaItemId itemId) => new(FileHealthRecordId.New(), fileId, itemId);

    /// <summary>Returns whether the file is checked: never checked, changed since, a failed check, or <i>Check all</i>.</summary>
    /// <param name="sizeBytes">The file's size now.</param>
    /// <param name="lastWriteUtc">The file's last write now.</param>
    /// <param name="checkAll">Whether the user chose <i>Check all</i>.</param>
    /// <returns><see langword="true"/> when due.</returns>
    public bool IsDue(long sizeBytes, DateTime lastWriteUtc, bool checkAll) =>
        checkAll || CheckedAtUtc == default || LastError is not null || sizeBytes != CheckedSizeBytes || lastWriteUtc != CheckedLastWriteUtc;

    /// <summary>Records a check's findings.</summary>
    /// <param name="findings">The findings (<see cref="FileHealthPolicy.Evaluate"/>).</param>
    /// <param name="sizeBytes">The file size checked.</param>
    /// <param name="lastWriteUtc">The file's last write checked.</param>
    /// <param name="level">How far the check went.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void Record(IReadOnlyList<HealthFinding> findings, long sizeBytes, DateTime lastWriteUtc, HealthCheckLevel level, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(findings);
        _findings = [.. findings];
        CheckedSizeBytes = sizeBytes;
        CheckedLastWriteUtc = lastWriteUtc;
        Level = level;
        CheckedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
        LastError = null;
    }

    /// <summary>Records a check that could not run (tried again at the next check).</summary>
    /// <param name="error">Why.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void RecordFailure(string error, DateTime nowUtc)
    {
        LastError = string.IsNullOrWhiteSpace(error) ? "Unknown error" : error.Trim();
        CheckedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
    }

    /// <summary>The user ignores a finding of this file, or shows it again.</summary>
    /// <param name="kind">The finding.</param>
    /// <param name="ignore">Ignore or show again.</param>
    public void SetIgnored(HealthFindingKind kind, bool ignore)
    {
        _ignored.Remove(kind);
        if (ignore)
        {
            _ignored.Add(kind);
        }
    }

    /// <summary>
    /// Follows TMDB's runtime of now: a <see cref="HealthFindingKind.LengthDiffers"/> finding whose stored runtime differs is judged again
    /// (<see cref="FileHealthPolicy.ReviseLength"/>) — kept with the new runtime, or dropped when the length no longer differs; with no
    /// runtime (TMDB's data removed) it is dropped. Every other finding, the check's time and the user's ignores stay. Idempotent.
    /// </summary>
    /// <param name="expectedMinutes">TMDB's runtime now, or <see langword="null"/> when TMDB's data was removed.</param>
    /// <param name="isEpisode">Whether the file is an episode.</param>
    /// <returns><see langword="true"/> when a finding changed.</returns>
    public bool ReviseLength(double? expectedMinutes, bool isEpisode)
    {
        var changed = false;
        var revised = new List<HealthFinding>(_findings.Count);
        foreach (var finding in _findings)
        {
            if (finding.Kind != HealthFindingKind.LengthDiffers ||
                (expectedMinutes is { } expected && finding.Expected is { } stored && Math.Abs(stored - expected) < 0.01))
            {
                revised.Add(finding);
                continue;
            }

            changed = true;
            if (FileHealthPolicy.ReviseLength(finding, expectedMinutes, isEpisode) is { } kept)
            {
                revised.Add(kept);
            }
        }

        if (changed)
        {
            _findings = revised;
        }

        return changed;
    }

    /// <summary>The file got its right extension: the finding is resolved; the rest of the check stays.</summary>
    /// <param name="lastWriteUtc">The file's last write now (a rename keeps it).</param>
    public void ExtensionChanged(DateTime lastWriteUtc)
    {
        _findings.RemoveAll(finding => finding.Kind == HealthFindingKind.WrongExtension);
        CheckedLastWriteUtc = lastWriteUtc;
    }
}
