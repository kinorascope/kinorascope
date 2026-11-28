using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Infrastructure.FileSystem;

namespace Kinorascope.Infrastructure.Storage;

/// <summary>
/// The data folder's <c>temp</c>: <c>encode\{entry}</c> (an encode's parts), <c>encode\{entry}-verify</c>,
/// <c>segments\{entry}</c>, <c>compare\{entry}</c> and anything else at its top. Removes only items inside <c>temp</c>, through the
/// guarded file system — the app's own files.
/// </summary>
/// <param name="dataFolder">Data folder.</param>
/// <param name="fileSystem">Guarded file system.</param>
public sealed class TempFileStore(IDataFolder dataFolder, GuardedFileSystem fileSystem) : ITempFileStore
{
    private const string VerifySuffix = "-verify";
    private static readonly Dictionary<string, TempItemKind> EntryFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["encode"] = TempItemKind.EncodeParts,
        ["segments"] = TempItemKind.TestSegments,
        ["compare"] = TempItemKind.CompareFrames,
    };

    /// <inheritdoc />
    public IReadOnlyList<TempItem> List()
    {
        var root = new DirectoryInfo(dataFolder.TempRoot);
        if (!root.Exists)
        {
            return [];
        }

        var items = new List<TempItem>();
        foreach (var top in root.EnumerateFileSystemInfos())
        {
            if (top is DirectoryInfo folder && EntryFolders.TryGetValue(folder.Name, out var kind))
            {
                foreach (var inner in folder.EnumerateFileSystemInfos())
                {
                    items.Add(inner is DirectoryInfo entryFolder ? EntryItem(entryFolder, kind) : Measure(inner, TempItemKind.Other, null));
                }
            }
            else
            {
                items.Add(Measure(top, TempItemKind.Other, null));
            }
        }

        return items;
    }

    /// <inheritdoc />
    public long Remove(TempItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataFolder.TempRoot));
        var path = Path.GetFullPath(item.Path);
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{item.Path} does not lie inside the temporary folder {root}.");
        }

        var bytes = Directory.Exists(path) ? Measure(new DirectoryInfo(path), item.Kind, item.EntryKey).Bytes : File.Exists(path) ? new FileInfo(path).Length : 0;
        if (Directory.Exists(path))
        {
            fileSystem.DeleteDirectoryIfExists(path);
        }
        else
        {
            fileSystem.DeleteFileIfExists(path);
        }

        return bytes;
    }

    private static TempItem EntryItem(DirectoryInfo folder, TempItemKind kind)
    {
        if (kind == TempItemKind.EncodeParts && folder.Name.EndsWith(VerifySuffix, StringComparison.OrdinalIgnoreCase))
        {
            return Measure(folder, TempItemKind.Verification, folder.Name[..^VerifySuffix.Length]);
        }

        return Measure(folder, kind, folder.Name);
    }

    private static TempItem Measure(FileSystemInfo info, TempItemKind kind, string? key)
    {
        if (info is not DirectoryInfo folder)
        {
            var file = (FileInfo)info;
            return new TempItem(file.FullName, kind, key, file.Length, file.LastWriteTimeUtc);
        }

        var bytes = 0L;
        var latest = folder.LastWriteTimeUtc;
        foreach (var file in folder.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            bytes += file.Length;
            if (file.LastWriteTimeUtc > latest)
            {
                latest = file.LastWriteTimeUtc;
            }
        }

        return new TempItem(folder.FullName, kind, key, bytes, latest);
    }
}
