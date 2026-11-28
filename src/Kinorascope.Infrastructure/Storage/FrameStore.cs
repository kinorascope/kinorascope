using System.Globalization;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Common;
using Kinorascope.Infrastructure.FileSystem;

namespace Kinorascope.Infrastructure.Storage;

/// <summary>
/// The indexed frame store: <c>frames\&lt;library&gt;\&lt;item&gt;\&lt;analysis&gt;\f&lt;index&gt;_&lt;part&gt;_&lt;ms&gt;.jpg</c>
/// with <c>ai\</c> and <c>thumbs\</c> subfolders. Every path is validated by the guarded file system.
/// </summary>
/// <param name="dataFolder">Data folder.</param>
/// <param name="fileSystem">Guarded file system.</param>
public sealed class FrameStore(IDataFolder dataFolder, GuardedFileSystem fileSystem) : IFrameStore
{
    /// <inheritdoc />
    public FramePaths Plan(LibraryId libraryId, MediaItemId mediaItemId, QualityAnalysisId analysisId, FrameKind kind, int index, int partNumber, TimeSpan timestamp)
    {
        var folder = Path.Combine(libraryId.Value.ToString("N"), mediaItemId.Value.ToString("N"), analysisId.Value.ToString("N"));
        var prefix = kind == FrameKind.NativeCrop ? "crop" : "f";
        var name = string.Create(CultureInfo.InvariantCulture, $"{prefix}{index}_{partNumber}_{(long)timestamp.TotalMilliseconds}.jpg");

        var image = Path.Combine(folder, name);
        var ai = Path.Combine(folder, "ai", name);
        var thumbnail = Path.Combine(folder, "thumbs", name);
        var paths = new FramePaths(image, ToAbsolutePath(image), ai, ToAbsolutePath(ai), thumbnail, ToAbsolutePath(thumbnail));

        // The AI copy folder is prepared by the capture service only when a downscaled copy is actually written.
        fileSystem.PrepareExternalOutput(paths.ImageAbsolutePath);
        fileSystem.PrepareExternalOutput(paths.ThumbnailAbsolutePath);
        return paths;
    }

    /// <inheritdoc />
    public string ToAbsolutePath(string relativePath) => Path.Combine(dataFolder.FramesRoot, relativePath);

    /// <inheritdoc />
    public void Delete(FramePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        fileSystem.DeleteFileIfExists(paths.ImageAbsolutePath);
        fileSystem.DeleteFileIfExists(paths.AiImageAbsolutePath);
        fileSystem.DeleteFileIfExists(paths.ThumbnailAbsolutePath);
    }

    /// <inheritdoc />
    public void DeleteAnalysis(LibraryId libraryId, MediaItemId mediaItemId, QualityAnalysisId analysisId) =>
        fileSystem.DeleteDirectoryIfExists(Path.Combine(
            dataFolder.FramesRoot, libraryId.Value.ToString("N"), mediaItemId.Value.ToString("N"), analysisId.Value.ToString("N")));

    /// <inheritdoc />
    public void DeleteLibrary(LibraryId libraryId) =>
        fileSystem.DeleteDirectoryIfExists(Path.Combine(dataFolder.FramesRoot, libraryId.Value.ToString("N")));

    /// <inheritdoc />
    public void DeleteItem(LibraryId libraryId, MediaItemId mediaItemId) =>
        fileSystem.DeleteDirectoryIfExists(Path.Combine(dataFolder.FramesRoot, libraryId.Value.ToString("N"), mediaItemId.Value.ToString("N")));

    /// <inheritdoc />
    public bool HasAnalysisFrames(LibraryId libraryId, MediaItemId mediaItemId, QualityAnalysisId analysisId) =>
        Directory.Exists(Path.Combine(dataFolder.FramesRoot, libraryId.Value.ToString("N"), mediaItemId.Value.ToString("N"), analysisId.Value.ToString("N")));

    /// <inheritdoc />
    public IReadOnlyList<(MediaItemId ItemId, QualityAnalysisId AnalysisId)> ListAnalysisFolders(LibraryId libraryId)
    {
        var root = new DirectoryInfo(Path.Combine(dataFolder.FramesRoot, libraryId.Value.ToString("N")));
        if (!root.Exists)
        {
            return [];
        }

        var result = new List<(MediaItemId, QualityAnalysisId)>();
        foreach (var itemFolder in root.EnumerateDirectories())
        {
            if (!Guid.TryParseExact(itemFolder.Name, "N", out var itemGuid))
            {
                continue;
            }

            foreach (var analysisFolder in itemFolder.EnumerateDirectories())
            {
                if (Guid.TryParseExact(analysisFolder.Name, "N", out var analysisGuid))
                {
                    result.Add((new MediaItemId(itemGuid), new QualityAnalysisId(analysisGuid)));
                }
            }
        }

        return result;
    }

    /// <inheritdoc />
    public long GetLibraryUsageBytes(LibraryId libraryId)
    {
        var folder = Path.Combine(dataFolder.FramesRoot, libraryId.Value.ToString("N"));
        return Directory.Exists(folder)
            ? new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length)
            : 0;
    }
}
