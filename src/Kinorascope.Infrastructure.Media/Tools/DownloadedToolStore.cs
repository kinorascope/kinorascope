using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Transcoding;
using Kinorascope.Infrastructure.FileSystem;

namespace Kinorascope.Infrastructure.Media.Tools;

/// <summary>
/// The data folder's <c>tools</c>: one folder per downloaded release (<c>ffmpeg-9.1</c>, <c>mkvtoolnix-103.0</c> …). Lists the folders
/// directly inside it with their sizes and removes only such a folder, through the guarded file system — the app's own files; tools the
/// user installed elsewhere are never listed.
/// </summary>
/// <param name="dataFolder">Data folder.</param>
/// <param name="fileSystem">Guarded file system.</param>
public sealed class DownloadedToolStore(IDataFolder dataFolder, GuardedFileSystem fileSystem) : IDownloadedToolStore
{
    /// <inheritdoc />
    public IReadOnlyList<DownloadedToolFolder> List()
    {
        var root = new DirectoryInfo(dataFolder.ToolsRoot);
        if (!root.Exists)
        {
            return [];
        }

        return [.. root.EnumerateDirectories()
            .Select(Measure)
            .OrderBy(folder => folder.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <inheritdoc />
    public long Remove(DownloadedToolFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataFolder.ToolsRoot));
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Path));
        if (!string.Equals(Path.GetDirectoryName(path), root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{folder.Path} is not a folder directly inside the tools folder {root}.");
        }

        if (!Directory.Exists(path))
        {
            return 0;
        }

        var bytes = Measure(new DirectoryInfo(path)).Bytes;
        fileSystem.DeleteDirectoryIfExists(path);
        return bytes;
    }

    /// <summary>Tells which tool a folder of the tools folder holds, by the prefix the app names it with.</summary>
    /// <param name="name">Folder name.</param>
    /// <returns>The tool, or <see langword="null"/>.</returns>
    internal static HelperTool? ToolOf(string name) => Enum.GetValues<HelperTool>()
        .Where(tool => name.StartsWith(HelperToolLocator.FolderName(tool) + "-", StringComparison.OrdinalIgnoreCase))
        .Select(tool => (HelperTool?)tool)
        .FirstOrDefault();

    private static DownloadedToolFolder Measure(DirectoryInfo folder)
    {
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

        return new DownloadedToolFolder(folder.FullName, folder.Name, ToolOf(folder.Name), bytes, latest);
    }
}
