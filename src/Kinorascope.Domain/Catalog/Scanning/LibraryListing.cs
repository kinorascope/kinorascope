namespace Kinorascope.Domain.Catalog.Scanning;

/// <summary>
/// Raw result of enumerating a library folder: all files outside excluded folders, plus what was skipped.
/// Produced by the infrastructure scanner, interpreted by <see cref="LibraryLayoutInterpreter"/>.
/// </summary>
/// <param name="Files">Every file found (videos and side files).</param>
/// <param name="SkippedFolders">Excluded folders with the number of video files found in them.</param>
/// <param name="InaccessiblePaths">Paths that could not be read (permissions, I/O errors).</param>
public sealed record LibraryListing(
    IReadOnlyList<ScannedFile> Files,
    IReadOnlyList<SkippedFolder> SkippedFolders,
    IReadOnlyList<string> InaccessiblePaths);

/// <summary>An excluded folder (e.g. <c>Featurettes</c>) and how many video files it contained.</summary>
/// <param name="RelativePath">Path of the folder relative to the library root.</param>
/// <param name="VideoFileCount">Number of video files skipped.</param>
public sealed record SkippedFolder(string RelativePath, int VideoFileCount);
