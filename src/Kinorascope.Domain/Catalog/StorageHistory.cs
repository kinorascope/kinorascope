using System.Globalization;
using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Catalog;

/// <summary>What made a size record of a library.</summary>
public enum SizeRecordSource
{
    /// <summary>The catalogue as it stood when the history started, dated the library's last scan.</summary>
    Baseline = 0,

    /// <summary>A scan the user started (Sync libraries, a library's Scan, the probe).</summary>
    Scan = 1,
}

/// <summary>How a replaced film or episode was found.</summary>
public enum FileChangeKind
{
    /// <summary>The same file with another size (same name, new content).</summary>
    SameFile = 0,

    /// <summary>The item's own files changed: removed and / or added (other name or extension, parts joined).</summary>
    OtherFiles = 1,

    /// <summary>The item went missing and exactly one new item with the same title appeared in the same scan.</summary>
    OtherItem = 2,
}

/// <summary>A drive's size and free space when a record was made (read only).</summary>
/// <param name="Root">The drive's root, e.g. <c>F:\</c>.</param>
/// <param name="TotalBytes">Its size.</param>
/// <param name="FreeBytes">Its free space.</param>
public sealed record DriveSpace(string Root, long TotalBytes, long FreeBytes)
{
    /// <summary>Gets the used space.</summary>
    public long UsedBytes => TotalBytes - FreeBytes;
}

/// <summary>
/// What a library weighed at one moment: made at the end of every scan, or once as the baseline from the
/// catalogue dated the library's last scan. Never changed afterwards.
/// </summary>
public sealed class LibrarySizeSnapshot : Entity<LibrarySizeSnapshotId>
{
    private LibrarySizeSnapshot(
        LibrarySizeSnapshotId id, LibraryId libraryId, DateTime takenAtUtc, SizeRecordSource source, int presentItems, int files, long bytes,
        int missingItems, DriveSpace? drive)
        : base(id)
    {
        LibraryId = libraryId;
        TakenAtUtc = takenAtUtc;
        Source = source;
        PresentItems = presentItems;
        Files = files;
        Bytes = bytes;
        MissingItems = missingItems;
        DriveRoot = drive?.Root;
        DriveTotalBytes = drive?.TotalBytes;
        DriveFreeBytes = drive?.FreeBytes;
    }

    /// <summary>Constructor used only by the persistence layer.</summary>
    private LibrarySizeSnapshot()
    {
    }

    /// <summary>Gets the library.</summary>
    public LibraryId LibraryId { get; private set; }

    /// <summary>Gets when the library had this size (UTC).</summary>
    public DateTime TakenAtUtc { get; private set; }

    /// <summary>Gets what made the record.</summary>
    public SizeRecordSource Source { get; private set; }

    /// <summary>Gets the number of present items.</summary>
    public int PresentItems { get; private set; }

    /// <summary>Gets the number of files of the present items.</summary>
    public int Files { get; private set; }

    /// <summary>Gets the size of the present items' files.</summary>
    public long Bytes { get; private set; }

    /// <summary>Gets the number of items marked missing (still in the catalogue).</summary>
    public int MissingItems { get; private set; }

    /// <summary>Gets the library's drive, when it was read.</summary>
    public string? DriveRoot { get; private set; }

    /// <summary>Gets the drive's size, when it was read.</summary>
    public long? DriveTotalBytes { get; private set; }

    /// <summary>Gets the drive's free space, when it was read.</summary>
    public long? DriveFreeBytes { get; private set; }

    /// <summary>Gets the drive's numbers, or <see langword="null"/> when they were not read (the baseline).</summary>
    public DriveSpace? Drive => DriveRoot is { } root && DriveTotalBytes is { } total && DriveFreeBytes is { } free ? new DriveSpace(root, total, free) : null;

    /// <summary>Free space within which the drive counts as unchanged (other writes on the drive, a log, a thumbnail cache).</summary>
    public const long UnchangedFreeBytes = 1_000_000_000;

    /// <summary>
    /// Returns whether this record says nothing new against the library's previous one (a sync without changes adds no points
    /// — the chart's lines go on from the last record): the same items, files, size and missing items on the
    /// same drive, whose free space moved by less than <see cref="UnchangedFreeBytes"/>.
    /// </summary>
    /// <param name="previous">The library's previous record, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when nothing changed.</returns>
    public bool IsUnchangedSince(LibrarySizeSnapshot? previous) =>
        previous is not null && previous.LibraryId == LibraryId && previous.PresentItems == PresentItems && previous.Files == Files && previous.Bytes == Bytes &&
        previous.MissingItems == MissingItems && previous.DriveRoot is not null && string.Equals(previous.DriveRoot, DriveRoot, StringComparison.OrdinalIgnoreCase) &&
        Math.Abs((previous.DriveFreeBytes ?? 0) - (DriveFreeBytes ?? 0)) < UnchangedFreeBytes;

