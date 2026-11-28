using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog.Scanning;
using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Catalog;

/// <summary>
/// One logical title in a library: a movie (possibly multi-part) or one episode. Holds its files, parsed naming
/// information, denormalised technical facts and the summary of the current quality analysis.
/// </summary>
public sealed class MediaItem : AggregateRoot<MediaItemId>
{
    private readonly List<MediaFile> _files = [];
    private List<SubtitleFile> _subtitles = [];

    private MediaItem(MediaItemId id, LibraryId libraryId, MediaItemCandidate candidate, DateTime nowUtc)
        : base(id)
    {
        LibraryId = libraryId;
        Kind = candidate.Kind;
        ItemKey = candidate.ItemKey;
        RelativeFolder = candidate.RelativeFolder;
        Title = candidate.Title;
        Episode = candidate.Episode;
        PosterRelativePath = candidate.PosterRelativePath;
        _subtitles = [.. candidate.Subtitles];
        Presence = ItemPresence.Present;
        DiscoveredAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
        LastSeenAtUtc = nowUtc;
    }

    /// <summary>Constructor used only by the persistence layer.</summary>
    private MediaItem()
    {
        ItemKey = string.Empty;
        RelativeFolder = string.Empty;
        Title = new TitleInfo(string.Empty, null, null, null, null, null, false);
    }

    /// <summary>Gets the library this item belongs to.</summary>
    public LibraryId LibraryId { get; private set; }

    /// <summary>Gets whether this is a movie or an episode.</summary>
    public MediaItemKind Kind { get; private set; }

    /// <summary>Gets the stable identity of the item inside its library (used to match items across scans).</summary>
    public string ItemKey { get; private set; }

    /// <summary>Gets the folder of the item relative to the library root.</summary>
    public string RelativeFolder { get; private set; }

    /// <summary>Gets the parsed title information.</summary>
    public TitleInfo Title { get; private set; }

    /// <summary>Gets the parsed episode information (episodes only).</summary>
    public EpisodeInfo? Episode { get; private set; }

    /// <summary>Gets the video files ordered by part number (the persistence layer may load them in any order).</summary>
    public IReadOnlyList<MediaFile> Files => _files.Count < 2 ? _files : [.. _files.OrderBy(f => f.PartNumber)];

    /// <summary>Gets the external subtitle files.</summary>
    public IReadOnlyList<SubtitleFile> Subtitles => _subtitles;

    /// <summary>Gets the poster image path relative to the library root, when one exists.</summary>
    public string? PosterRelativePath { get; private set; }

    /// <summary>Gets whether the item was found by the last scan.</summary>
    public ItemPresence Presence { get; private set; }

    /// <summary>Gets the user's manual decision, when made.</summary>
    public UserVerdict? UserVerdict { get; private set; }

    /// <summary>Gets the technical score of the main file, when probed.</summary>
    public QualityScore? TechnicalScore { get; private set; }

    /// <summary>Gets the resolution class of the main file, when probed.</summary>
    public ResolutionClass? ResolutionClass { get; private set; }

    /// <summary>Gets the dynamic-range format of the main file, when probed.</summary>
    public HdrFormat? HdrFormat { get; private set; }

    /// <summary>Gets the video format badge text, e.g. <c>2160p HDR10</c>.</summary>
    public string? FormatLabel { get; private set; }

    /// <summary>Gets the video codec of the main file.</summary>
    public string? VideoCodec { get; private set; }

    /// <summary>Gets the width of the main video stream.</summary>
    public int? Width { get; private set; }

    /// <summary>Gets the height of the main video stream.</summary>
    public int? Height { get; private set; }

    /// <summary>Gets the overall bitrate of the main file (bits per second).</summary>
    public long? OverallBitrate { get; private set; }

    /// <summary>Gets the bits per pixel per frame of the main file.</summary>
    public double? BitsPerPixel { get; private set; }

    /// <summary>Gets the total duration of all parts in seconds, when known.</summary>
    public double? DurationSeconds { get; private set; }

    /// <summary>Gets the total size of all parts in bytes.</summary>
    public long TotalSizeBytes { get; private set; }

    /// <summary>Gets a value indicating whether any file failed to probe.</summary>
    public bool HasProbeError { get; private set; }

    /// <summary>Gets the summary of the current quality analysis, when one exists.</summary>
    public QualitySummary? Quality { get; private set; }

    /// <summary>Gets when the item was first discovered (UTC).</summary>
    public DateTime DiscoveredAtUtc { get; private set; }

    /// <summary>Gets when the item last changed (UTC).</summary>
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Gets when the item was last found by a scan (UTC).</summary>
    public DateTime LastSeenAtUtc { get; private set; }

    /// <summary>Gets the main (first part) file.</summary>
    public MediaFile MainFile => _files.MinBy(f => f.PartNumber) ?? throw new DomainException($"Item {Id} has no files.");

