using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Transcoding;

/// <summary>
/// Where an encode is written: the encode folder the user chose, by default in a sub-folder named like the
/// source's folder, under the source name plus the encoder's suffix (<c> [x265]</c>, <c> [AV1]</c>, <c> [HEVC]</c> for Quick Sync — no setting
/// of its own), always <c>.mkv</c>. While FFmpeg writes, the file is called <c>… .partial.mkv</c>; it gets its final
/// name only after a successful encode.
/// </summary>
public static class OutputNamingPolicy
{
    /// <summary>Suffix of an x265 encode.</summary>
    public const string X265Suffix = " [x265]";

    /// <summary>Suffix of an AV1 encode.</summary>
    public const string Av1Suffix = " [AV1]";

    /// <summary>Suffix of an Intel Quick Sync encode (hardware HEVC, not x265).</summary>
    public const string HevcSuffix = " [HEVC]";

    private static readonly string[] Suffixes = [X265Suffix, Av1Suffix, HevcSuffix];

    /// <summary>Returns the suffix of an encoder.</summary>
    /// <param name="encoder">The encoder.</param>
    /// <returns>The suffix added to the source name.</returns>
    public static string SuffixFor(VideoEncoder encoder) => encoder switch
    {
        VideoEncoder.SvtAv1 => Av1Suffix,
        VideoEncoder.QuickSync => HevcSuffix,
        _ => X265Suffix,
    };

