using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Infrastructure.Processes;

namespace Kinorascope.Infrastructure.Media.Tools;

/// <summary>
/// Finds the helper tools of the encoder: path set in Settings → the app's tools folder → PATH → known install folders
/// (MKVToolNix in Program Files). Versions and the HDR10+ probe are cached per executable path.
/// </summary>
/// <param name="ffmpegLocator">FFmpeg locator.</param>
/// <param name="settings">Settings.</param>
/// <param name="dataFolder">Data folder (tools folder, working directory).</param>
/// <param name="runner">Process runner.</param>
/// <param name="logger">Logger.</param>
public sealed partial class HelperToolLocator(
    FfmpegToolLocator ffmpegLocator,
    ISettingsStore settings,
    IDataFolder dataFolder,
    ExternalProcessRunner runner,
    ILogger<HelperToolLocator> logger)
{
    private static readonly TimeSpan ToolTimeout = TimeSpan.FromSeconds(20);
    private readonly ConcurrentDictionary<string, string?> _versions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _hdr10Plus = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets the folder prefix used in the tools folder for a tool.</summary>
    /// <param name="tool">The tool.</param>
    /// <returns>The prefix.</returns>
    public static string FolderName(HelperTool tool) => tool switch
    {
        HelperTool.Ffmpeg => "ffmpeg",
        HelperTool.MkvToolNix => "mkvtoolnix",
        HelperTool.DoviTool => "dovi_tool",
        HelperTool.Hdr10PlusTool => "hdr10plus_tool",
        _ => throw new ArgumentOutOfRangeException(nameof(tool), tool, null),
    };

    /// <summary>Gets the main executable of a tool.</summary>
    /// <param name="tool">The tool.</param>
    /// <returns>The file name.</returns>
    public static string Executable(HelperTool tool) => tool switch
    {
        HelperTool.Ffmpeg => "ffmpeg.exe",
        HelperTool.MkvToolNix => "mkvmerge.exe",
        HelperTool.DoviTool => "dovi_tool.exe",
        HelperTool.Hdr10PlusTool => "hdr10plus_tool.exe",
        _ => throw new ArgumentOutOfRangeException(nameof(tool), tool, null),
    };

    /// <summary>Finds a tool (no version).</summary>
    /// <param name="tool">The tool.</param>
    /// <returns>Path and how it was found, or <see langword="null"/> values.</returns>
    public (string? Path, string? Source) Find(HelperTool tool)
    {
        var media = settings.Current.MediaTools;
        if (tool == HelperTool.Ffmpeg)
        {
            return (ffmpegLocator.FindFfmpeg(), ffmpegLocator.DescribeFfmpegSource());
        }

        var executable = Executable(tool);
        var configured = tool switch
        {
            HelperTool.MkvToolNix => media.MkvToolNixFolder is { Length: > 0 } folder ? Path.Combine(folder, executable) : null,
            HelperTool.DoviTool => media.DoviToolPath,
            _ => media.Hdr10PlusToolPath,
        };
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return File.Exists(configured) ? (configured, "Settings") : (null, null);
        }

        if (HelperToolFolders.FindNewest(dataFolder.ToolsRoot, FolderName(tool), executable) is { } downloaded)
        {
            return (downloaded, "Tools folder");
        }

        var onPath = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.Combine(folder.Trim(), executable))
            .FirstOrDefault(File.Exists);
        if (onPath is not null)
        {
            return (onPath, "PATH");
        }

        if (tool == HelperTool.MkvToolNix)
        {
            var installed = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
                .Select(special => Path.Combine(Environment.GetFolderPath(special), "MKVToolNix", executable))
                .FirstOrDefault(File.Exists);
            if (installed is not null)
            {
                return (installed, "Installed");
            }
        }

        return (null, null);
    }

    /// <summary>Returns the path of a companion executable of MKVToolNix (e.g. <c>mkvpropedit.exe</c>).</summary>
    /// <param name="executable">File name.</param>
    /// <returns>The path, or <see langword="null"/>.</returns>
    public string? FindMkvToolNixCompanion(string executable)
    {
        var (mkvmerge, _) = Find(HelperTool.MkvToolNix);
        var path = mkvmerge is null ? null : Path.Combine(Path.GetDirectoryName(mkvmerge) ?? string.Empty, executable);
        return path is not null && File.Exists(path) ? path : null;
    }

    /// <summary>Finds every tool with its version.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Status per tool.</returns>
    public async Task<IReadOnlyList<HelperToolStatus>> FindAllAsync(CancellationToken cancellationToken)
    {
        var result = new List<HelperToolStatus>();
        foreach (var tool in Enum.GetValues<HelperTool>())
        {
            result.Add(await FindWithVersionAsync(tool, cancellationToken).ConfigureAwait(false));
        }

        return result;
    }

    /// <summary>Finds one tool with the version it reports.</summary>
    /// <param name="tool">The tool.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Where it was found and its version.</returns>
    public async Task<HelperToolStatus> FindWithVersionAsync(HelperTool tool, CancellationToken cancellationToken)
    {
        var (path, source) = Find(tool);
        var version = path is null ? null : await VersionAsync(tool, path, cancellationToken).ConfigureAwait(false);
        return new HelperToolStatus(tool, path, version, source);
    }

    /// <summary>Returns what the tools and the FFmpeg build can do for HDR10+ / Dolby Vision.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The capabilities.</returns>
    public async Task<HdrCapabilities> GetHdrCapabilitiesAsync(CancellationToken cancellationToken)
    {
        var ffmpeg = ffmpegLocator.FindFfmpeg();
        var x265Hdr10Plus = ffmpeg is not null && await X265SupportsHdr10PlusAsync(ffmpeg, cancellationToken).ConfigureAwait(false);
        return new HdrCapabilities(Find(HelperTool.DoviTool).Path is not null, Find(HelperTool.Hdr10PlusTool).Path is not null, x265Hdr10Plus);
    }

    private async Task<string?> VersionAsync(HelperTool tool, string path, CancellationToken cancellationToken)
    {
        if (_versions.TryGetValue(path, out var cached))
        {
            return cached;
        }

        string? version = null;
        try
        {
            var result = await runner.RunAsync(
                new ProcessRequest(path, [tool == HelperTool.Ffmpeg ? "-version" : "--version"], dataFolder.TempRoot, ToolTimeout),
                null,
                cancellationToken).ConfigureAwait(false);
            var firstLine = (result.StandardOutput + "\n" + result.StandardError).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            version = firstLine is null ? null : ParseVersion(tool, firstLine);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            logger.LogWarning(ex, "{Tool} at {Path} could not be started", tool, path);
        }

        _versions[path] = version;
        return version;
    }

    /// <summary>Extracts the version from a tool's first output line.</summary>
    /// <param name="tool">The tool.</param>
    /// <param name="firstLine">E.g. <c>ffmpeg version 8.1-full_build-www.gyan.dev</c>, <c>mkvmerge v101.0 ('…') 64-bit</c>, <c>dovi_tool 2.3.4</c>.</param>
    /// <returns>The version text.</returns>
    internal static string? ParseVersion(HelperTool tool, string firstLine)
    {
        var match = tool == HelperTool.Ffmpeg ? FfmpegVersion().Match(firstLine) : ToolVersion().Match(firstLine);
        return match.Success ? match.Groups[1].Value : null;
    }

    private async Task<bool> X265SupportsHdr10PlusAsync(string ffmpeg, CancellationToken cancellationToken)
    {
        if (_hdr10Plus.TryGetValue(ffmpeg, out var cached))
        {
            return cached;
        }

        // A libx265 built with HDR10+ tries to open the file ("Unable to open tone-map file"); without it, it warns
        // "--dhdr10-info disabled" and ignores the option (x265 encoder.cpp). Measured on the user's gyan.dev 8.1 build: supported.
        var result = await runner.RunAsync(
            new ProcessRequest(
                ffmpeg,
                ["-hide_banner", "-nostdin", "-f", "lavfi", "-i", "testsrc2=s=128x128:d=0.1", "-pix_fmt", "yuv420p10le", "-c:v", "libx265",
                 "-x265-params", "dhdr10-info=missing-hdr10plus-probe.json", "-f", "null", "-"],
                dataFolder.TempRoot,
                ToolTimeout),
            null,
            cancellationToken).ConfigureAwait(false);
        var supported = result.StandardError.Contains("Unable to open tone-map file", StringComparison.OrdinalIgnoreCase);
        logger.LogInformation("libx265 of {Ffmpeg} {Support} HDR10+ (dhdr10-info)", ffmpeg, supported ? "supports" : "does not support");
        _hdr10Plus[ffmpeg] = supported;
        return supported;
    }

    [GeneratedRegex(@"version\s+n?([0-9][\w.\-]*)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex FfmpegVersion();

    [GeneratedRegex(@"\bv?([0-9]+(?:\.[0-9]+)+)", RegexOptions.CultureInvariant)]
    private static partial Regex ToolVersion();
}
