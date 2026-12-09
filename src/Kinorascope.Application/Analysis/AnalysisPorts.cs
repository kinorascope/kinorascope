using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Analysis;

/// <summary>Persistence of <see cref="QualityAnalysis"/> aggregates.</summary>
public interface IQualityAnalysisRepository
{
    /// <summary>Loads the current (latest, not superseded) analysis of an item.</summary>
    /// <param name="mediaItemId">The item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The analysis, or <see langword="null"/>.</returns>
    Task<QualityAnalysis?> GetCurrentAsync(MediaItemId mediaItemId, CancellationToken cancellationToken);

    /// <summary>Loads one analysis by id (e.g. the one an item's quality summary points to).</summary>
    /// <param name="id">The analysis id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The analysis, or <see langword="null"/>.</returns>
    Task<QualityAnalysis?> GetAsync(QualityAnalysisId id, CancellationToken cancellationToken);

    /// <summary>Loads all analyses of an item, newest first.</summary>
    /// <param name="mediaItemId">The item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The history.</returns>
    Task<IReadOnlyList<QualityAnalysis>> GetHistoryAsync(MediaItemId mediaItemId, CancellationToken cancellationToken);

    /// <summary>Returns how many analyses exist for an item (used as the next frame roll).</summary>
    /// <param name="mediaItemId">The item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The count.</returns>
    Task<int> CountAsync(MediaItemId mediaItemId, CancellationToken cancellationToken);

    /// <summary>Adds a new analysis.</summary>
    /// <param name="analysis">The analysis.</param>
    void Add(QualityAnalysis analysis);

    /// <summary>Removes an analysis with its frames' records and AI verdicts (the user's re-roll; the images go through the frame store).</summary>
    /// <param name="analysis">The analysis.</param>
    void Remove(QualityAnalysis analysis);
}

/// <summary>Paths of one image set in the frame store.</summary>
/// <param name="ImageRelativePath">Native image, relative to the frame store.</param>
/// <param name="ImageAbsolutePath">Native image, absolute.</param>
/// <param name="AiImageRelativePath">Downscaled AI image, relative.</param>
/// <param name="AiImageAbsolutePath">Downscaled AI image, absolute.</param>
/// <param name="ThumbnailRelativePath">Thumbnail, relative.</param>
/// <param name="ThumbnailAbsolutePath">Thumbnail, absolute.</param>
public sealed record FramePaths(
    string ImageRelativePath,
    string ImageAbsolutePath,
    string AiImageRelativePath,
    string AiImageAbsolutePath,
    string ThumbnailRelativePath,
    string ThumbnailAbsolutePath);

/// <summary>The indexed frame store in the data folder. Never writes inside a library.</summary>
public interface IFrameStore
{
    /// <summary>Plans the paths of one image set and creates its folders.</summary>
    /// <param name="libraryId">Library.</param>
    /// <param name="mediaItemId">Item.</param>
    /// <param name="analysisId">Analysis.</param>
    /// <param name="kind">Sampled frame or native crop.</param>
    /// <param name="index">1-based index.</param>
    /// <param name="partNumber">Part number of the source file.</param>
    /// <param name="timestamp">Position in the source file.</param>
    /// <returns>The paths.</returns>
    FramePaths Plan(LibraryId libraryId, MediaItemId mediaItemId, QualityAnalysisId analysisId, FrameKind kind, int index, int partNumber, TimeSpan timestamp);

    /// <summary>Converts a frame-store-relative path to an absolute path.</summary>
    /// <param name="relativePath">Relative path.</param>
    /// <returns>Absolute path.</returns>
    string ToAbsolutePath(string relativePath);

    /// <summary>Deletes one image set (e.g. a rejected black frame).</summary>
    /// <param name="paths">The paths returned by <see cref="Plan"/>.</param>
    void Delete(FramePaths paths);

    /// <summary>Deletes the images of one analysis.</summary>
    /// <param name="libraryId">Library.</param>
    /// <param name="mediaItemId">Item.</param>
    /// <param name="analysisId">Analysis.</param>
    void DeleteAnalysis(LibraryId libraryId, MediaItemId mediaItemId, QualityAnalysisId analysisId);

