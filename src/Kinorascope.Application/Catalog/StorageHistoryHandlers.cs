using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Application.Catalog;

/// <summary>One size record of a library.</summary>
/// <param name="LibraryId">The library.</param>
/// <param name="Library">Its name.</param>
/// <param name="TakenAtUtc">When (UTC).</param>
/// <param name="Source">What made the record.</param>
/// <param name="PresentItems">Present items.</param>
/// <param name="Files">Their files.</param>
/// <param name="Bytes">Their size.</param>
/// <param name="MissingItems">Items marked missing.</param>
/// <param name="Drive">The library's drive, when it was read.</param>
public sealed record LibrarySizePoint(
    LibraryId LibraryId, string Library, DateTime TakenAtUtc, SizeRecordSource Source, int PresentItems, int Files, long Bytes, int MissingItems, DriveSpace? Drive);

/// <summary>One replaced film or episode.</summary>
/// <param name="DetectedAtUtc">When the scan found it (UTC).</param>
/// <param name="Library">The library's name.</param>
/// <param name="Title">The title.</param>
/// <param name="Kind">How it was found.</param>
/// <param name="OldPaths">The old files.</param>
/// <param name="NewPaths">The new files.</param>
/// <param name="OldBytes">The old size.</param>
/// <param name="NewBytes">The new size.</param>
/// <param name="OldCodec">The old video codec.</param>
/// <param name="NewCodec">The new video codec.</param>
/// <param name="FromEncode">Whether a finished Kinorascope encode of the film produced exactly the new size.</param>
public sealed record ReplacedFile(
    DateTime DetectedAtUtc, string Library, string Title, FileChangeKind Kind, IReadOnlyList<string> OldPaths, IReadOnlyList<string> NewPaths,
    long OldBytes, long NewBytes, string? OldCodec, string? NewCodec, bool FromEncode)
{
    /// <summary>Gets the space saved (negative when the new files are larger).</summary>
    public long SavedBytes => OldBytes - NewBytes;
}

/// <summary>The libraries' size history and the replaced films.</summary>
/// <param name="Records">Size records, oldest first.</param>
/// <param name="Replacements">Replaced films and episodes, newest first.</param>
/// <param name="LastScansUtc">Each library's last scan: a scan without changes adds no record, so the lines go on to it.</param>
public sealed record StorageHistory(IReadOnlyList<LibrarySizePoint> Records, IReadOnlyList<ReplacedFile> Replacements, IReadOnlyDictionary<LibraryId, DateTime>? LastScansUtc = null)
{
    /// <summary>Gets the space saved by all replacements.</summary>
    public long SavedBytes => Replacements.Sum(replacement => replacement.SavedBytes);

    /// <summary>Gets how many replacements came from Kinorascope encodes.</summary>
    public int FromEncodes => Replacements.Count(replacement => replacement.FromEncode);

    /// <summary>Gets when the history starts (the first record), or <see langword="null"/> without records.</summary>
    public DateTime? SinceUtc => Records.Count > 0 ? Records.Min(record => record.TakenAtUtc) : null;

    /// <summary>
    /// Gets the records where a library changed, oldest first (of scans that are the same only the first is kept): a
    /// record with the same titles, files and size as the library's previous one shows nothing new. The free space
    /// of the drives keeps every record (another library or other files on the drive change it).
    /// </summary>
    public IReadOnlyList<LibrarySizePoint> Changes =>
    [
        .. Records.GroupBy(record => record.LibraryId).SelectMany(library =>
        {
            LibrarySizePoint? previous = null;
            return library.OrderBy(record => record.TakenAtUtc).Where(record =>
            {
                var changed = previous is null || record.PresentItems != previous.PresentItems || record.Files != previous.Files || record.Bytes != previous.Bytes;
                previous = changed ? record : previous;
                return changed;
            }).ToList();
        }).OrderBy(record => record.TakenAtUtc),
    ];
}

