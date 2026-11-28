using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Catalog;

/// <summary>
/// Which files a scan considers video files and which folders it skips.
/// </summary>
public sealed record ScanOptions
{
    /// <summary>Default video extensions (lower case, without the dot).</summary>
    public static readonly IReadOnlyList<string> DefaultVideoExtensions =
    [
        "avi", "mkv", "mp4", "m4v", "mpg", "mpeg", "wmv", "flv", "mov", "divx", "ts", "m2ts", "vob", "webm",
    ];

    /// <summary>Default excluded folder names — the Plex "extras" convention plus samples (case-insensitive).</summary>
    public static readonly IReadOnlyList<string> DefaultExcludedFolderNames =
    [
        "Featurettes", "Featurette", "Bonus", "Extras", "Behind The Scenes", "Deleted Scenes", "Interviews",
        "Scenes", "Shorts", "Trailers", "Other", "Sample", "Samples",
    ];

    /// <summary>
    /// Endings that make a folder an extras folder whatever its beginning: <c>Season 01 Extras</c>,
    /// <c>Driftwood Isle S04 Extras</c>, <c>Disc 2 Bonus Features</c>. Only after a space — a show called <em>Extras</em> stays.
    /// Words that also end ordinary collection names (<c>Animated Shorts</c>, <c>Other</c>, <c>Trailers</c>) count only as exact names.
    /// </summary>
    public static readonly IReadOnlyList<string> ExtrasFolderEndings =
    [
        "Extras", "Featurettes", "Featurette", "Bonus", "Bonus Features", "Special Features", "Behind The Scenes", "Deleted Scenes", "Interviews",
    ];

    private ScanOptions(IReadOnlyList<string> videoExtensions, IReadOnlyList<string> excludedFolderNames)
    {
        VideoExtensions = videoExtensions;
        ExcludedFolderNames = excludedFolderNames;
    }

    /// <summary>Gets the default options.</summary>
    public static ScanOptions Default { get; } = new(DefaultVideoExtensions, DefaultExcludedFolderNames);

    /// <summary>Gets the video file extensions (lower case, without the dot).</summary>
    public IReadOnlyList<string> VideoExtensions { get; }

    /// <summary>Gets the folder names that are skipped together with everything below them.</summary>
    public IReadOnlyList<string> ExcludedFolderNames { get; }

    /// <summary>Creates validated scan options.</summary>
    /// <param name="videoExtensions">Video extensions with or without a leading dot.</param>
    /// <param name="excludedFolderNames">Folder names to skip.</param>
    /// <returns>The options.</returns>
    public static ScanOptions Create(IEnumerable<string> videoExtensions, IEnumerable<string> excludedFolderNames)
    {
        ArgumentNullException.ThrowIfNull(videoExtensions);
        ArgumentNullException.ThrowIfNull(excludedFolderNames);

        var extensions = videoExtensions
            .Select(e => e.Trim().TrimStart('.').ToLowerInvariant())
            .Where(e => e.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (extensions.Count == 0)
        {
            throw new DomainException("At least one video extension is required.");
        }

        var folders = excludedFolderNames
            .Select(f => f.Trim())
            .Where(f => f.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new ScanOptions(extensions, folders);
    }

    /// <summary>Returns whether a file name has one of the configured video extensions.</summary>
    /// <param name="fileName">File name or path.</param>
    /// <returns><see langword="true"/> for video files.</returns>
    public bool IsVideoFile(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        return extension.Length > 1 &&
               VideoExtensions.Contains(extension[1..].ToLowerInvariant(), StringComparer.Ordinal);
    }

    /// <summary>
    /// Returns whether a folder name is excluded from scanning: one of <see cref="ExcludedFolderNames"/>, or a name ending with
    /// a space and one of <see cref="ExtrasFolderEndings"/> (<c>Season 06 Extras</c>).
    /// </summary>
    /// <param name="folderName">A single folder name (not a path).</param>
    /// <returns><see langword="true"/> when the folder and its content are skipped.</returns>
    public bool IsExcludedFolder(string folderName)
    {
        var name = folderName.Trim();
        return ExcludedFolderNames.Contains(name, StringComparer.OrdinalIgnoreCase) ||
               ExtrasFolderEndings.Any(ending => name.Length > ending.Length + 1 && name.EndsWith(" " + ending, StringComparison.OrdinalIgnoreCase));
    }

    /// <inheritdoc />
    public bool Equals(ScanOptions? other) =>
        other is not null &&
        VideoExtensions.SequenceEqual(other.VideoExtensions, StringComparer.Ordinal) &&
        ExcludedFolderNames.SequenceEqual(other.ExcludedFolderNames, StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(VideoExtensions.Count, ExcludedFolderNames.Count);
}
