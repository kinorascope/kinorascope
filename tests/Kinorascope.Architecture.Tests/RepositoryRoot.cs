using System.IO;

namespace Kinorascope.Architecture.Tests;

/// <summary>Locates the repository root (the folder that contains <c>Kinorascope.slnx</c>).</summary>
internal static class RepositoryRoot
{
    public static string Find()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Kinorascope.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root with Kinorascope.slnx not found.");
    }
}
