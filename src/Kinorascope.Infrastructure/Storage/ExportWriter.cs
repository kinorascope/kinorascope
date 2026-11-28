using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis.Dataset;
using Kinorascope.Infrastructure.FileSystem;

namespace Kinorascope.Infrastructure.Storage;

/// <summary>Creates export folders under <c>&lt;DataFolder&gt;\exports</c>; every file goes through <see cref="GuardedFileSystem"/>.</summary>
/// <param name="dataFolder">Data folder.</param>
/// <param name="fileSystem">The only writer.</param>
public sealed class ExportWriter(IDataFolder dataFolder, GuardedFileSystem fileSystem) : IExportWriter
{
    /// <inheritdoc />
    public IExportFolder CreateFolder(string folderName)
    {
        var path = Path.Combine(dataFolder.ExportsRoot, SingleSegment(folderName));
        fileSystem.CreateDirectory(path);
        return new Folder(path, fileSystem);
    }

    private static string SingleSegment(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..")
        {
            throw new ArgumentException($"'{name}' is not a valid file or folder name.", nameof(name));
        }

        return name;
    }

    private sealed class Folder(string path, GuardedFileSystem fileSystem) : IExportFolder
    {
        public string AbsolutePath => path;

        public TextWriter CreateText(string fileName, bool byteOrderMark = false) =>
            fileSystem.CreateTextFile(Path.Combine(path, SingleSegment(fileName)), byteOrderMark);

        public string CopyInto(string sourcePath, string subfolder, string fileName)
        {
            var target = Path.Combine(path, SingleSegment(subfolder), SingleSegment(fileName));
            fileSystem.CopyFile(sourcePath, target);
            return $"{subfolder}/{fileName}";
        }
    }
}
