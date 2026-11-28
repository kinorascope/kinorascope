using Microsoft.Extensions.Logging;
using Kinorascope.Application.Catalog;
using Kinorascope.Domain.Catalog;

namespace Kinorascope.Infrastructure.FileSystem;

/// <summary>
/// Reads a drive's size and free space with <see cref="DriveInfo"/> — volume metadata only, nothing is opened, read or written
/// (Rule #1). A network share or a drive that is not ready gives no numbers.
/// </summary>
/// <param name="logger">Logger.</param>
public sealed class DriveSpaceReader(ILogger<DriveSpaceReader> logger) : IDriveSpaceReader
{
    /// <inheritdoc />
    public DriveSpace? Read(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return null;
            }

            var drive = new DriveInfo(root);
            return drive.IsReady ? new DriveSpace(drive.RootDirectory.FullName, drive.TotalSize, drive.TotalFreeSpace) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            logger.LogDebug(ex, "The drive of {Path} could not be read", path);
            return null;
        }
    }
}
