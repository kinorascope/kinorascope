using System.Text.Json;
using Kinorascope.Application.Abstractions;

namespace Kinorascope.Infrastructure.Configuration;

/// <summary>
/// The data folder layout: database, frames, logs, exports, CLI working directory, temp.
/// </summary>
public sealed class DataFolderLayout : IDataFolder
{
    /// <summary>
    /// Gets the folder proposed at the first start:
    /// <c>Documents\Kinorascope</c>.
    /// </summary>
    public static string ProposedRoot { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Kinorascope");

    /// <summary>Initializes a new instance of the <see cref="DataFolderLayout"/> class.</summary>
    /// <param name="root">Absolute root of the data folder.</param>
    public DataFolderLayout(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        if (!Path.IsPathFullyQualified(root))
        {
            throw new ArgumentException($"Data folder must be absolute (was '{root}').", nameof(root));
        }

        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
    }

    /// <inheritdoc />
    public string Root { get; }

    /// <inheritdoc />
    public string DatabasePath => Path.Combine(Root, "catalog.db3");

    /// <inheritdoc />
    public string FramesRoot => Path.Combine(Root, "frames");

    /// <inheritdoc />
    public string LogsRoot => Path.Combine(Root, "logs");

    /// <inheritdoc />
    public string ExportsRoot => Path.Combine(Root, "exports");

    /// <inheritdoc />
    public string CliWorkingDirectory => Path.Combine(Root, "cli-cwd");

    /// <inheritdoc />
    public string TempRoot => Path.Combine(Root, "temp");

    /// <inheritdoc />
    public string ToolsRoot => Path.Combine(Root, "tools");

    /// <summary>Gets the settings file path.</summary>
    public string SettingsPath => Path.Combine(Root, "settings.json");

    /// <inheritdoc />
    public string BackupsRoot => Path.Combine(Root, "backups");

    /// <summary>Gets every folder that must exist.</summary>
    public IEnumerable<string> RequiredFolders => [Root, FramesRoot, LogsRoot, ExportsRoot, CliWorkingDirectory, TempRoot, BackupsRoot];
}

/// <summary>
/// Reads and writes <c>%LOCALAPPDATA%\Kinorascope\bootstrap.json</c>, which only stores where the data folder is,
/// so the app can find its database and settings at start.
/// </summary>
public static class DataFolderBootstrap
{
    /// <summary>Gets the bootstrap file path.</summary>
    public static string BootstrapPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kinorascope", "bootstrap.json");

    /// <summary>
    /// Environment variable that overrides the data folder for one process — tooling only, e.g. running the probe console against
    /// a copy of the catalogue so that a test never changes the user's data.
    /// </summary>
    public const string OverrideVariable = "KINORASCOPE_DATA_FOLDER";

    /// <summary>Returns the configured data folder, or <see langword="null"/> before the first start chose one.</summary>
    /// <returns>The absolute data folder, or <see langword="null"/>.</returns>
    public static string? ReadConfiguredRoot()
    {
        var overridden = Environment.GetEnvironmentVariable(OverrideVariable);
        if (!string.IsNullOrWhiteSpace(overridden) && Path.IsPathFullyQualified(overridden))
        {
            return overridden;
        }

        try
        {
            if (File.Exists(BootstrapPath))
            {
                var document = JsonSerializer.Deserialize<BootstrapDocument>(File.ReadAllText(BootstrapPath));
                if (!string.IsNullOrWhiteSpace(document?.DataFolder) && Path.IsPathFullyQualified(document.DataFolder))
                {
                    return document.DataFolder;
                }
            }
        }
        catch (JsonException)
        {
            // A corrupt bootstrap file counts as none; the user chooses again.
        }

        return null;
    }

    /// <summary>
    /// Returns whether a folder lies inside the user's AppData (Local, LocalLow, Roaming) — refused as a data folder in every build: a
    /// packaged (Microsoft Store) app's new files there go to a private per-package copy that the helper tools it starts — FFmpeg,
    /// MKVToolNix — cannot see (the owner, 2026-11-22).
    /// </summary>
    /// <param name="folder">The folder chosen.</param>
    /// <returns><see langword="true"/> when the folder must be refused.</returns>
    public static bool IsInsideAppData(string folder)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return IsInsideAny(folder, [local, roaming, Path.GetDirectoryName(local.TrimEnd(Path.DirectorySeparatorChar)) ?? local]);
    }

    /// <summary>Returns whether a folder is one of the roots or lies below one (pure; tested).</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="roots">The roots (empty ones are skipped).</param>
    /// <returns><see langword="true"/> when inside.</returns>
    internal static bool IsInsideAny(string folder, IEnumerable<string?> roots)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder))
        {
            return false;
        }

        var full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
            {
                continue;
            }

            var top = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (full.Equals(top, StringComparison.OrdinalIgnoreCase) ||
                full.StartsWith(top + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Serialises the bootstrap document.</summary>
    /// <param name="dataFolder">The chosen data folder.</param>
    /// <returns>The JSON text.</returns>
    public static string Serialize(string dataFolder) =>
        JsonSerializer.Serialize(new BootstrapDocument { DataFolder = dataFolder }, new JsonSerializerOptions { WriteIndented = true });

    private sealed class BootstrapDocument
    {
        public string? DataFolder { get; set; }
    }
}