    /// <summary>Records what a library's items weigh.</summary>
    /// <param name="libraryId">The library.</param>
    /// <param name="takenAtUtc">When (UTC).</param>
    /// <param name="source">What made the record.</param>
    /// <param name="items">The library's items (present and missing).</param>
    /// <param name="drive">The drive's numbers, or <see langword="null"/> when not read.</param>
    /// <returns>The record.</returns>
    public static LibrarySizeSnapshot Record(LibraryId libraryId, DateTime takenAtUtc, SizeRecordSource source, IEnumerable<MediaItem> items, DriveSpace? drive)
    {
        ArgumentNullException.ThrowIfNull(items);
        Guard.Utc(takenAtUtc, nameof(takenAtUtc));
        var list = items.ToList();
        var present = list.Where(item => item.Presence == ItemPresence.Present).ToList();
        return new LibrarySizeSnapshot(LibrarySizeSnapshotId.New(), libraryId, takenAtUtc, source, present.Count, present.Sum(item => item.Files.Count),
            present.Sum(item => item.TotalSizeBytes), list.Count - present.Count, drive);
    }
}

/// <summary>
/// One replaced film or episode found by a scan: the old and the new files with their sizes and video codecs.
/// The item links become empty when the user removes the items; the title stays as text.
/// </summary>
public sealed class LibraryFileChange : Entity<LibraryFileChangeId>
{
    private LibraryFileChange(
        LibraryFileChangeId id, LibraryId libraryId, MediaItemId? oldItemId, MediaItemId? newItemId, string title, FileChangeKind kind,
        IReadOnlyList<string> oldPaths, IReadOnlyList<string> newPaths, long oldBytes, long newBytes, string? oldCodec, DateTime detectedAtUtc)
        : base(id)
    {
        LibraryId = libraryId;
        OldItemId = oldItemId;
        NewItemId = newItemId;
        Title = title;
        Kind = kind;
        OldPaths = oldPaths;
        NewPaths = newPaths;
        OldBytes = oldBytes;
        NewBytes = newBytes;
        OldCodec = oldCodec;
        DetectedAtUtc = detectedAtUtc;
    }

    /// <summary>Constructor used only by the persistence layer.</summary>
    private LibraryFileChange()
    {
        Title = string.Empty;
        OldPaths = [];
        NewPaths = [];
    }

    /// <summary>Gets the library.</summary>
    public LibraryId LibraryId { get; private set; }

    /// <summary>Gets the item that had the old files, or <see langword="null"/> once it was removed from the catalogue.</summary>
    public MediaItemId? OldItemId { get; private set; }

    /// <summary>Gets the item that has the new files, or <see langword="null"/> once it was removed from the catalogue.</summary>
    public MediaItemId? NewItemId { get; private set; }

    /// <summary>Gets the title (episodes with their code).</summary>
    public string Title { get; private set; }

    /// <summary>Gets how the replacement was found.</summary>
    public FileChangeKind Kind { get; private set; }

    /// <summary>Gets the old files (relative to the library).</summary>
    public IReadOnlyList<string> OldPaths { get; private set; }

    /// <summary>Gets the new files (relative to the library).</summary>
    public IReadOnlyList<string> NewPaths { get; private set; }

    /// <summary>Gets the old size.</summary>
    public long OldBytes { get; private set; }

    /// <summary>Gets the new size.</summary>
    public long NewBytes { get; private set; }

    /// <summary>Gets the old video codec, when it was known.</summary>
    public string? OldCodec { get; private set; }

    /// <summary>Gets the new video codec (from the probe of the same scan), when known.</summary>
    public string? NewCodec { get; private set; }

    /// <summary>Gets when the scan found the replacement (UTC).</summary>
    public DateTime DetectedAtUtc { get; private set; }

    /// <summary>Gets the space saved (negative when the new files are larger).</summary>
    public long SavedBytes => OldBytes - NewBytes;

    /// <summary>Stores the new video codec once the new files were probed.</summary>
    /// <param name="codec">The codec, or <see langword="null"/> when the probe failed.</param>
    public void RecordNewCodec(string? codec) => NewCodec = codec;

    /// <summary>Creates a record.</summary>
    /// <param name="libraryId">The library.</param>
    /// <param name="before">The old files.</param>
    /// <param name="after">The new files.</param>
    /// <param name="kind">How the replacement was found.</param>
    /// <param name="detectedAtUtc">When (UTC).</param>
    /// <returns>The record.</returns>
    internal static LibraryFileChange Create(LibraryId libraryId, ItemFiles before, ItemFiles after, FileChangeKind kind, DateTime detectedAtUtc) =>
        new(LibraryFileChangeId.New(), libraryId, before.ItemId, after.ItemId, after.Title, kind, before.Paths, after.Paths, before.Bytes, after.Bytes,
            before.VideoCodec, Guard.Utc(detectedAtUtc, nameof(detectedAtUtc)));
}

