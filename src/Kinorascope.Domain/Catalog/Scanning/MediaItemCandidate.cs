namespace Kinorascope.Domain.Catalog.Scanning;

/// <summary>
/// A media item as interpreted from a library listing, before it is matched with the catalogue.
/// </summary>
/// <param name="Kind">Movie or episode.</param>
/// <param name="ItemKey">Stable identity inside the library (lower-case relative folder or file base path).</param>
/// <param name="RelativeFolder">Folder of the item relative to the library root.</param>
/// <param name="Title">Parsed title information.</param>
/// <param name="Episode">Parsed episode information (episodes only).</param>
/// <param name="Parts">Video files with their part numbers.</param>
/// <param name="Subtitles">External subtitle files that belong to the item.</param>
/// <param name="PosterRelativePath">Poster image, when one was found.</param>
public sealed record MediaItemCandidate(
    MediaItemKind Kind,
    string ItemKey,
    string RelativeFolder,
    TitleInfo Title,
    EpisodeInfo? Episode,
    IReadOnlyList<CandidatePart> Parts,
    IReadOnlyList<SubtitleFile> Subtitles,
    string? PosterRelativePath);

/// <summary>One video file of a candidate.</summary>
/// <param name="File">The scanned file.</param>
/// <param name="PartNumber">Part number (1 for single-file items).</param>
public sealed record CandidatePart(ScannedFile File, int PartNumber);
