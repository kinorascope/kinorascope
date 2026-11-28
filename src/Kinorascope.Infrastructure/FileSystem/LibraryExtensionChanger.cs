using Kinorascope.Application.Health;

namespace Kinorascope.Infrastructure.FileSystem;

/// <summary>The one write into a library — a file's extension, after the user confirmed it, through the guarded writer.</summary>
/// <param name="fileSystem">The guarded writer.</param>
public sealed class LibraryExtensionChanger(GuardedFileSystem fileSystem) : ILibraryExtensionChanger
{
    /// <inheritdoc />
    public void ChangeExtension(string sourcePath, string targetPath) => fileSystem.ChangeExtension(sourcePath, targetPath);
}