    /// <summary>Gets a value indicating whether any file still needs probing.</summary>
    public bool NeedsProbe => _files.Any(f => f.NeedsProbe);

    /// <summary>Creates an item for a newly discovered candidate.</summary>
    /// <param name="libraryId">The owning library.</param>
    /// <param name="candidate">The interpreted scan result.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>The new item.</returns>
    public static MediaItem Discover(LibraryId libraryId, MediaItemCandidate candidate, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.Parts.Count == 0)
        {
            throw new DomainException("A media item needs at least one video file.");
        }

        var item = new MediaItem(MediaItemId.New(), libraryId, candidate, Guard.Utc(nowUtc, nameof(nowUtc)));
        foreach (var part in candidate.Parts.OrderBy(p => p.PartNumber))
        {
            item._files.Add(MediaFile.FromScan(part.File, part.PartNumber));
        }

        item.RecalculateSize();
        return item;
    }

    /// <summary>
    /// Applies the latest scan of the same item: names, side files and the file list (added, changed, removed parts).
    /// </summary>
    /// <param name="candidate">The interpreted scan result with the same <see cref="ItemKey"/>.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>What changed in the file list.</returns>
    public FileSyncResult ApplyScan(MediaItemCandidate candidate, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        Guard.Utc(nowUtc, nameof(nowUtc));
        if (!string.Equals(candidate.ItemKey, ItemKey, StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainException($"Scan candidate '{candidate.ItemKey}' does not belong to item '{ItemKey}'.");
        }

        var added = 0;
        var changed = 0;
        var byPath = _files.ToDictionary(f => f.RelativePath, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var part in candidate.Parts)
        {
            seen.Add(part.File.RelativePath);
            if (byPath.TryGetValue(part.File.RelativePath, out var existing))
            {
                if (existing.HasChangedOnDisk(part.File))
                {
                    changed++;
                }

                existing.UpdateFromScan(part.File, part.PartNumber);
            }
            else
            {
                _files.Add(MediaFile.FromScan(part.File, part.PartNumber));
                added++;
            }
        }

        var removed = _files.RemoveAll(f => !seen.Contains(f.RelativePath));
        _files.Sort((a, b) => a.PartNumber.CompareTo(b.PartNumber));

        Kind = candidate.Kind;
        RelativeFolder = candidate.RelativeFolder;
        Title = candidate.Title;
        Episode = candidate.Episode;
        PosterRelativePath = candidate.PosterRelativePath;
        _subtitles = [.. candidate.Subtitles];
        Presence = ItemPresence.Present;
        LastSeenAtUtc = nowUtc;

        var result = new FileSyncResult(added, changed, removed);
        if (result.HasChanges)
        {
            RecalculateSize();
            UpdatedAtUtc = nowUtc;
        }

        return result;
    }

    /// <summary>
    /// One of the item's files got its right extension on disk (the user's confirmed change): the file keeps its identity
    /// and analysis; an item keyed by the file's path (an episode) gets the new key, so the next scan finds it as the same item.
    /// </summary>
    /// <param name="fileId">The file.</param>
    /// <param name="relativePath">Its new path relative to the library root.</param>
    /// <param name="nowUtc">Now (UTC).</param>
    public void RenameFile(MediaFileId fileId, string relativePath, DateTime nowUtc)
    {
        var file = _files.FirstOrDefault(f => f.Id == fileId) ?? throw new DomainException("The file does not belong to this item.");
        var old = file.RelativePath;
        file.Rename(relativePath);
        if (string.Equals(ItemKey, old, StringComparison.OrdinalIgnoreCase))
        {
            ItemKey = relativePath.ToLowerInvariant();
        }

        UpdatedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
    }

    /// <summary>Marks the item as not found by the last scan.</summary>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void MarkMissing(DateTime nowUtc)
    {
        if (Presence == ItemPresence.Missing)
        {
            return;
        }

        Presence = ItemPresence.Missing;
        UpdatedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
    }

    /// <summary>Stores the probe result of one of the item's files.</summary>
    /// <param name="fileId">The probed file.</param>
    /// <param name="profile">The technical profile.</param>
    /// <param name="nowUtc">Probe time (UTC).</param>
    public void RecordProbe(MediaFileId fileId, TechnicalProfile profile, DateTime nowUtc) =>
        FindFile(fileId).RecordProbe(profile, Guard.Utc(nowUtc, nameof(nowUtc)));

    /// <summary>Forgets probe failures of all files so they are probed again.</summary>
    /// <returns><see langword="true"/> when at least one failure was reset.</returns>
    public bool ResetProbeFailures() => ResetProbeFailures(_ => true);

    /// <summary>Forgets the probe failures whose stored error matches, so those files are probed again.</summary>
    /// <param name="which">Picks the stored errors to forget.</param>
    /// <returns><see langword="true"/> when at least one failure was reset.</returns>
    public bool ResetProbeFailures(Func<string, bool> which)
    {
        ArgumentNullException.ThrowIfNull(which);
        var any = false;
        foreach (var file in _files.Where(f => f.ProbeError is { } error && which(error)))
        {
            file.ResetProbeFailure();
            any = true;
        }

        return any;
    }

    /// <summary>Stores a failed probe of one of the item's files.</summary>
    /// <param name="fileId">The probed file.</param>
    /// <param name="error">The error message.</param>
    /// <param name="nowUtc">Probe time (UTC).</param>
    public void RecordProbeFailure(MediaFileId fileId, string error, DateTime nowUtc) =>
        FindFile(fileId).RecordProbeFailure(error, Guard.Utc(nowUtc, nameof(nowUtc)));

    /// <summary>
    /// Recomputes the denormalised technical facts and the technical score from the main file's profile.
    /// </summary>
    /// <param name="policy">The technical scoring policy.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void RefreshTechnicalFacts(TechnicalScoringPolicy policy, DateTime nowUtc) => RefreshTechnicalFacts(policy, VerifiedEncodes.None, nowUtc);

    /// <summary>
    /// Recomputes the denormalised technical facts and the technical score from the main file's profile; a main file of exactly the
    /// size of a verified re-encode is scored with that encode's measured VMAF.
    /// </summary>
    /// <param name="policy">The technical scoring policy.</param>
    /// <param name="verifiedEncodes">The re-encodes this app made and verified.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void RefreshTechnicalFacts(TechnicalScoringPolicy policy, VerifiedEncodes verifiedEncodes, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(verifiedEncodes);
        var profile = MainFile.TechnicalProfile;
        HasProbeError = _files.Any(f => f.ProbeError is not null);
        DurationSeconds = _files.All(f => f.TechnicalProfile is not null)
            ? _files.Sum(f => f.TechnicalProfile!.Duration.TotalSeconds)
            : profile?.Duration.TotalSeconds;

        if (profile is null)
        {
            TechnicalScore = null;
            ResolutionClass = null;
            HdrFormat = null;
            FormatLabel = null;
            VideoCodec = null;
            Width = null;
            Height = null;
            OverallBitrate = null;
            BitsPerPixel = null;
        }
        else
        {
            TechnicalScore = policy.Score(profile, verifiedEncodes.VmafOf(MainFile.SizeBytes));
            ResolutionClass = profile.ResolutionClass;
            HdrFormat = profile.Video.HdrFormat;
            FormatLabel = profile.FormatLabel;
            VideoCodec = profile.Video.Codec;
            Width = profile.Video.Width;
            Height = profile.Video.Height;
            OverallBitrate = profile.OverallBitrate;
            BitsPerPixel = profile.BitsPerPixel;
        }

        UpdatedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
    }

    /// <summary>Stores the summary of the current quality analysis.</summary>
    /// <param name="summary">The summary.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void ApplyQualitySummary(QualitySummary summary, DateTime nowUtc)
    {
        Quality = summary ?? throw new ArgumentNullException(nameof(summary));
        UpdatedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
    }

    /// <summary>Removes the quality summary (e.g. after the files changed).</summary>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void ClearQualitySummary(DateTime nowUtc)
    {
        Quality = null;
        UpdatedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
    }

    /// <summary>Records the user's decision.</summary>
    /// <param name="kind">The decision.</param>
    /// <param name="note">Optional note.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void SetUserVerdict(UserVerdictKind kind, string? note, DateTime nowUtc)
    {
        Guard.Utc(nowUtc, nameof(nowUtc));
        UserVerdict = new UserVerdict(kind, string.IsNullOrWhiteSpace(note) ? null : note.Trim(), nowUtc);
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>Removes the user's decision.</summary>
    /// <param name="nowUtc">Current time (UTC).</param>
    public void ClearUserVerdict(DateTime nowUtc)
    {
        UserVerdict = null;
        UpdatedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
    }

    private MediaFile FindFile(MediaFileId fileId) =>
        _files.FirstOrDefault(f => f.Id == fileId)
        ?? throw new DomainException($"File {fileId} does not belong to item {Id}.");

    private void RecalculateSize() => TotalSizeBytes = _files.Sum(f => f.SizeBytes);
}

/// <summary>What changed in an item's file list during a scan.</summary>
/// <param name="Added">Number of new files.</param>
/// <param name="Changed">Number of files whose size or last write time changed.</param>
/// <param name="Removed">Number of files that disappeared.</param>
public sealed record FileSyncResult(int Added, int Changed, int Removed)
{
    /// <summary>Gets a value indicating whether anything changed.</summary>
    public bool HasChanges => Added + Changed + Removed > 0;
}
