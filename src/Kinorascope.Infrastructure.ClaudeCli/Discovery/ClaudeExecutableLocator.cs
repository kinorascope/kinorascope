using System.Globalization;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Settings;

namespace Kinorascope.Infrastructure.ClaudeCli.Discovery;

/// <summary>
/// Finds <c>claude.exe</c>. Order: Settings override → newest VS Code extension binary
/// (<c>anthropic.claude-code-&lt;version&gt;-win32-x64\resources\native-binary\claude.exe</c> under <c>VSCODE_EXTENSIONS</c>,
/// <c>%USERPROFILE%\.vscode\extensions</c>, <c>%USERPROFILE%\.vscode-insiders\extensions</c>) → <c>%USERPROFILE%\.local\bin</c> → PATH.
/// The extension folder changes with every update, so the newest version wins.
/// </summary>
/// <param name="settings">Settings store.</param>
/// <param name="logger">Logger.</param>
public sealed class ClaudeExecutableLocator(ISettingsStore settings, ILogger<ClaudeExecutableLocator> logger)
{
    private const string ExtensionPrefix = "anthropic.claude-code-";

    /// <summary>Returns the path of <c>claude.exe</c>, or <see langword="null"/> when it cannot be found.</summary>
    /// <returns>The absolute path.</returns>
    public string? Locate()
    {
        var configured = settings.Current.Claude.CliPathOverride;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (File.Exists(configured))
            {
                return configured;
            }

            logger.LogWarning("Configured Claude CLI path {Path} does not exist; falling back to auto-discovery", configured);
        }

        var fromExtensions = ExtensionRoots()
            .Where(Directory.Exists)
            .SelectMany(root => Directory.EnumerateDirectories(root, ExtensionPrefix + "*"))
            .Select(folder => (Folder: folder, Version: ParseVersion(Path.GetFileName(folder))))
            .Where(x => x.Version is not null)
            .OrderByDescending(x => x.Version)
            .Select(x => Path.Combine(x.Folder, "resources", "native-binary", "claude.exe"))
            .FirstOrDefault(File.Exists);
        if (fromExtensions is not null)
        {
            return fromExtensions;
        }

        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");
        if (File.Exists(local))
        {
            return local;
        }

        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.Combine(folder.Trim(), "claude.exe"))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>Parses the version from an extension folder name such as <c>anthropic.claude-code-2.1.289-win32-x64</c>.</summary>
    /// <param name="folderName">Folder name.</param>
    /// <returns>The version, or <see langword="null"/>.</returns>
    internal static Version? ParseVersion(string folderName)
    {
        if (!folderName.StartsWith(ExtensionPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var rest = folderName[ExtensionPrefix.Length..];
        var versionText = rest.Split('-')[0];
        return Version.TryParse(versionText, out var version) ? version : null;
    }

    private static IEnumerable<string> ExtensionRoots()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (Environment.GetEnvironmentVariable("VSCODE_EXTENSIONS") is { Length: > 0 } custom)
        {
            yield return custom;
        }

        yield return Path.Combine(home, ".vscode", "extensions");
        yield return Path.Combine(home, ".vscode-insiders", "extensions");
        yield return Path.Combine(home, ".cursor", "extensions");
    }

    /// <summary>Formats a version for display.</summary>
    /// <param name="version">The version.</param>
    /// <returns>The text.</returns>
    internal static string Format(Version version) => version.ToString(3).ToString(CultureInfo.InvariantCulture);
}