    /// <summary>Deletes all images of a library.</summary>
    /// <param name="libraryId">Library.</param>
    void DeleteLibrary(LibraryId libraryId);

    /// <summary>Deletes every frame folder of an item.</summary>
    /// <param name="libraryId">Library.</param>
    /// <param name="mediaItemId">Item.</param>
    void DeleteItem(LibraryId libraryId, MediaItemId mediaItemId);

    /// <summary>Returns whether the frame folder of an analysis still exists.</summary>
    /// <param name="libraryId">Library.</param>
    /// <param name="mediaItemId">Item.</param>
    /// <param name="analysisId">Analysis.</param>
    /// <returns><see langword="true"/> when frames of the analysis are stored.</returns>
    bool HasAnalysisFrames(LibraryId libraryId, MediaItemId mediaItemId, QualityAnalysisId analysisId);

    /// <summary>Lists the analysis folders stored for a library (to find folders no record points to).</summary>
    /// <param name="libraryId">Library.</param>
    /// <returns>Item and analysis of every folder.</returns>
    IReadOnlyList<(MediaItemId ItemId, QualityAnalysisId AnalysisId)> ListAnalysisFolders(LibraryId libraryId);

    /// <summary>Returns the disk usage of a library's images in bytes.</summary>
    /// <param name="libraryId">Library.</param>
    /// <returns>Bytes.</returns>
    long GetLibraryUsageBytes(LibraryId libraryId);
}

/// <summary>What to capture.</summary>
/// <param name="SourcePath">Absolute path of the media file (read only).</param>
/// <param name="Timestamp">Position in the file.</param>
/// <param name="Kind">Sampled frame or native crop.</param>
/// <param name="Video">Video stream information (decides tonemapping).</param>
/// <param name="Paths">Output paths in the frame store.</param>
/// <param name="AiMaxImageEdge">Maximum long edge of the AI image.</param>
/// <param name="ThumbnailWidth">Thumbnail width.</param>
/// <param name="NativeCropSize">Crop size for native crops.</param>
/// <param name="CropAt">Where a native crop starts in the frame (as displayed), or <see langword="null"/> for the middle.</param>
public sealed record FrameCaptureRequest(
    string SourcePath,
    TimeSpan Timestamp,
    FrameKind Kind,
    VideoStreamInfo Video,
    FramePaths Paths,
    int AiMaxImageEdge,
    int ThumbnailWidth,
    int NativeCropSize,
    CropOffset? CropAt = null);

/// <summary>Result of one capture.</summary>
/// <param name="Width">Width of the stored native image.</param>
/// <param name="Height">Height of the stored native image.</param>
/// <param name="Metrics">Local metrics (after tonemapping).</param>
/// <param name="TonemapMethod">HDR conversion used.</param>
/// <param name="AiImageCreated"><see langword="true"/> when a separate downscaled AI image was written.</param>
/// <param name="SeekMode">How FFmpeg reached the position (hybrid after a "no keyframe" warning).</param>
public sealed record CapturedFrame(
    int Width, int Height, FrameMetrics Metrics, TonemapMethod TonemapMethod, bool AiImageCreated, FrameSeekMode SeekMode = FrameSeekMode.Fast);

/// <summary>Captures frames with FFmpeg: fast seek, tonemapping, thumbnails, metrics.</summary>
public interface IFrameCaptureService
{
    /// <summary>Captures one image set.</summary>
    /// <param name="request">What to capture.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The captured frame, or an error.</returns>
    Task<Result<CapturedFrame>> CaptureAsync(FrameCaptureRequest request, CancellationToken cancellationToken);

    /// <summary>Measures where a captured frame shows detail: its gradient strength per cell of about 32 × 32 pixels.</summary>
    /// <param name="imageAbsolutePath">The captured frame's full-size image in the frame store.</param>
    /// <param name="width">The image's width.</param>
    /// <param name="height">The image's height.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The map, or an error.</returns>
    Task<Result<DetailMap>> MeasureDetailAsync(string imageAbsolutePath, int width, int height, CancellationToken cancellationToken);
}