    /// <summary>
    /// Returns an entry's output path after its encoder changed: the suffix follows the encoder (<c> [x265]</c>, <c> [AV1]</c>,
    /// <c> [HEVC]</c>); a name without one of them stays.
    /// </summary>
    /// <param name="outputPath">The output path chosen when queuing.</param>
    /// <param name="encoder">The encoder now.</param>
    /// <returns>The output path.</returns>
    public static string ForEncoder(string outputPath, VideoEncoder encoder)
    {
        if (string.IsNullOrEmpty(outputPath))
        {
            return outputPath;
        }

        var name = Path.GetFileNameWithoutExtension(outputPath);
        var from = Suffixes.FirstOrDefault(suffix => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        return from is null
            ? outputPath
            : Path.Combine(Path.GetDirectoryName(outputPath) ?? string.Empty, name[..^from.Length] + SuffixFor(encoder) + Path.GetExtension(outputPath));
    }

    /// <summary>
    /// Returns an entry's output path after its settings changed: the suffix follows the encoder, and a copied video has none (the source's
    /// name, like a remux —); a name without a suffix stays, unless the video was copied before.
    /// </summary>
    /// <param name="outputPath">The output path now.</param>
    /// <param name="before">The settings before.</param>
    /// <param name="after">The settings now.</param>
    /// <returns>The output path.</returns>
    public static string ForSettings(string outputPath, TranscodeSettings before, TranscodeSettings after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (string.IsNullOrEmpty(outputPath))
        {
            return outputPath;
        }

        var name = Path.GetFileNameWithoutExtension(outputPath);
        var from = Suffixes.FirstOrDefault(suffix => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        if (from is null && !before.CopyVideo)
        {
            return outputPath;
        }

        var bare = from is null ? name : name[..^from.Length];
        return Path.Combine(Path.GetDirectoryName(outputPath) ?? string.Empty, bare + (after.CopyVideo ? string.Empty : SuffixFor(after.Encoder)) + Path.GetExtension(outputPath));
    }

    /// <summary>Marker of an unfinished output.</summary>
    public const string PartialMarker = ".partial";

    /// <summary>
    /// Mark in the name of an encode that did not pass the check against the original: the user replaces originals by hand in
    /// Explorer, so the warning has to be on the file itself.
    /// </summary>
    public const string NotVerifiedMark = " [NOT VERIFIED]";

    /// <summary>Returns the name of an encode that did not pass the check.</summary>
    /// <param name="outputPath">The output path.</param>
    /// <param name="number">1 for the plain mark; a higher number when that name is taken by an earlier attempt.</param>
    /// <returns><c>…\Name [x265] [NOT VERIFIED].mkv</c> or <c>…\Name [x265] [NOT VERIFIED 2].mkv</c>.</returns>
    public static string NotVerifiedPath(string outputPath, int number = 1)
    {
        var mark = number <= 1 ? NotVerifiedMark : NotVerifiedMark[..^1] + " " + number.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]";
        return Path.Combine(Path.GetDirectoryName(outputPath) ?? string.Empty, Path.GetFileNameWithoutExtension(outputPath) + mark + Path.GetExtension(outputPath));
    }

    /// <summary>Returns the output path without the mark of <see cref="NotVerifiedPath"/> (the next attempt writes the plain name).</summary>
    /// <param name="outputPath">The output path.</param>
    /// <returns>The path without the mark; a path without one stays.</returns>
    public static string WithoutNotVerified(string outputPath)
    {
        if (string.IsNullOrEmpty(outputPath))
        {
            return outputPath;
        }

        var name = Path.GetFileNameWithoutExtension(outputPath);
        var start = name.LastIndexOf(NotVerifiedMark[..^1], StringComparison.Ordinal);
        return start < 0 || !name.EndsWith(']')
            ? outputPath
            : Path.Combine(Path.GetDirectoryName(outputPath) ?? string.Empty, name[..start] + Path.GetExtension(outputPath));
    }

    /// <summary>Builds the output path.</summary>
    /// <param name="encodeFolder">The encode folder (absolute).</param>
    /// <param name="sourcePath">The source file (absolute).</param>
    /// <param name="layout">Sub-folder or flat.</param>
    /// <param name="suffix">Suffix added to the source name (may be empty when the folder differs anyway).</param>
    /// <param name="libraryRelativeFolder">
    /// The source's folder relative to its library root (catalogue items, e.g. <c>Heroverse\Skyward Covenant (2012)</c> or
    /// <c>Driftwood Isle\Season 01</c>), or <see langword="null"/> for files outside the libraries (then the parent folder's name is used).
    /// </param>
    /// <returns>The absolute output path, or why the name is not valid.</returns>
    public static Result<string> OutputPath(
        string encodeFolder,
        string sourcePath,
        OutputFolderLayout layout,
        string? suffix,
        string? libraryRelativeFolder = null)
    {
        if (string.IsNullOrWhiteSpace(encodeFolder) || !Path.IsPathFullyQualified(encodeFolder))
        {
            return Fail("Transcode.NoEncodeFolder", "Choose an encode folder first (Settings → Encode).");
        }

        var cleanSuffix = suffix ?? string.Empty;
        if (cleanSuffix.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return Fail("Transcode.InvalidSuffix", "The name suffix contains characters that are not allowed in file names.");
        }

        var name = Path.GetFileNameWithoutExtension(sourcePath) + cleanSuffix.TrimEnd() + ".mkv";
        var folder = encodeFolder;
        if (layout == OutputFolderLayout.SourceFolderName)
        {
            var relative = libraryRelativeFolder?.Trim().Trim('\\', '/');
            if (string.IsNullOrEmpty(relative) && !IsDriveRoot(Path.GetDirectoryName(sourcePath)))
            {
                relative = Path.GetFileName(Path.GetDirectoryName(sourcePath));
            }

            if (!string.IsNullOrEmpty(relative))
            {
                if (Path.IsPathRooted(relative) || relative.Split('\\', '/').Any(part => part is ".." or "."))
                {
                    return Fail("Transcode.InvalidFolder", "The source folder name cannot be used as a sub-folder.");
                }

                folder = Path.Combine(encodeFolder, relative);
            }
        }

        var output = Path.GetFullPath(Path.Combine(folder, name));
        if (!output.StartsWith(Path.GetFullPath(encodeFolder).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
        {
            return Fail("Transcode.InvalidFolder", "The output would leave the encode folder.");
        }

        return string.Equals(output, Path.GetFullPath(sourcePath), StringComparison.OrdinalIgnoreCase)
            ? Fail("Transcode.OutputIsSource", "The output would overwrite the source — choose another folder or a suffix.")
            : Result.Success(output);
    }

    /// <summary>Returns the name used while the encode runs.</summary>
    /// <param name="outputPath">The final output path.</param>
    /// <returns><c>…\Name [x265].partial.mkv</c>.</returns>
    public static string PartialPath(string outputPath) =>
        Path.Combine(Path.GetDirectoryName(outputPath) ?? string.Empty, Path.GetFileNameWithoutExtension(outputPath) + PartialMarker + ".mkv");

    /// <summary>Returns whether a path is an unfinished output written by the app (the only kind of output the app may remove).</summary>
    /// <param name="path">A path.</param>
    /// <returns><see langword="true"/> for <c>*.partial.mkv</c>.</returns>
    public static bool IsPartial(string path) =>
        path.EndsWith(PartialMarker + ".mkv", StringComparison.OrdinalIgnoreCase);

    private static bool IsDriveRoot(string? folder) =>
        folder is not null && Path.GetPathRoot(folder) is { } root && string.Equals(root.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static Result<string> Fail(string code, string message) => Result.Failure<string>(new Error(code, message));
}
