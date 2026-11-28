using Kinorascope.Application.Transcoding;

namespace Kinorascope.Infrastructure.Media.Tools;

/// <summary>
/// Pure choices of what a click on <em>Download…</em> offers (no I/O): FFmpeg's newest release of the major version this version of
/// the app was tested with (a newer major only named, downloaded on the user's explicit click), and MKVToolNix' zip when the publisher
/// still has it and lists its checksum — otherwise its download page.
/// </summary>
public static class HelperToolReleasePolicy
{
    /// <summary>
    /// The FFmpeg major version this version of the app was tested with: FFmpeg 9.1 (gyan.dev, 20 November 2026) was measured against
    /// 8.1 on 2026-11-22 — the parsers, the health check, the bitrate reader, VMAF and the encoders. Raise it only after the next major
    /// version was tested the same way.
    /// </summary>
    public const int TestedFfmpegMajor = 9;

    /// <summary>Gets MKVToolNix' official download page for Windows (opened when the app cannot download it itself).</summary>
    public static Uri MkvToolNixDownloadPage { get; } = new("https://mkvtoolnix.download/downloads.html#windows");

    /// <summary>
    /// Chooses among FFmpeg's releases: the newest of the tested major version, and the newest of a higher major version when there is
    /// one. Releases whose version is not a plain number (<c>9.1</c>, <c>9.0.2</c> — not the dated git snapshots) are left out.
    /// </summary>
    /// <param name="releases">The releases found (any order).</param>
    /// <param name="testedMajor">The tested major version.</param>
    /// <returns>The tested release (or <see langword="null"/>) and a newer untested one (or <see langword="null"/>).</returns>
    public static (HelperToolRelease? Tested, HelperToolRelease? NewerUntested) ChooseFfmpeg(IEnumerable<HelperToolRelease> releases, int testedMajor)
    {
        ArgumentNullException.ThrowIfNull(releases);
        var numbered = releases
            .Select(release => (Release: release, Version: ParseVersion(release.Version)))
            .Where(entry => entry.Version is not null)
            .Select(entry => (entry.Release, Version: entry.Version!))
            .ToList();
        var tested = numbered.Where(entry => entry.Version.Major == testedMajor).OrderByDescending(entry => entry.Version).Select(entry => entry.Release).FirstOrDefault();
        var newer = numbered.Where(entry => entry.Version.Major > testedMajor).OrderByDescending(entry => entry.Version).Select(entry => entry.Release).FirstOrDefault();
        return (tested, newer);
    }

    /// <summary>Gets a value indicating whether a version belongs to the tested FFmpeg major version.</summary>
    /// <param name="version">A release version such as <c>9.1</c>.</param>
    /// <param name="testedMajor">The tested major version.</param>
    /// <returns><see langword="true"/> for the tested major version.</returns>
    public static bool IsTestedMajor(string version, int testedMajor) => ParseVersion(version)?.Major == testedMajor;

    /// <summary>
    /// Decides how MKVToolNix is offered: its zip with the publisher's SHA-256 when the zip is in the release folder and listed in
    /// <c>sha256sums.txt</c>; otherwise (the zip answered 404 / 410, the sums file is missing or does not name the zip) the publisher's
    /// download page, so the user installs it and chooses its folder.
    /// </summary>
    /// <param name="version">The latest version (from <c>latest-release.xml</c>).</param>
    /// <param name="zip">Address of <c>mkvtoolnix-64-bit-&lt;version&gt;.zip</c>.</param>
    /// <param name="zipFound">Whether the zip is there.</param>
    /// <param name="zipBytes">The zip's size, when the server named it.</param>
    /// <param name="sums">The release folder's <c>sha256sums.txt</c>, or <see langword="null"/> when it is missing.</param>
    /// <returns>The look-up.</returns>
    public static HelperToolLookup ChooseMkvToolNix(string version, Uri zip, bool zipFound, long? zipBytes, string? sums)
    {
        ArgumentNullException.ThrowIfNull(zip);
        var sha256 = sums is null ? null : HelperToolCatalog.FindSha256(sums, Path.GetFileName(zip.AbsolutePath));
        return zipFound && sha256 is not null
            ? new HelperToolLookup(HelperTool.MkvToolNix, new HelperToolRelease(HelperTool.MkvToolNix, version, zip, zipBytes, sha256, "mkvtoolnix.download"))
            : new HelperToolLookup(HelperTool.MkvToolNix, null, ManualDownloadPage: MkvToolNixDownloadPage);
    }

    /// <summary>Reads a plain release number (<c>9</c>, <c>9.1</c>, <c>9.0.2</c>).</summary>
    /// <param name="text">The text.</param>
    /// <returns>The version, or <see langword="null"/> for anything else.</returns>
    internal static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !text.All(c => char.IsAsciiDigit(c) || c == '.') || text.StartsWith('.') || text.EndsWith('.'))
        {
            return null;
        }

        var parts = text.Split('.');
        if (parts.Length > 4 || parts.Any(part => part.Length == 0))
        {
            return null;
        }

        return Version.TryParse(parts.Length == 1 ? text + ".0" : text, out var version) ? version : null;
    }
}
