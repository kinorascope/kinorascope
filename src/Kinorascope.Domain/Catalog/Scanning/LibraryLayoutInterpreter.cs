using Kinorascope.Domain.Catalog.Naming;

namespace Kinorascope.Domain.Catalog.Scanning;

/// <summary>
/// Turns a raw <see cref="LibraryListing"/> into media item candidates. Pure and deterministic:
/// movie folders, multi-part movies (CD1/CD2), flat collections (many movies in one folder), nested collections
/// (<c>Heroverse\Steel Sparrow (2008)\</c>), series (<c>Show\Season NN\SxEyy</c>), subtitles and posters.
/// </summary>
public static class LibraryLayoutInterpreter
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase) { "jpg", "jpeg", "png", "bmp" };

    private static readonly string[] PosterBaseNames = ["poster", "folder", "cover"];

    /// <summary>Interprets a listing.</summary>
    /// <param name="listing">Files found by the scanner.</param>
    /// <param name="kind">Library kind.</param>
    /// <param name="options">Scan options of the library.</param>
    /// <returns>The candidates, ordered by item key.</returns>
    public static IReadOnlyList<MediaItemCandidate> Interpret(LibraryListing listing, LibraryKind kind, ScanOptions options)
    {
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(options);

        var files = listing.Files.Where(f => !IsInExcludedFolder(f, options)).ToList();
        var videos = files.Where(f => options.IsVideoFile(f.RelativePath) && !IsSampleFile(f.BaseName) && !IsExtraFile(f.BaseName)).ToList();
        var sideFilesByFolder = files
            .Where(f => !options.IsVideoFile(f.RelativePath))
            .GroupBy(f => f.RelativeFolder, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<ScannedFile>)g.ToList(), StringComparer.OrdinalIgnoreCase);

        var candidates = kind == LibraryKind.Series
            ? InterpretSeries(videos, sideFilesByFolder)
            : InterpretMovies(videos, sideFilesByFolder);

        return EnsureUniqueKeys(candidates).OrderBy(c => c.ItemKey, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Defensive: item keys must be unique per library (the database enforces it).</summary>
    private static IEnumerable<MediaItemCandidate> EnsureUniqueKeys(List<MediaItemCandidate> candidates)
    {
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            if (seen.TryGetValue(candidate.ItemKey, out var count))
            {
                seen[candidate.ItemKey] = count + 1;
                yield return candidate with { ItemKey = $"{candidate.ItemKey}#{count + 1}" };
            }
            else
            {
                seen[candidate.ItemKey] = 1;
                yield return candidate;
            }
        }
    }

    private static List<MediaItemCandidate> InterpretMovies(
        List<ScannedFile> videos, Dictionary<string, IReadOnlyList<ScannedFile>> sideFilesByFolder)
    {
        var result = new List<MediaItemCandidate>();
        foreach (var folder in videos.GroupBy(v => v.RelativeFolder, StringComparer.OrdinalIgnoreCase))
        {
            var relativeFolder = folder.Key;
            var segments = SplitSegments(relativeFolder);
            var sideFiles = sideFilesByFolder.GetValueOrDefault(relativeFolder) ?? [];
            // Files with an explicit part suffix (CD1, CD2…) group by their shared base name; other files group by
            // base name AND extension, so "Movie.avi" + "Movie.mkv" are two versions, not two parts.
            var groups = folder
                .Select(file => (File: file, Split: PartNumberParser.Split(file.BaseName)))
                .GroupBy(x => x.Split.PartNumber is null ? $"{x.Split.BaseName}|{x.File.Extension}" : x.Split.BaseName, StringComparer.OrdinalIgnoreCase)
                .Select(g => new MovieGroup(g.First().Split.BaseName, g.ToList()))
                .OrderBy(g => g.BaseName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(g => g.Files[0].File.Extension, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var areVersionsOfOneMovie = groups.Count > 1 &&
                                        groups.Select(g => g.BaseName).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1;

            if (segments.Length == 0)
            {
                // Files directly in the library root: one item per group, titles from file names.
                result.AddRange(groups.Select(g => CreateMovieFromGroup(g, relativeFolder, null, collectionName: null, sideFiles, uniqueKey: true)));
            }
            else if (groups.Count == 1 || areVersionsOfOneMovie)
            {
                // A movie folder (possibly multi-part, possibly several versions). Nested below a collection folder when depth >= 2.
                var collection = segments.Length >= 2 ? segments[^2] : null;
                result.AddRange(groups.Select(g => CreateMovieFromGroup(g, relativeFolder, segments[^1], collection, sideFiles, uniqueKey: groups.Count > 1)));
            }
            else
            {
                // A flat collection folder: every group is its own movie, the folder name is the collection.
                result.AddRange(groups.Select(g => CreateMovieFromGroup(g, relativeFolder, null, segments[^1], sideFiles, uniqueKey: true)));
            }
        }

        return result;
    }

    private static MediaItemCandidate CreateMovieFromGroup(
        MovieGroup group,
        string relativeFolder,
        string? movieFolderName,
        string? collectionName,
        IReadOnlyList<ScannedFile> sideFiles,
        bool uniqueKey)
    {
        var parts = AssignPartNumbers(group.Files);
        var baseName = group.BaseName;
        var title = MediaNameParser.ParseMovie(movieFolderName, baseName, collectionName);
        var isFolderItem = movieFolderName is not null;

        // A plain movie folder keeps the folder as its key; folders with several items key each item by its first file.
        var itemKey = (uniqueKey ? parts[0].File.RelativePath : relativeFolder).ToLowerInvariant();

        var subtitles = sideFiles
            .Where(f => SubtitleNameParser.IsSubtitleExtension(f.Extension))
            .Select(f => (File: f, Parsed: SubtitleNameParser.Parse(f.BaseName)))
            .Where(x => isFolderItem || BelongsTo(x.Parsed.MediaBaseName, baseName))
            .Select(x => new SubtitleFile(x.File.RelativePath, x.Parsed.LanguageCode, x.File.Extension))
            .OrderBy(s => s.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var poster = FindPoster(sideFiles, isFolderItem, movieFolderName, baseName);
        return new MediaItemCandidate(MediaItemKind.Movie, itemKey, relativeFolder, title, null, parts, subtitles, poster);
    }

    private static List<MediaItemCandidate> InterpretSeries(
        List<ScannedFile> videos, Dictionary<string, IReadOnlyList<ScannedFile>> sideFilesByFolder)
    {
        var result = new List<MediaItemCandidate>();
        foreach (var video in videos)
        {
            var segments = SplitSegments(video.RelativeFolder);
            var showFolder = segments.Length > 0 ? segments[0] : video.BaseName;
            var seasonFolder = segments.Length >= 2 ? segments[^1] : null;
            var episode = EpisodeNameParser.Parse(showFolder, seasonFolder, video.BaseName);
            var show = MediaNameParser.ParseName(showFolder);
            var title = new TitleInfo(show.Title, show.Year, null, null, showFolder, video.BaseName, show.IsRecognised);

            var sideFiles = sideFilesByFolder.GetValueOrDefault(video.RelativeFolder) ?? [];
            var subtitles = sideFiles
                .Where(f => SubtitleNameParser.IsSubtitleExtension(f.Extension))
                .Select(f => (File: f, Parsed: SubtitleNameParser.Parse(f.BaseName)))
                .Where(x => BelongsTo(x.Parsed.MediaBaseName, video.BaseName))
                .Select(x => new SubtitleFile(x.File.RelativePath, x.Parsed.LanguageCode, x.File.Extension))
                .ToList();

            // The full relative path (with extension) keeps two versions of one episode apart (e.g. .avi and .mp4).
            var itemKey = video.RelativePath.ToLowerInvariant();
            result.Add(new MediaItemCandidate(
                MediaItemKind.Episode, itemKey, video.RelativeFolder, title, episode, [new CandidatePart(video, 1)], subtitles, null));
        }

        return result;
    }

    private sealed record MovieGroup(string BaseName, List<(ScannedFile File, (string BaseName, int? PartNumber) Split)> Files);

    private static List<CandidatePart> AssignPartNumbers(List<(ScannedFile File, (string BaseName, int? PartNumber) Split)> files)
    {
        if (files.Count == 1)
        {
            return [new CandidatePart(files[0].File, 1)];
        }

        // Explicit part numbers when every file has a distinct one; otherwise number by name order.
        var explicitParts = files.Select(f => f.Split.PartNumber).ToList();
        if (explicitParts.All(p => p is >= 1) && explicitParts.Distinct().Count() == files.Count)
        {
            return files.OrderBy(f => f.Split.PartNumber).Select(f => new CandidatePart(f.File, f.Split.PartNumber!.Value)).ToList();
        }

        return files
            .OrderBy(f => f.File.FileName, StringComparer.OrdinalIgnoreCase)
            .Select((f, index) => new CandidatePart(f.File, index + 1))
            .ToList();
    }

    private static string? FindPoster(IReadOnlyList<ScannedFile> sideFiles, bool isFolderItem, string? folderName, string baseName)
    {
        var images = sideFiles.Where(f => ImageExtensions.Contains(f.Extension)).ToList();
        if (images.Count == 0)
        {
            return null;
        }

        var preferred = images.FirstOrDefault(i => string.Equals(i.BaseName, baseName, StringComparison.OrdinalIgnoreCase))
                        ?? images.FirstOrDefault(i => folderName is not null && string.Equals(i.BaseName, folderName, StringComparison.OrdinalIgnoreCase))
                        ?? images.FirstOrDefault(i => PosterBaseNames.Contains(i.BaseName, StringComparer.OrdinalIgnoreCase));

        if (preferred is null && isFolderItem && images.Count == 1)
        {
            preferred = images[0];
        }

        return preferred?.RelativePath;
    }

    private static bool BelongsTo(string sideFileMediaBaseName, string mediaBaseName)
    {
        var stripped = PartNumberParser.Split(sideFileMediaBaseName).BaseName;
        return string.Equals(stripped, mediaBaseName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(sideFileMediaBaseName, mediaBaseName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Plex convention: "sample" files (e.g. <c>sample.avi</c>, <c>Movie-sample.mkv</c>) are not media items.</summary>
    private static bool IsSampleFile(string baseName) =>
        baseName.Equals("sample", StringComparison.OrdinalIgnoreCase) ||
        baseName.EndsWith("-sample", StringComparison.OrdinalIgnoreCase) ||
        baseName.EndsWith(".sample", StringComparison.OrdinalIgnoreCase) ||
        baseName.EndsWith(" sample", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Plex convention: an extra beside its film is named with a suffix (<c>The Glass Orchard (2013)-trailer.mkv</c>) — not a film
    /// (the four extras of one film were catalogued as films). Only directly after a hyphen, like Plex.
    /// </summary>
    private static bool IsExtraFile(string baseName) =>
        ExtraFileSuffixes.Any(suffix => baseName.Length > suffix.Length && baseName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] ExtraFileSuffixes =
        ["-behindthescenes", "-deleted", "-featurette", "-interview", "-scene", "-short", "-trailer", "-other"];

    private static bool IsInExcludedFolder(ScannedFile file, ScanOptions options) =>
        SplitSegments(file.RelativeFolder).Any(options.IsExcludedFolder);

    private static string[] SplitSegments(string relativeFolder) =>
        relativeFolder.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
}
