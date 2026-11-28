using System.Text;
using Kinorascope.Application.Abstractions;

namespace Kinorascope.Infrastructure.FileSystem;

/// <summary>
/// The only place in the code base that mutates the file system (Rule #1: the libraries are only read; enforced by the architecture
/// test <c>ReadOnlyLibraryRuleTests</c>). Every target path is validated by the <see cref="IReadOnlyLibraryGuard"/>
/// before anything is written, moved or deleted.
/// </summary>
/// <param name="guard">The read-only library guard.</param>
public sealed class GuardedFileSystem(IReadOnlyLibraryGuard guard)
{
    /// <summary>Creates a directory (and its parents).</summary>
    /// <param name="path">Absolute directory path.</param>
    public void CreateDirectory(string path)
    {
        guard.EnsureWriteAllowed(path);
        Directory.CreateDirectory(path);
    }

    /// <summary>Creates the parent directory of a file path.</summary>
    /// <param name="filePath">Absolute file path.</param>
    public void EnsureParentDirectory(string filePath)
    {
        var parent = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(parent))
        {
            CreateDirectory(parent);
        }
    }

    /// <summary>Writes text atomically: to a temporary file next to the target, then replaces the target.</summary>
    /// <param name="path">Absolute target path.</param>
    /// <param name="content">Text content (UTF-8, no BOM).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task WriteAllTextAtomicAsync(string path, string content, CancellationToken cancellationToken)
    {
        guard.EnsureWriteAllowed(path);
        EnsureParentDirectory(path);
        var temporary = path + ".tmp";
        guard.EnsureWriteAllowed(temporary);
        await File.WriteAllTextAsync(temporary, content, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>
    /// Creates (or truncates) a UTF-8 text file (no BOM) for streaming output after the guard check — used for exports;
    /// the caller disposes the writer.
    /// </summary>
    /// <param name="path">Absolute file path (inside the data folder).</param>
    /// <param name="byteOrderMark">Write a UTF-8 byte order mark (for files opened in Excel).</param>
    /// <returns>The writer.</returns>
    public TextWriter CreateTextFile(string path, bool byteOrderMark = false)
    {
        guard.EnsureWriteAllowed(path);
        EnsureParentDirectory(path);
        var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 64 * 1024, useAsync: true);
        return new StreamWriter(stream, new UTF8Encoding(byteOrderMark)) { NewLine = "\n" };
    }

    /// <summary>
    /// Opens a UTF-8 text file for appending (created when missing) — the log of an encode, which the encode monitor reads while it
    /// is written (shared for reading); the caller disposes the writer.
    /// </summary>
    /// <param name="path">Absolute file path (inside the data folder).</param>
    /// <returns>The writer (auto-flushed).</returns>
    public TextWriter AppendTextFile(string path)
    {
        guard.EnsureWriteAllowed(path);
        EnsureParentDirectory(path);
        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 16 * 1024);
        return new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
    }

    /// <summary>
    /// Opens a lock file exclusively (no sharing). The operating system releases it when the handle is disposed or the
    /// process ends, so a crash never leaves a stale lock.
    /// </summary>
    /// <param name="path">Absolute lock file path (inside the data folder).</param>
    /// <returns>The open handle, or <see langword="null"/> when another process holds the lock.</returns>
    public IDisposable? TryOpenExclusiveLock(string path)
    {
        guard.EnsureWriteAllowed(path);
        EnsureParentDirectory(path);
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>Creates (or truncates) a binary file for streaming output after the guard check — used for downloads.</summary>
    /// <param name="path">Absolute file path (inside the data folder).</param>
    /// <returns>The stream; the caller disposes it.</returns>
    public Stream CreateBinaryFile(string path)
    {
        guard.EnsureWriteAllowed(path);
        EnsureParentDirectory(path);
        return new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 256 * 1024, useAsync: true);
    }

    /// <summary>
    /// Unpacks a zip archive into a new folder (helper tools). Every entry's target is checked by the guard and must stay
    /// inside the folder (no "zip slip"); existing files are never overwritten.
    /// </summary>
    /// <param name="zipPath">The archive.</param>
    /// <param name="targetFolder">Absolute target folder (inside the data folder).</param>
    public void ExtractZip(string zipPath, string targetFolder)
    {
        guard.EnsureWriteAllowed(targetFolder);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetFolder)) + Path.DirectorySeparatorChar;
        using var archive = System.IO.Compression.ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            var target = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException($"The archive entry '{entry.FullName}' would leave the target folder.");
            }

            guard.EnsureWriteAllowed(target);
            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(target);
                continue;
            }

            EnsureParentDirectory(target);
            using var input = entry.Open();
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
        }
    }

    /// <summary>Renames a file the app wrote itself (e.g. a finished <c>.partial.mkv</c> encode to its final name).</summary>
    /// <param name="sourcePath">Absolute path of the app's own file.</param>
    /// <param name="targetPath">Absolute new path; an existing file is not overwritten.</param>
    public void MoveOwnFile(string sourcePath, string targetPath)
    {
        guard.EnsureWriteAllowed(sourcePath);
        guard.EnsureWriteAllowed(targetPath);
        File.Move(sourcePath, targetPath, overwrite: false);
    }

    /// <summary>
    /// Changes a library file's extension — the one write into a library, after the user confirmed that file.
    /// The guard allows nothing else: same folder, same name, video extensions only, never over an existing file.
    /// </summary>
    /// <param name="sourcePath">The file now.</param>
    /// <param name="targetPath">The file with its new extension.</param>
    public void ChangeExtension(string sourcePath, string targetPath)
    {
        guard.EnsureExtensionChangeAllowed(sourcePath, targetPath);
        File.Move(sourcePath, targetPath, overwrite: false);
    }

    /// <summary>Copies a file to a target inside the data folder (the source is only read).</summary>
    /// <param name="sourcePath">Absolute source path.</param>
    /// <param name="targetPath">Absolute target path.</param>
    public void CopyFile(string sourcePath, string targetPath)
    {
        guard.EnsureWriteAllowed(targetPath);
        EnsureParentDirectory(targetPath);
        File.Copy(sourcePath, targetPath, overwrite: true);
    }

    /// <summary>Deletes a file if it exists.</summary>
    /// <param name="path">Absolute file path.</param>
    public void DeleteFileIfExists(string path)
    {
        guard.EnsureWriteAllowed(path);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    /// <summary>Deletes a directory and its content if it exists.</summary>
    /// <param name="path">Absolute directory path.</param>
    public void DeleteDirectoryIfExists(string path)
    {
        guard.EnsureWriteAllowed(path);
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    /// <summary>
    /// Validates a path that an external tool (FFmpeg) will write to. The tool itself writes the file; this method
    /// makes sure that the target is allowed and that its folder exists.
    /// </summary>
    /// <param name="path">Absolute output path.</param>
    public void PrepareExternalOutput(string path)
    {
        guard.EnsureWriteAllowed(path);
        EnsureParentDirectory(path);
    }
}