/// <summary>
/// Makes the baseline of the size history once: every scanned library without records gets one from the catalogue as
/// it stands, dated its last scan — the state before any replacement. The drives' numbers of that day are unknown.
/// </summary>
/// <param name="libraries">Libraries.</param>
/// <param name="items">Items.</param>
/// <param name="history">Size history.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="logger">Logger.</param>
public sealed class RecordStorageBaselineHandler(
    ILibraryRepository libraries,
    IMediaItemRepository items,
    ILibraryHistoryRepository history,
    IUnitOfWork unitOfWork,
    ILogger<RecordStorageBaselineHandler> logger)
{
    /// <summary>Records the missing baselines.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of baselines made.</returns>
    public async Task<int> HandleAsync(CancellationToken cancellationToken)
    {
        var made = 0;
        foreach (var library in await libraries.GetAllAsync(cancellationToken).ConfigureAwait(false))
        {
            if (library.LastScannedAtUtc is not { } scanned || await history.HasSnapshotsAsync(library.Id, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            var snapshot = LibrarySizeSnapshot.Record(library.Id, scanned, SizeRecordSource.Baseline,
                await items.GetByLibraryAsync(library.Id, cancellationToken).ConfigureAwait(false), null);
            history.Add(snapshot);
            made++;
            logger.LogInformation("Size history of {Library} starts at its last scan {Scanned:u}: {Items} items, {Files} files, {Bytes:N0} bytes",
                library.Name, scanned, snapshot.PresentItems, snapshot.Files, snapshot.Bytes);
        }

        if (made > 0)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return made;
    }
}

/// <summary>Loads the size history and the replaced films; marks the replacements that came from Kinorascope encodes.</summary>
/// <param name="libraries">Libraries (names).</param>
/// <param name="history">Size history.</param>
/// <param name="encodes">Encode history.</param>
public sealed class GetStorageHistoryHandler(ILibraryRepository libraries, ILibraryHistoryRepository history, ITranscodeEntryRepository encodes)
{
    /// <summary>Loads the history.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The history.</returns>
    public async Task<StorageHistory> HandleAsync(CancellationToken cancellationToken)
    {
        var all = await libraries.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var names = all.ToDictionary(library => library.Id, library => library.Name);
        var scans = all.Where(library => library.LastScannedAtUtc is not null).ToDictionary(library => library.Id, library => library.LastScannedAtUtc!.Value);
        var finished = (await encodes.GetFinishedAsync(null, 100_000, cancellationToken).ConfigureAwait(false))
            .Where(entry => entry.Result is not null && entry.State is TranscodeState.Completed or TranscodeState.CompletedWithWarnings)
            .ToList();
        string Name(LibraryId id) => names.GetValueOrDefault(id) ?? "?";

        var records = (await history.GetSnapshotsAsync(cancellationToken).ConfigureAwait(false))
            .Select(record => new LibrarySizePoint(record.LibraryId, Name(record.LibraryId), record.TakenAtUtc, record.Source, record.PresentItems, record.Files,
                record.Bytes, record.MissingItems, record.Drive))
            .ToList();
        var replacements = (await history.GetChangesAsync(cancellationToken).ConfigureAwait(false))
            .Select(change => new ReplacedFile(change.DetectedAtUtc, Name(change.LibraryId), change.Title, change.Kind, change.OldPaths, change.NewPaths,
                change.OldBytes, change.NewBytes, change.OldCodec, change.NewCodec, IsFromEncode(change, finished)))
            .ToList();
        return new StorageHistory(records, replacements, scans);
    }

    /// <summary>
    /// Returns whether a finished encode produced exactly the new files' size — of the same item (old or new), or, when the item
    /// link is gone, of a source of exactly the old size.
    /// </summary>
    /// <param name="change">The replacement.</param>
    /// <param name="finished">The finished encodes.</param>
    /// <returns><see langword="true"/> when it came from an encode.</returns>
    internal static bool IsFromEncode(LibraryFileChange change, IReadOnlyList<TranscodeEntry> finished) =>
        finished.Any(entry => entry.Result!.OutputBytes == change.NewBytes &&
                              (entry.MediaItemId is { } id ? id == change.OldItemId || id == change.NewItemId : entry.SourceSizeBytes == change.OldBytes));
}
