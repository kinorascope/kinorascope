using Microsoft.Extensions.Logging;
using Kinorascope.Application.Catalog;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Catalog.Scanning;

namespace Kinorascope.Infrastructure.FileSystem;

/// <summary>
/// Lists a library folder strictly read-only (Rule #1): only directory enumeration and file metadata, never opening
/// a file. Excluded folders (Plex extras) are skipped together with their content and counted.
/// </summary>
/// <param name="logger">Logger.</param>
public sealed class FileSystemMediaScanner(ILogger<FileSystemMediaScanner> logger) : IMediaFileScanner
{
    private const int ProgressInterval = 250;

    private static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.System | FileAttributes.ReparsePoint,
        ReturnSpecialDirectories = false,
    };

    /// <inheritdoc />
    public bool FolderExists(string path) => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);

    /// <inheritdoc />
    public Task<LibraryListing> ScanAsync(string rootPath, ScanOptions options, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rootPath);
        ArgumentNullException.ThrowIfNull(options);
        return Task.Run(() => Scan(rootPath, options, progress, cancellationToken), cancellationToken);
    }

    private LibraryListing Scan(string rootPath, ScanOptions options, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        var files = new List<ScannedFile>();
        var skipped = new List<SkippedFolder>();
        var inaccessible = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            try
            {
                foreach (var subdirectory in Directory.EnumerateDirectories(directory, "*", Options))
                {
                    var name = Path.GetFileName(subdirectory);
                    if (options.IsExcludedFolder(name))
                    {
                        skipped.Add(new SkippedFolder(Path.GetRelativePath(root, subdirectory), CountVideos(subdirectory, options)));
                        continue;
                    }

                    pending.Push(subdirectory);
                }

                foreach (var path in Directory.EnumerateFiles(directory, "*", Options))
                {
                    var info = new FileInfo(path);
                    files.Add(new ScannedFile(Path.GetRelativePath(root, path), info.Length, info.LastWriteTimeUtc));
                    if (files.Count % ProgressInterval == 0)
                    {
                        progress?.Report(files.Count);
                    }
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                inaccessible.Add(directory);
                logger.LogWarning(ex, "Cannot read {Directory}", directory);
            }
        }

        progress?.Report(files.Count);
        logger.LogDebug("Listed {FileCount} files under {Root}; {SkippedCount} excluded folders", files.Count, root, skipped.Count);
        return new LibraryListing(files, skipped, inaccessible);
    }

    private static int CountVideos(string directory, ScanOptions options)
    {
        try
        {
            return Directory
                .EnumerateFiles(directory, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .Count(options.IsVideoFile);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return 0;
        }
    }
}
