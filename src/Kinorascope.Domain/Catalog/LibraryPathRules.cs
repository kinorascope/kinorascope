using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Catalog;

/// <summary>
/// Pure rules for library root paths: normalisation and containment checks. Used to prevent overlapping libraries
/// and to keep the data folder outside every library (Rule #1).
/// </summary>
public static class LibraryPathRules
{
    /// <summary>
    /// Normalises an absolute folder path: full path, upper-case drive letter, exactly one trailing separator.
    /// </summary>
    /// <param name="path">An absolute folder path.</param>
    /// <returns>The normalised path, e.g. <c>D:\Movies\</c>.</returns>
    /// <exception cref="DomainException">The path is empty or not absolute.</exception>
    public static string NormalizeRoot(string path)
    {
        var trimmed = Guard.NotBlank(path, nameof(path));
        if (!Path.IsPathFullyQualified(trimmed))
        {
            throw new DomainException($"Library path must be absolute (was '{trimmed}').");
        }

        var full = Path.GetFullPath(trimmed);
        if (full.Length >= 2 && full[1] == ':')
        {
            full = char.ToUpperInvariant(full[0]) + full[1..];
        }

        return WithTrailingSeparator(full);
    }

    /// <summary>Returns whether <paramref name="path"/> is the root itself or lies anywhere below it.</summary>
    /// <param name="path">Any absolute path (file or folder).</param>
    /// <param name="root">A normalised root folder (see <see cref="NormalizeRoot"/>).</param>
    /// <returns><see langword="true"/> when the path is inside the root.</returns>
    public static bool IsSameOrInside(string path, string root)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(root);
        if (!Path.IsPathFullyQualified(path))
        {
            return false;
        }

        var candidate = WithTrailingSeparator(Path.GetFullPath(path));
        var normalizedRoot = WithTrailingSeparator(Path.GetFullPath(root));
        return candidate.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Ensures exactly one trailing separator (drive roots such as <c>I:\</c> already end with one).</summary>
    private static string WithTrailingSeparator(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        return Path.EndsInDirectorySeparator(trimmed) ? trimmed : trimmed + Path.DirectorySeparatorChar;
    }

    /// <summary>Returns whether two roots are the same or one contains the other.</summary>
    /// <param name="firstRoot">First root folder.</param>
    /// <param name="secondRoot">Second root folder.</param>
    /// <returns><see langword="true"/> when the roots overlap.</returns>
    public static bool Overlaps(string firstRoot, string secondRoot) =>
        IsSameOrInside(firstRoot, secondRoot) || IsSameOrInside(secondRoot, firstRoot);
}
