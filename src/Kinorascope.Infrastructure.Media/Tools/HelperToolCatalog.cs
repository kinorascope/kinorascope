using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Infrastructure.FileSystem;

namespace Kinorascope.Infrastructure.Media.Tools;

/// <summary>
/// Finds the helper tools and downloads a missing one on the user's click — only from the official source over
/// HTTPS: dovi_tool / hdr10plus_tool from their GitHub releases (quietvoid), FFmpeg from gyan.dev's GitHub mirror (the build
/// ffmpeg.org links to; zip with a published digest — the newest release of the tested major version,
/// <see cref="HelperToolReleasePolicy.TestedFfmpegMajor"/>; a newer major version only named), MKVToolNix from mkvtoolnix.download
/// (zip + <c>sha256sums.txt</c>; without them its download page). The publisher's SHA-256 is checked; every release is unpacked into
/// its own folder of the tools folder, nothing is overwritten or deleted, nothing is downloaded automatically.
/// </summary>
public sealed partial class HelperToolCatalog : IHelperToolCatalog, IDisposable
{
    private static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "api.github.com", "github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com", "mkvtoolnix.download",
    };

    /// <summary>Pages of 100 releases read at most while looking for the tested FFmpeg major version.</summary>
    private const int FfmpegPages = 3;

    private readonly HelperToolLocator _locator;
    private readonly GuardedFileSystem _fileSystem;
    private readonly IDataFolder _dataFolder;
    private readonly ILogger<HelperToolCatalog> _logger;
    private readonly HttpClient _http;

    /// <summary>Initializes a new instance of the <see cref="HelperToolCatalog"/> class.</summary>
    /// <param name="locator">Tool locator.</param>
    /// <param name="fileSystem">Guarded file system (downloads and unpacking).</param>
    /// <param name="dataFolder">Data folder (tools folder, temp).</param>
    /// <param name="logger">Logger.</param>
    /// <param name="handler">HTTP handler (tests), or <see langword="null"/>.</param>
    public HelperToolCatalog(HelperToolLocator locator, GuardedFileSystem fileSystem, IDataFolder dataFolder, ILogger<HelperToolCatalog> logger, HttpMessageHandler? handler = null)
    {
        _locator = locator;
        _fileSystem = fileSystem;
        _dataFolder = dataFolder;
        _logger = logger;
        _http = new HttpClient(handler ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) }) { Timeout = TimeSpan.FromMinutes(30) };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Kinorascope", typeof(HelperToolCatalog).Assembly.GetName().Version?.ToString(3) ?? "1.0"));
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<HelperToolStatus>> FindAllAsync(CancellationToken cancellationToken) => _locator.FindAllAsync(cancellationToken);

    /// <inheritdoc />
    public Task<HdrCapabilities> GetHdrCapabilitiesAsync(CancellationToken cancellationToken) => _locator.GetHdrCapabilitiesAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<Result<HelperToolLookup>> LookUpAsync(HelperTool tool, CancellationToken cancellationToken)
    {
        try
        {
            var lookup = tool switch
            {
                HelperTool.DoviTool => Found(await GitHubAsync(tool, "quietvoid/dovi_tool", DoviAsset(), cancellationToken).ConfigureAwait(false)),
                HelperTool.Hdr10PlusTool => Found(await GitHubAsync(tool, "quietvoid/hdr10plus_tool", Hdr10PlusAsset(), cancellationToken).ConfigureAwait(false)),
                HelperTool.Ffmpeg => await FfmpegAsync(cancellationToken).ConfigureAwait(false),
                HelperTool.MkvToolNix => await MkvToolNixAsync(cancellationToken).ConfigureAwait(false),
                _ => Fail<HelperToolLookup>("Tools.Unknown", "Unknown tool."),
            };
            if (lookup.IsSuccess)
            {
                var found = lookup.Value;
                _logger.LogInformation("Looked up {Tool}: offered {Release}, newer untested {Newer}, download page {Page}", tool,
                    found.Release?.Version ?? "-", found.NewerUntested?.Version ?? "-", found.ManualDownloadPage?.AbsoluteUri ?? "-");
            }

            return lookup;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or System.Xml.XmlException or TaskCanceledException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Looking up the latest {Tool} failed", tool);
            return Fail<HelperToolLookup>("Tools.LookupFailed", $"The latest version could not be looked up: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<Result<HelperToolStatus>> InstallAsync(HelperToolRelease release, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (!IsAllowed(release.Url))
        {
            return Fail<HelperToolStatus>("Tools.UntrustedSource", $"Downloads are only allowed from the official sources (not {release.Url.Host}).");
        }

        var name = HelperToolLocator.FolderName(release.Tool);
        var target = HelperToolFolders.ReleaseFolder(_dataFolder.ToolsRoot, name, release.Version);
        if (Directory.Exists(target))
        {
            return Fail<HelperToolStatus>("Tools.AlreadyInstalled", $"{name} {release.Version} is already in the tools folder.");
        }

        var download = Path.Combine(_dataFolder.TempRoot, "downloads", $"{name}-{release.Version}-{Guid.NewGuid():N}.zip");
        try
        {
            _logger.LogInformation("Downloading {Tool} {Version} from {Url}", name, release.Version, release.Url);
            using var response = await _http.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.RequestMessage?.RequestUri is { } final && !IsAllowed(final))
            {
                return Fail<HelperToolStatus>("Tools.UntrustedSource", $"The download was redirected to an unexpected host ({final.Host}).");
            }

            response.EnsureSuccessStatusCode();
            string hash;
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var output = _fileSystem.CreateBinaryFile(download))
            {
                hash = await CopyWithHashAsync(input, output, progress, cancellationToken).ConfigureAwait(false);
            }

            if (release.Sha256 is { } expected && !string.Equals(expected, hash, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning("Checksum mismatch for {Tool} {Version}: expected {Expected}, got {Actual}", name, release.Version, expected, hash);
                return Fail<HelperToolStatus>("Tools.ChecksumMismatch", "The download does not match the publisher's checksum — nothing was installed.");
            }

            _fileSystem.ExtractZip(download, target);
            var executable = Directory.EnumerateFiles(target, HelperToolLocator.Executable(release.Tool), SearchOption.AllDirectories).FirstOrDefault();
            if (executable is null)
            {
                return Fail<HelperToolStatus>("Tools.ExecutableMissing", $"The archive has no {HelperToolLocator.Executable(release.Tool)}.");
            }

            _logger.LogInformation("Installed {Tool} {Version} to {Folder} (SHA-256 {Hash}{Checked})", name, release.Version, target, hash,
                release.Sha256 is null ? ", no published checksum" : ", matches the publisher's");
            var status = (await _locator.FindAllAsync(cancellationToken).ConfigureAwait(false)).Single(s => s.Tool == release.Tool);
            return Result.Success(status);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Installing {Tool} {Version} failed", name, release.Version);
            return Fail<HelperToolStatus>("Tools.InstallFailed", $"The download or unpacking failed: {ex.Message}");
        }
        finally
        {
            // The archive is the app's own temporary file.
            _fileSystem.DeleteFileIfExists(download);
        }
    }

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();

    /// <summary>Picks the release asset from a GitHub "latest release" answer.</summary>
    /// <param name="tool">The tool.</param>
    /// <param name="json">GitHub API JSON.</param>
    /// <param name="assetPattern">Pattern of the Windows x64 zip.</param>
    /// <param name="repository">user/name.</param>
    /// <returns>The release, or why none fits.</returns>
    internal static Result<HelperToolRelease> ParseGitHubRelease(HelperTool tool, string json, Regex assetPattern, string repository)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (VersionOf(root) is null || !root.TryGetProperty("assets", out _))
        {
            return Fail<HelperToolRelease>("Tools.NoRelease", $"github.com/{repository} has no release.");
        }

        return ReadRelease(tool, root, assetPattern, repository) is { } release
            ? Result.Success(release)
            : Fail<HelperToolRelease>("Tools.NoWindowsBuild", $"The latest release of github.com/{repository} has no Windows x64 zip.");
    }

    /// <summary>
    /// Reads a GitHub "list releases" answer: every published release (no draft, no pre-release) with a Windows x64 zip, in the
    /// answer's order.
    /// </summary>
    /// <param name="tool">The tool.</param>
    /// <param name="json">GitHub API JSON (an array).</param>
    /// <param name="assetPattern">Pattern of the Windows x64 zip.</param>
    /// <param name="repository">user/name.</param>
    /// <returns>The releases.</returns>
    internal static IReadOnlyList<HelperToolRelease> ParseGitHubReleases(HelperTool tool, string json, Regex assetPattern, string repository)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException($"github.com/{repository} did not answer with a list of releases.");
        }

        var releases = new List<HelperToolRelease>();
        foreach (var root in document.RootElement.EnumerateArray())
        {
            var draft = root.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True;
            var preRelease = root.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True;
            if (!draft && !preRelease && ReadRelease(tool, root, assetPattern, repository) is { } release)
            {
                releases.Add(release);
            }
        }

        return releases;
    }

    /// <summary>Reads the version from MKVToolNix' <c>latest-release.xml</c>.</summary>
    /// <param name="xml">The XML.</param>
    /// <returns>The version, or <see langword="null"/>.</returns>
    internal static string? ParseMkvToolNixVersion(string xml)
    {
        var document = XDocument.Parse(xml);
        var version = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "latest-source")?
            .Elements().FirstOrDefault(e => e.Name.LocalName == "version")?.Value.Trim();
        return version is not null && MkvToolNixVersion().IsMatch(version) ? version : null;
    }

    /// <summary>Finds a file's hash in a <c>sha256sums.txt</c> (<c>hash  name</c> lines).</summary>
    /// <param name="sums">The file content.</param>
    /// <param name="fileName">File name.</param>
    /// <returns>The hash, or <see langword="null"/>.</returns>
    internal static string? FindSha256(string sums, string fileName) =>
        sums.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split([' ', '\t', '*'], 2, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length == 2 && parts[1].Trim().TrimStart('*').Equals(fileName, StringComparison.OrdinalIgnoreCase))
            .Select(parts => parts[0].Trim())
            .FirstOrDefault(hash => hash.Length == 64);

    private static Result<HelperToolLookup> Found(Result<HelperToolRelease> release) =>
        release.IsSuccess ? Result.Success(new HelperToolLookup(release.Value.Tool, release.Value)) : Result.Failure<HelperToolLookup>(release.Error!);

    private static string? VersionOf(JsonElement release)
    {
        var version = release.TryGetProperty("tag_name", out var tag) && tag.ValueKind == JsonValueKind.String ? tag.GetString()?.TrimStart('v') : null;
        return string.IsNullOrWhiteSpace(version) ? null : version;
    }

    private static HelperToolRelease? ReadRelease(HelperTool tool, JsonElement root, Regex assetPattern, string repository)
    {
        if (VersionOf(root) is not { } version || !root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (name is null || !assetPattern.IsMatch(name))
            {
                continue;
            }

            var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
            if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            {
                continue;
            }

            var size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var bytes) ? bytes : (long?)null;
            var digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
            var sha256 = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..] : null;
            return new HelperToolRelease(tool, version, uri, size, sha256, $"github.com/{repository}");
        }

        return null;
    }

    private async Task<Result<HelperToolRelease>> GitHubAsync(HelperTool tool, string repository, Regex assetPattern, CancellationToken cancellationToken)
    {
        var json = await GitHubJsonAsync($"https://api.github.com/repos/{repository}/releases/latest", cancellationToken).ConfigureAwait(false);
        return ParseGitHubRelease(tool, json, assetPattern, repository);
    }

    private async Task<string> GitHubJsonAsync(string address, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// FFmpeg: gyan.dev's releases, newest first (one page of 100 holds months of them, the dated git snapshots included); more pages
    /// only while no release of the tested major version was seen.
    /// </summary>
    private async Task<Result<HelperToolLookup>> FfmpegAsync(CancellationToken cancellationToken)
    {
        const string Repository = "GyanD/codexffmpeg";
        var releases = new List<HelperToolRelease>();
        for (var page = 1; page <= FfmpegPages; page++)
        {
            var json = await GitHubJsonAsync($"https://api.github.com/repos/{Repository}/releases?per_page=100&page={page}", cancellationToken).ConfigureAwait(false);
            releases.AddRange(ParseGitHubReleases(HelperTool.Ffmpeg, json, FfmpegAsset(), Repository));
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.GetArrayLength() < 100 ||
                releases.Exists(release => HelperToolReleasePolicy.IsTestedMajor(release.Version, HelperToolReleasePolicy.TestedFfmpegMajor)))
            {
                break;
            }
        }

        var (tested, newer) = HelperToolReleasePolicy.ChooseFfmpeg(releases, HelperToolReleasePolicy.TestedFfmpegMajor);
        return tested is null && newer is null
            ? Fail<HelperToolLookup>("Tools.NoWindowsBuild", $"github.com/{Repository} has no FFmpeg release with a Windows x64 zip.")
            : Result.Success(new HelperToolLookup(HelperTool.Ffmpeg, tested, newer));
    }

    /// <summary>
    /// MKVToolNix: the version from <c>latest-release.xml</c>, then whether the release folder still holds the zip (the download page
    /// links only the installer and the 7-Zip archive) and lists it in <c>sha256sums.txt</c> — otherwise the download page.
    /// </summary>
    private async Task<Result<HelperToolLookup>> MkvToolNixAsync(CancellationToken cancellationToken)
    {
        var xml = await _http.GetStringAsync(new Uri("https://mkvtoolnix.download/latest-release.xml"), cancellationToken).ConfigureAwait(false);
        if (ParseMkvToolNixVersion(xml) is not { } version)
        {
            return Fail<HelperToolLookup>("Tools.NoRelease", "mkvtoolnix.download did not name a latest version.");
        }

        var folder = $"https://mkvtoolnix.download/windows/releases/{version}/";
        var zip = new Uri(folder + $"mkvtoolnix-64-bit-{version}.zip");
        var (zipFound, zipBytes) = await ProbeAsync(zip, cancellationToken).ConfigureAwait(false);
        var sums = zipFound ? await GetIfPresentAsync(new Uri(folder + "sha256sums.txt"), cancellationToken).ConfigureAwait(false) : null;
        if (!zipFound || sums is null)
        {
            _logger.LogWarning("MKVToolNix {Version}: the zip {Zip} is {State}, sha256sums.txt {Sums}", version, zip, zipFound ? "there" : "not there",
                sums is null ? "missing" : "present");
        }

        return Result.Success(HelperToolReleasePolicy.ChooseMkvToolNix(version, zip, zipFound, zipBytes, sums));
    }

    /// <summary>Asks whether a file is there without downloading it (HEAD; a GET of the headers when HEAD is refused).</summary>
    private async Task<(bool Found, long? Bytes)> ProbeAsync(Uri address, CancellationToken cancellationToken)
    {
        using var head = new HttpRequestMessage(HttpMethod.Head, address);
        using var response = await _http.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.MethodNotAllowed)
        {
            using var get = await _http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            return Answer(get);
        }

        return Answer(response);

        static (bool Found, long? Bytes) Answer(HttpResponseMessage response)
        {
            if (IsGone(response.StatusCode))
            {
                return (false, null);
            }

            response.EnsureSuccessStatusCode();
            return (true, response.Content.Headers.ContentLength);
        }
    }

    /// <summary>Downloads a small text file, or <see langword="null"/> when the server says it is not there (404 / 410).</summary>
    private async Task<string?> GetIfPresentAsync(Uri address, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(address, cancellationToken).ConfigureAwait(false);
        if (IsGone(response.StatusCode))
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    private static bool IsGone(HttpStatusCode status) => status is HttpStatusCode.NotFound or HttpStatusCode.Gone;

    private static async Task<string> CopyWithHashAsync(Stream input, Stream output, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[256 * 1024];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            sha.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            total += read;
            progress?.Report(total);
        }

        return Convert.ToHexString(sha.GetHashAndReset()).ToLower(CultureInfo.InvariantCulture);
    }

    private static bool IsAllowed(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && AllowedHosts.Contains(uri.Host);

    private static Result<T> Fail<T>(string code, string message) => Result.Failure<T>(new Error(code, message));

    [GeneratedRegex(@"^dovi_tool-[0-9.]+-x86_64-pc-windows-msvc\.zip$", RegexOptions.CultureInvariant)]
    private static partial Regex DoviAsset();

    [GeneratedRegex(@"^hdr10plus_tool-[0-9.]+-x86_64-pc-windows-msvc\.zip$", RegexOptions.CultureInvariant)]
    private static partial Regex Hdr10PlusAsset();

    [GeneratedRegex(@"^ffmpeg-[0-9.]+-full_build\.zip$", RegexOptions.CultureInvariant)]
    private static partial Regex FfmpegAsset();

    [GeneratedRegex(@"^[0-9]+(\.[0-9]+){1,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex MkvToolNixVersion();
}
