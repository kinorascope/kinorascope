using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Usage;

namespace Kinorascope.Application.Analysis.Dataset;

/// <summary>Everything recorded about one media item, as read for the analysis dataset.</summary>
/// <param name="Item">The media item with its files and technical facts.</param>
/// <param name="LibraryName">Name of the library.</param>
/// <param name="LibraryKind">Kind of the library.</param>
/// <param name="Analysis">The current quality analysis (the one the item's summary points to), if any.</param>
/// <param name="History">All analyses of the item (any status), including the current one.</param>
/// <param name="Calls">All AI calls made for the item (any analysis), oldest first.</param>
public sealed record DatasetSourceItem(
    MediaItem Item,
    string LibraryName,
    LibraryKind LibraryKind,
    QualityAnalysis? Analysis,
    IReadOnlyList<QualityAnalysis> History,
    IReadOnlyList<AiUsageRecord> Calls);

/// <summary>Reads the recorded analysis data per item, read-only and in pages (implemented by Persistence).</summary>
public interface IAnalysisDatasetSource
{
    /// <summary>Streams the items of one library.</summary>
    /// <param name="libraryId">The library.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items.</returns>
    IAsyncEnumerable<DatasetSourceItem> ReadAsync(LibraryId libraryId, CancellationToken cancellationToken);
}

/// <summary>Creates export folders under <c>&lt;DataFolder&gt;\exports</c> (implemented by Infrastructure, guarded writes).</summary>
public interface IExportWriter
{
    /// <summary>Creates a new, empty export folder.</summary>
    /// <param name="folderName">Folder name (a single path segment).</param>
    /// <returns>The folder.</returns>
    IExportFolder CreateFolder(string folderName);
}

/// <summary>An export folder in which text files are created.</summary>
public interface IExportFolder
{
    /// <summary>Gets the absolute path of the folder.</summary>
    string AbsolutePath { get; }

    /// <summary>Creates a UTF-8 text file in the folder; the caller disposes the writer.</summary>
    /// <param name="fileName">File name (a single path segment).</param>
    /// <param name="byteOrderMark">Write a UTF-8 BOM (Excel needs it to read the text as UTF-8; machine formats do not).</param>
    /// <returns>The writer.</returns>
    TextWriter CreateText(string fileName, bool byteOrderMark = false);

    /// <summary>Copies a file from the data folder (e.g. a thumbnail) into a sub-folder of the export folder.</summary>
    /// <param name="sourcePath">Absolute source path (inside the data folder).</param>
    /// <param name="subfolder">Sub-folder name (a single path segment).</param>
    /// <param name="fileName">Target file name (a single path segment).</param>
    /// <returns>The relative path inside the export folder, with forward slashes (for HTML links).</returns>
    string CopyInto(string sourcePath, string subfolder, string fileName);
}
