namespace Kinorascope.Application.Abstractions;

/// <summary>Provides the current time. Abstracted so that tests and the quota guard are deterministic.</summary>
public interface IClock
{
    /// <summary>Gets the current time in UTC.</summary>
    DateTime UtcNow { get; }
}

/// <summary>Commits the changes of one operation (one EF Core context per DI scope).</summary>
public interface IUnitOfWork
{
    /// <summary>Persists all tracked changes.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of written rows.</returns>
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>Detaches all tracked entities (keeps memory flat during long batch operations).</summary>
    void ClearTracking();
}

/// <summary>
/// Locations inside the data folder (chosen at the first start). Every path the application
/// writes to lives here — never inside a library (the libraries are only read).
/// </summary>
public interface IDataFolder
{
    /// <summary>Gets the root of the data folder.</summary>
    string Root { get; }

    /// <summary>Gets the SQLite database file path (<c>catalog.db3</c>).</summary>
    string DatabasePath { get; }

    /// <summary>Gets the root of the frame store.</summary>
    string FramesRoot { get; }

    /// <summary>Gets the log folder.</summary>
    string LogsRoot { get; }

    /// <summary>Gets the export folder.</summary>
    string ExportsRoot { get; }

    /// <summary>Gets the empty working directory used for Claude CLI calls.</summary>
    string CliWorkingDirectory { get; }

    /// <summary>Gets the folder for short-lived per-call working files (e.g. FFmpeg metrics files).</summary>
    string TempRoot { get; }

    /// <summary>Gets the folder of helper tools downloaded by the app (dovi_tool, hdr10plus_tool, …).</summary>
    string ToolsRoot { get; }

    /// <summary>Gets the folder of the database's backups (a copy before every migration of an existing database).</summary>
    string BackupsRoot { get; }
}

/// <summary>
/// Rule #1: rejects any write target inside a registered library root. Adapters call it before every
/// file-system mutation; it fails closed.
/// </summary>
public interface IReadOnlyLibraryGuard
{
    /// <summary>Replaces the set of protected library roots.</summary>
    /// <param name="libraryRoots">Absolute library root folders.</param>
    void SetLibraryRoots(IEnumerable<string> libraryRoots);

    /// <summary>Returns whether a path lies inside any protected library.</summary>
    /// <param name="path">Absolute path.</param>
    /// <returns><see langword="true"/> when the path is protected.</returns>
    bool IsInsideLibrary(string path);

    /// <summary>Throws when a write to the path is not allowed.</summary>
    /// <param name="path">Absolute target path.</param>
    /// <exception cref="ReadOnlyLibraryViolationException">The path is inside a library or not absolute.</exception>
    void EnsureWriteAllowed(string path);

    /// <summary>
    /// Throws unless renaming <paramref name="sourcePath"/> to <paramref name="targetPath"/> only changes the file's extension to another
    /// video extension in the same folder, the source exists and the target does not — the one write into a library, after the user
    /// confirmed that file.
    /// </summary>
    /// <param name="sourcePath">The file now.</param>
    /// <param name="targetPath">The file with its new extension.</param>
    /// <exception cref="ReadOnlyLibraryViolationException">Anything but an extension change.</exception>
    void EnsureExtensionChangeAllowed(string sourcePath, string targetPath);
}

/// <summary>Thrown when code attempts to write inside a media library (Rule #1). Indicates a bug — never caught silently.</summary>
public sealed class ReadOnlyLibraryViolationException : InvalidOperationException
{
    /// <summary>Initializes a new instance of the <see cref="ReadOnlyLibraryViolationException"/> class.</summary>
    public ReadOnlyLibraryViolationException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ReadOnlyLibraryViolationException"/> class.</summary>
    /// <param name="message">Description including the rejected path.</param>
    public ReadOnlyLibraryViolationException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ReadOnlyLibraryViolationException"/> class.</summary>
    /// <param name="message">Description including the rejected path.</param>
    /// <param name="innerException">The underlying exception.</param>
    public ReadOnlyLibraryViolationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Limits concurrent reads per physical disk so HDDs are not thrashed.</summary>
public interface IDiskConcurrencyLimiter
{
    /// <summary>Waits for a read slot on the physical disk that holds <paramref name="path"/>.</summary>
    /// <param name="path">Absolute path of the file to read.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A lease that frees the slot when disposed.</returns>
    Task<IDisposable> AcquireAsync(string path, CancellationToken cancellationToken);
}
