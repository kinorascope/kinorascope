using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Settings;

namespace Kinorascope.Infrastructure.Media;

/// <summary>
/// Finds <c>ffmpeg.exe</c> / <c>ffprobe.exe</c>: explicit settings path first, then a copy downloaded into the app's tools folder,
/// then <c>PATH</c> (winget installs there).
/// </summary>
/// <param name="settings">Settings store.</param>
/// <param name="dataFolder">Data folder (tools folder), optional.</param>
public sealed class FfmpegToolLocator(ISettingsStore settings, IDataFolder? dataFolder = null)
{
    /// <summary>Returns the FFprobe path, or <see langword="null"/> when not found.</summary>
    /// <returns>The absolute path.</returns>
    public string? FindFfprobe() => Find(settings.Current.MediaTools.FfprobePath, "ffprobe.exe");

    /// <summary>Returns the FFmpeg path, or <see langword="null"/> when not found.</summary>
    /// <returns>The absolute path.</returns>
    public string? FindFfmpeg() => Find(settings.Current.MediaTools.FfmpegPath, "ffmpeg.exe");

    /// <summary>Returns where FFmpeg was found ("Settings", "Tools folder", "PATH"), or <see langword="null"/>.</summary>
    /// <returns>The source.</returns>
    public string? DescribeFfmpegSource()
    {
        if (!string.IsNullOrWhiteSpace(settings.Current.MediaTools.FfmpegPath))
        {
            return "Settings";
        }

        return FindInToolsFolder("ffmpeg.exe") is not null ? "Tools folder" : FindOnPath("ffmpeg.exe") is not null ? "PATH" : null;
    }

    private string? Find(string? configured, string executable)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return File.Exists(configured) ? configured : null;
        }

        return FindInToolsFolder(executable) ?? FindOnPath(executable);
    }

    private string? FindInToolsFolder(string executable) =>
        dataFolder is null ? null : HelperToolFolders.FindNewest(dataFolder.ToolsRoot, "ffmpeg", executable);

    private static string? FindOnPath(string executable)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        return path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.Combine(folder.Trim(), executable))
            .FirstOrDefault(File.Exists);
    }
}

/// <summary>
/// Layout of the app's tools folder: every download is unpacked into its own folder <c>&lt;tool&gt;-&lt;version&gt;</c>, never over
/// an older one (nothing is deleted); the newest version wins.
/// </summary>
public static class HelperToolFolders
{
    /// <summary>Finds an executable in the newest version folder of a tool.</summary>
    /// <param name="toolsRoot">The tools folder.</param>
    /// <param name="toolName">Folder prefix, e.g. <c>dovi_tool</c>.</param>
    /// <param name="executable">Executable name.</param>
    /// <returns>The path, or <see langword="null"/>.</returns>
    public static string? FindNewest(string toolsRoot, string toolName, string executable)
    {
        if (!Directory.Exists(toolsRoot))
        {
            return null;
        }

        return Directory.EnumerateDirectories(toolsRoot, toolName + "-*")
            .Select(folder => (Folder: folder, Version: ParseVersion(Path.GetFileName(folder)[(toolName.Length + 1)..])))
            .OrderByDescending(entry => entry.Version)
            .Select(entry => Directory.EnumerateFiles(entry.Folder, executable, SearchOption.AllDirectories).FirstOrDefault())
            .FirstOrDefault(path => path is not null);
    }

    /// <summary>Returns the folder a release is unpacked into.</summary>
    /// <param name="toolsRoot">The tools folder.</param>
    /// <param name="toolName">Folder prefix.</param>
    /// <param name="version">Release version.</param>
    /// <returns>The folder.</returns>
    public static string ReleaseFolder(string toolsRoot, string toolName, string version) =>
        Path.Combine(toolsRoot, $"{toolName}-{string.Concat(version.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-'))}");

    private static Version ParseVersion(string text)
    {
        var digits = new string([.. text.TakeWhile(c => char.IsDigit(c) || c == '.')]).Trim('.');
        return Version.TryParse(digits.Contains('.', StringComparison.Ordinal) ? digits : digits + ".0", out var version) ? version : new Version(0, 0);
    }
}
