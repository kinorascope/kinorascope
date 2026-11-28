using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Domain.Catalog;

namespace Kinorascope.Infrastructure.FileSystem;

/// <summary>
/// Rule #1: rejects every write target inside a registered library root. Fails closed — a path that
/// cannot be validated is rejected. Symbolic links/junctions of existing ancestors are resolved before checking.
/// </summary>
/// <param name="logger">Logger.</param>
public sealed class ReadOnlyLibraryGuard(ILogger<ReadOnlyLibraryGuard> logger) : IReadOnlyLibraryGuard
{
    private readonly Lock _gate = new();
    private string[] _roots = [];

    /// <inheritdoc />
    public void SetLibraryRoots(IEnumerable<string> libraryRoots)
    {
        ArgumentNullException.ThrowIfNull(libraryRoots);
        var normalized = libraryRoots.Select(LibraryPathRules.NormalizeRoot).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        lock (_gate)
        {
            _roots = normalized;
        }

        logger.LogDebug("Read-only guard protects {RootCount} library roots: {Roots}", normalized.Length, string.Join("; ", normalized));
    }

    /// <inheritdoc />
    public bool IsInsideLibrary(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        string[] roots;
        lock (_gate)
        {
            roots = _roots;
        }

        var candidates = new[] { Path.GetFullPath(path), ResolveLinks(path) }.Where(p => p is not null).Cast<string>();
        return candidates.Any(candidate => roots.Any(root => LibraryPathRules.IsSameOrInside(candidate, root)));
    }

    /// <inheritdoc />
    public void EnsureWriteAllowed(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            Reject(path, "the path is not absolute");
        }

        if (IsInsideLibrary(path))
        {
            Reject(path, "the path is inside a media library");
        }
    }

    /// <inheritdoc />
    public void EnsureExtensionChangeAllowed(string sourcePath, string targetPath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(targetPath) ||
            !Path.IsPathFullyQualified(sourcePath) || !Path.IsPathFullyQualified(targetPath))
        {
            Reject(targetPath, "an extension change needs two absolute paths");
        }

        var source = Path.GetFullPath(sourcePath);
        var target = Path.GetFullPath(targetPath);
        if (!string.Equals(Path.GetDirectoryName(source), Path.GetDirectoryName(target), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileNameWithoutExtension(source), Path.GetFileNameWithoutExtension(target), StringComparison.Ordinal))
        {
            Reject(targetPath, "only the extension may change (same folder, same name)");
        }

        var from = Path.GetExtension(source).TrimStart('.').ToLowerInvariant();
        var to = Path.GetExtension(target).TrimStart('.').ToLowerInvariant();
        if (from == to || !VideoExtensions.Contains(from) || !VideoExtensions.Contains(to))
        {
            Reject(targetPath, $"'.{from}' → '.{to}' is no change between video extensions");
        }

        if (!File.Exists(source) || File.Exists(target) || Directory.Exists(target) || ResolveLinks(source) is not null)
        {
            Reject(targetPath, "the file must exist, the new name must be free, and no link may be followed");
        }

        logger.LogInformation("Read-only exception (confirmed by the user): the extension of {Source} may change to .{Extension}", source, to);
    }

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.Ordinal)
    {
        "avi", "divx", "mkv", "mk3d", "webm", "mp4", "m4v", "mov", "ogm", "ogg", "ogv", "mpg", "mpeg", "vob", "ts", "m2ts", "mts", "wmv", "asf", "flv",
    };

    private void Reject(string? path, string reason)
    {
        logger.LogError("Library write blocked: write to {Path} rejected because {Reason}", path, reason);
        throw new ReadOnlyLibraryViolationException($"Write to '{path}' rejected: {reason} (the libraries are only read).");
    }

    /// <summary>Resolves the link target of the nearest existing ancestor, if that ancestor is a link.</summary>
    private static string? ResolveLinks(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var current = new DirectoryInfo(Path.GetDirectoryName(full) ?? full);
            while (current is not null && !current.Exists)
            {
                current = current.Parent;
            }

            if (current?.LinkTarget is null)
            {
                return null;
            }

            var target = current.ResolveLinkTarget(returnFinalTarget: true)?.FullName;
            return target is null ? null : Path.Combine(target, Path.GetRelativePath(current.FullName, full));
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