/// <summary>An item's files at one moment — taken before a scan changes them, to tell what a replacement changed.</summary>
/// <param name="ItemId">The item.</param>
/// <param name="Title">Its title (episodes with their code).</param>
/// <param name="Key">What makes it the same film or episode (title + year; show + season + episode), or <see langword="null"/>.</param>
/// <param name="Paths">Its files (relative to the library), in part order.</param>
/// <param name="Bytes">Their size.</param>
/// <param name="VideoCodec">The main file's video codec, when known.</param>
public sealed record ItemFiles(MediaItemId ItemId, string Title, string? Key, IReadOnlyList<string> Paths, long Bytes, string? VideoCodec)
{
    /// <summary>Takes an item's files as they are now.</summary>
    /// <param name="item">The item.</param>
    /// <returns>The image.</returns>
    public static ItemFiles Of(MediaItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var title = item.Episode is { } episode ? $"{item.Title.DisplayTitle} {episode.Code}" : item.Title.DisplayTitle;
        return new ItemFiles(item.Id, title, ReplacementPolicy.Key(item), [.. item.Files.Select(file => file.RelativePath)], item.TotalSizeBytes,
            item.Files.Count > 0 ? item.MainFile.TechnicalProfile?.Video.Codec ?? item.VideoCodec : item.VideoCodec);
    }
}

/// <summary>
/// Which scan changes are replaced films or episodes. Only a change of size counts: a new last-write time,
/// a renamed file or a moved film of the same size is not a replacement; ambiguous pairs are never guessed.
/// </summary>
public static class ReplacementPolicy
{
    /// <summary>Returns what makes an item the same film (title + year) or episode (show + year + season + episode).</summary>
    /// <param name="item">The item.</param>
    /// <returns>The key, or <see langword="null"/> for an episode without recognised numbers.</returns>
    public static string? Key(MediaItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Kind == MediaItemKind.Episode)
        {
            return item.Episode is { IsRecognised: true, SeasonNumber: { } season, EpisodeNumber: { } number } episode
                ? string.Create(CultureInfo.InvariantCulture, $"e|{Normalise(episode.ShowTitle)}|{episode.ShowYear}|{season}|{number}|{episode.EpisodeNumberEnd}")
                : null;
        }

        return string.Create(CultureInfo.InvariantCulture, $"m|{Normalise(item.Title.Title)}|{item.Title.Year}");
    }

    /// <summary>Compares an item's files before and after a scan applied to it.</summary>
    /// <param name="libraryId">The library.</param>
    /// <param name="before">The files before.</param>
    /// <param name="after">The files after.</param>
    /// <param name="detectedAtUtc">When (UTC).</param>
    /// <returns>The replacement, or <see langword="null"/> when the size did not change.</returns>
    public static LibraryFileChange? Compare(LibraryId libraryId, ItemFiles before, ItemFiles after, DateTime detectedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (before.Bytes == after.Bytes)
        {
            return null;
        }

        var sameFiles = before.Paths.Count == after.Paths.Count &&
                        before.Paths.Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(after.Paths.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        return LibraryFileChange.Create(libraryId, before, after, sameFiles ? FileChangeKind.SameFile : FileChangeKind.OtherFiles, detectedAtUtc);
    }

    /// <summary>
    /// Pairs the items that went missing in a scan with the new items of the same scan: a pair needs the same key, exactly one
    /// missing and one new item with it, and another size.
    /// </summary>
    /// <param name="libraryId">The library.</param>
    /// <param name="wentMissing">The items marked missing by the scan (their files as they were).</param>
    /// <param name="added">The new items of the scan.</param>
    /// <param name="detectedAtUtc">When (UTC).</param>
    /// <returns>The replacements.</returns>
    public static IReadOnlyList<LibraryFileChange> Pair(LibraryId libraryId, IEnumerable<ItemFiles> wentMissing, IEnumerable<ItemFiles> added, DateTime detectedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(wentMissing);
        ArgumentNullException.ThrowIfNull(added);
        var gone = wentMissing.Where(item => item.Key is not null).GroupBy(item => item.Key!, StringComparer.Ordinal).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
        return
        [
            .. added.Where(item => item.Key is not null).GroupBy(item => item.Key!, StringComparer.Ordinal)
                .Where(group => group.Count() == 1 && gone.ContainsKey(group.Key))
                .Select(group => (Before: gone[group.Key], After: group.Single()))
                .Where(pair => pair.Before.Bytes != pair.After.Bytes)
                .Select(pair => LibraryFileChange.Create(libraryId, pair.Before, pair.After, FileChangeKind.OtherItem, detectedAtUtc)),
        ];
    }

    /// <summary>Sums the space saved by replacements.</summary>
    /// <param name="changes">The replacements.</param>
    /// <returns>Bytes saved (negative when the new files are larger in all).</returns>
    public static long Saved(IEnumerable<LibraryFileChange> changes) => changes?.Sum(change => change.SavedBytes) ?? 0;

    private static string Normalise(string text) => string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
}
