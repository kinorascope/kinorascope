namespace Kinorascope.Domain.Catalog.Scanning;

/// <summary>A file found by the (read-only) library scanner.</summary>
/// <param name="RelativePath">Path relative to the library root, using <c>\</c> separators.</param>
/// <param name="SizeBytes">File size in bytes.</param>
/// <param name="LastWriteUtc">Last write time (UTC).</param>
public sealed record ScannedFile(string RelativePath, long SizeBytes, DateTime LastWriteUtc)
{
    /// <summary>Gets the file name with extension.</summary>
    public string FileName => Path.GetFileName(RelativePath);

    /// <summary>Gets the file name without extension.</summary>
    public string BaseName => Path.GetFileNameWithoutExtension(RelativePath);

    /// <summary>Gets the lower-case extension without the dot.</summary>
    public string Extension => Path.GetExtension(RelativePath).TrimStart('.').ToLowerInvariant();

    /// <summary>Gets the relative folder of the file (empty for files directly in the library root).</summary>
    public string RelativeFolder => Path.GetDirectoryName(RelativePath) ?? string.Empty;
}
