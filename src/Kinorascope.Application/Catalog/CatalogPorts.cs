using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Catalog.Scanning;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Catalog;

/// <summary>Persistence of <see cref="Library"/> aggregates.</summary>
public interface ILibraryRepository
{
    /// <summary>Loads all libraries.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The libraries ordered by name.</returns>
    Task<IReadOnlyList<Library>> GetAllAsync(CancellationToken cancellationToken);

    /// <summary>Loads one library.</summary>
    /// <param name="id">The library id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The library, or <see langword="null"/>.</returns>
    Task<Library?> GetAsync(LibraryId id, CancellationToken cancellationToken);

    /// <summary>Adds a new library.</summary>
    /// <param name="library">The library.</param>
    void Add(Library library);

    /// <summary>Removes a library.</summary>
    /// <param name="library">The library.</param>
    void Remove(Library library);
}

/// <summary>The duplicate groups the user keeps as they are (<i>Keep all copies</i>).</summary>
public interface IDuplicateIgnoreRepository
{
    /// <summary>Loads every kept group.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The records.</returns>
    Task<IReadOnlyList<DuplicateIgnore>> GetAllAsync(CancellationToken cancellationToken);

    /// <summary>Adds a record.</summary>
    /// <param name="ignore">The record.</param>
    void Add(DuplicateIgnore ignore);

    /// <summary>Removes a record.</summary>
    /// <param name="ignore">The record.</param>
    void Remove(DuplicateIgnore ignore);
}

/// <summary>Persistence of <see cref="MediaItem"/> aggregates (with their files).</summary>
public interface IMediaItemRepository
{
    /// <summary>Loads one item with its files.</summary>
    /// <param name="id">The item id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The item, or <see langword="null"/>.</returns>
    Task<MediaItem?> GetAsync(MediaItemId id, CancellationToken cancellationToken);

    /// <summary>Loads all items of a library with their files (used to synchronise a scan).</summary>
    /// <param name="libraryId">The library id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items.</returns>
    Task<IReadOnlyList<MediaItem>> GetByLibraryAsync(LibraryId libraryId, CancellationToken cancellationToken);

    /// <summary>Adds new items.</summary>
    /// <param name="items">The items.</param>
    void AddRange(IEnumerable<MediaItem> items);

    /// <summary>Deletes all items of a library (and their analyses) directly in the database.</summary>
    /// <param name="libraryId">The library id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of deleted items.</returns>
    Task<int> DeleteByLibraryAsync(LibraryId libraryId, CancellationToken cancellationToken);

    /// <summary>Deletes the given items (and their analyses) directly in the database — only those still missing.</summary>
    /// <param name="itemIds">The items (a snapshot taken by the caller).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of deleted items.</returns>
    Task<int> DeleteMissingAsync(IReadOnlyCollection<MediaItemId> itemIds, CancellationToken cancellationToken);
}

/// <summary>Enumerates a library folder strictly read-only (Rule #1).</summary>
public interface IMediaFileScanner
{
    /// <summary>Returns whether the folder exists and is readable.</summary>
    /// <param name="path">Absolute folder path.</param>
    /// <returns><see langword="true"/> when the folder can be scanned.</returns>
    bool FolderExists(string path);

    /// <summary>Lists all files below the root, skipping excluded folders.</summary>
    /// <param name="rootPath">Library root.</param>
    /// <param name="options">Scan options of the library.</param>
    /// <param name="progress">Receives the number of files found so far.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The listing.</returns>
    Task<LibraryListing> ScanAsync(string rootPath, ScanOptions options, IProgress<int>? progress, CancellationToken cancellationToken);
}

/// <summary>Reads the technical profile of a media file (FFprobe).</summary>
public interface IMediaProbe
{
    /// <summary>Probes one file.</summary>
    /// <param name="filePath">Absolute path of the media file.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The profile, or an error.</returns>
    Task<Result<TechnicalProfile>> ProbeAsync(string filePath, CancellationToken cancellationToken);
}

/// <summary>Size records of the libraries and the replaced films — appended, never changed or deleted by the app.</summary>
public interface ILibraryHistoryRepository
{
    /// <summary>Returns whether a library has any size record.</summary>
    /// <param name="libraryId">The library.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when it has one.</returns>
    Task<bool> HasSnapshotsAsync(LibraryId libraryId, CancellationToken cancellationToken);

    /// <summary>Loads every size record, oldest first.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The records.</returns>
    Task<IReadOnlyList<LibrarySizeSnapshot>> GetSnapshotsAsync(CancellationToken cancellationToken);

    /// <summary>Loads a library's newest size record.</summary>
    /// <param name="libraryId">The library.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The record, or <see langword="null"/> without one.</returns>
    Task<LibrarySizeSnapshot?> GetLatestSnapshotAsync(LibraryId libraryId, CancellationToken cancellationToken);

    /// <summary>Loads every replaced film or episode, newest first.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The records.</returns>
    Task<IReadOnlyList<LibraryFileChange>> GetChangesAsync(CancellationToken cancellationToken);

    /// <summary>Adds a size record (saved with the unit of work).</summary>
    /// <param name="snapshot">The record.</param>
    void Add(LibrarySizeSnapshot snapshot);

    /// <summary>Adds a replaced film or episode (saved with the unit of work).</summary>
    /// <param name="change">The record.</param>
    void Add(LibraryFileChange change);
}

/// <summary>Reads a drive's size and free space (metadata only — nothing is written, Rule #1).</summary>
public interface IDriveSpaceReader
{
    /// <summary>Reads the drive a path is on.</summary>
    /// <param name="path">A path on the drive (e.g. a library root).</param>
    /// <returns>The drive's numbers, or <see langword="null"/> when the drive is not ready or cannot be read.</returns>
    DriveSpace? Read(string path);
}
