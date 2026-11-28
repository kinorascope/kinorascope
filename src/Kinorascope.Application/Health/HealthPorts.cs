using System.Globalization;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Health;

namespace Kinorascope.Application.Health;

/// <summary>A present media file as the health check sees it.</summary>
/// <param name="FileId">The media file.</param>
/// <param name="ItemId">Its item.</param>
/// <param name="LibraryId">Its library.</param>
/// <param name="LibraryName">The library's name.</param>
/// <param name="Kind">Film or episode.</param>
/// <param name="DisplayTitle">Title (year), or the show with the episode code.</param>
/// <param name="Title">The film's title, or the show's.</param>
/// <param name="Year">The film's year, or the show's.</param>
/// <param name="Season">The episode's season.</param>
/// <param name="Episode">The episode's number.</param>
/// <param name="EpisodeEnd">The last number of a double episode.</param>
/// <param name="Path">Absolute path.</param>
/// <param name="RelativePath">Path relative to the library root.</param>
/// <param name="SizeBytes">Size the catalogue knows.</param>
/// <param name="LastWriteUtc">Last write the catalogue knows.</param>
/// <param name="VideoCodec">The video codec the catalogue knows.</param>
/// <param name="PartNumber">The file's place among its film's files in part order (CD1 = 1).</param>
/// <param name="PartCount">The film's number of files (1 = one file; an episode is always 1).</param>
public sealed record HealthFile(
    MediaFileId FileId,
    MediaItemId ItemId,
    LibraryId LibraryId,
    string LibraryName,
    MediaItemKind Kind,
    string DisplayTitle,
    string Title,
    int? Year,
    int? Season,
    int? Episode,
    int? EpisodeEnd,
    string Path,
    string RelativePath,
    long SizeBytes,
    DateTime LastWriteUtc,
    string? VideoCodec,
    int PartNumber = 1,
    int PartCount = 1)
{
    /// <summary>Gets a value indicating whether the file is one part of a film split into several files.</summary>
    public bool IsPart => PartCount > 1;

    /// <summary>Gets the title with the part's number (<c>Tessaly Point (2001) 2/2</c>) for the progress — the page words it itself.</summary>
    public string ProgressTitle => IsPart ? string.Create(CultureInfo.InvariantCulture, $"{DisplayTitle} {PartNumber}/{PartCount}") : DisplayTitle;
}

/// <summary>What one check of one file is asked to do.</summary>
/// <param name="Path">Absolute path (only read).</param>
/// <param name="ExpectedMinutes">TMDB's runtime, when known.</param>
/// <param name="IsEpisode">Whether the file is an episode.</param>
/// <param name="Level">Quick (samples) or full (the whole file decoded as well).</param>
public sealed record HealthCheckRequest(string Path, double? ExpectedMinutes, bool IsEpisode, HealthCheckLevel Level);

/// <summary>The present media files of the catalogue for the health check (read model).</summary>
public interface IHealthFileReadModel
{
    /// <summary>Loads every present media file, or the files of one item.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="item">One item only, or <see langword="null"/> for all.</param>
    /// <returns>The files.</returns>
    Task<IReadOnlyList<HealthFile>> GetFilesAsync(CancellationToken cancellationToken, MediaItemId? item = null);
}

/// <summary>
/// Measures one media file: structure, zero blocks, stream ends, decode samples with audio, optionally the whole
/// decode. Only reads the file. Throws <see cref="IOException"/> when the file cannot be read and <see cref="InvalidOperationException"/>
/// when FFmpeg / FFprobe are missing.
/// </summary>
public interface IFileHealthChecker
{
    /// <summary>Checks a file.</summary>
    /// <param name="request">What to check.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The measurement.</returns>
    Task<HealthMeasurement> CheckAsync(HealthCheckRequest request, CancellationToken cancellationToken);
}

/// <summary>Persistence of the files' health records (<see cref="FileHealthRecord"/>).</summary>
public interface IFileHealthRepository
{
    /// <summary>Loads every record.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The records.</returns>
    Task<IReadOnlyList<FileHealthRecord>> GetAllAsync(CancellationToken cancellationToken);

    /// <summary>Adds a record.</summary>
    /// <param name="record">The record.</param>
    void Add(FileHealthRecord record);
}

/// <summary>What a remux wrote.</summary>
/// <param name="OutputPath">The new MKV (in the encode folder).</param>
/// <param name="Bytes">Its size.</param>
/// <param name="Elapsed">How long it took.</param>
public sealed record RemuxResult(string OutputPath, long Bytes, TimeSpan Elapsed);

/// <summary>Remuxes a file into Matroska without re-encoding (a missing seek index is rebuilt) — the source is only read.</summary>
public interface IRemuxer
{
    /// <summary>Remuxes.</summary>
    /// <param name="sourcePath">The source (only read).</param>
    /// <param name="outputPath">The new MKV (never inside a library).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What was written, or why not.</returns>
    Task<Result<RemuxResult>> RemuxAsync(string sourcePath, string outputPath, CancellationToken cancellationToken);
}

/// <summary>The one write into a library: a file's extension (the user confirms each file).</summary>
public interface ILibraryExtensionChanger
{
    /// <summary>Changes the extension.</summary>
    /// <param name="sourcePath">The file now.</param>
    /// <param name="targetPath">The same file with its right extension.</param>
    void ChangeExtension(string sourcePath, string targetPath);
}
