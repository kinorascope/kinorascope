using System.Globalization;
using System.Text.RegularExpressions;
using Kinorascope.Domain.Catalog;

namespace Kinorascope.Infrastructure.Media.Probing;

/// <summary>
/// Fallback parser for the text that <c>ffmpeg -i</c> prints to stderr. Used when FFprobe cannot produce JSON —
/// e.g. OGM files named <c>.avi</c> whose vorbis header is broken ("Extradata missing"): FFprobe gives up while
/// FFmpeg still decodes the video (seen on dozens of real episodes).
/// </summary>
internal static partial class FfmpegInfoParser
{
    /// <summary>Parses the input description.</summary>
    /// <param name="text">stderr of <c>ffmpeg -hide_banner -i file</c>.</param>
    /// <returns>The profile, or <see langword="null"/> when no video stream is described.</returns>
    public static TechnicalProfile? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var video = VideoPattern().Match(text);
        if (!video.Success)
        {
            return null;
        }

        var container = InputPattern().Match(text) is { Success: true } input ? input.Groups["container"].Value : "unknown";
        var duration = TimeSpan.Zero;
        long? bitrate = null;
        if (DurationPattern().Match(text) is { Success: true } d)
        {
            duration = TimeSpan.ParseExact(d.Groups["duration"].Value, @"hh\:mm\:ss\.ff", CultureInfo.InvariantCulture);
            if (long.TryParse(d.Groups["bitrate"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var kbps))
            {
                bitrate = kbps * 1000;
            }
        }

        var width = int.Parse(video.Groups["width"].Value, CultureInfo.InvariantCulture);
        var height = int.Parse(video.Groups["height"].Value, CultureInfo.InvariantCulture);
        var fps = FpsPattern().Match(video.Value) is { Success: true } f
            ? double.Parse(f.Groups["fps"].Value, CultureInfo.InvariantCulture)
            : 0;
        var dar = DarPattern().Match(video.Value) is { Success: true } a ? a.Groups["dar"].Value : null;
        var pixelFormat = video.Groups["pixfmt"].Success ? video.Groups["pixfmt"].Value : null;
        var bitDepth = pixelFormat?.Contains("10", StringComparison.Ordinal) == true ? 10 : 8;

        var audio = AudioPattern().Matches(text)
            .Select(m => new AudioStreamInfo(m.Groups["codec"].Value, ParseChannels(m.Groups["layout"].Value), null))
            .ToList();

        return new TechnicalProfile(
            container,
            duration,
            bitrate,
            new VideoStreamInfo(video.Groups["codec"].Value, null, width, height, fps, bitDepth, pixelFormat, null, null, HdrFormat.Sdr,
                null, null, dar, null, null),
            audio,
            0);
    }

    private static int ParseChannels(string layout) => layout switch
    {
        "mono" => 1,
        "stereo" => 2,
        "5.1" or "5.1(side)" => 6,
        "7.1" => 8,
        _ => int.TryParse(layout.Split(' ')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var channels) ? channels : 0,
    };

    [GeneratedRegex(@"Input #0, (?<container>[^,]+), from", RegexOptions.CultureInvariant)]
    private static partial Regex InputPattern();

    [GeneratedRegex(@"Duration: (?<duration>\d{2}:\d{2}:\d{2}\.\d{2}),.*?bitrate: (?<bitrate>\d+) kb/s", RegexOptions.CultureInvariant)]
    private static partial Regex DurationPattern();

    [GeneratedRegex(@"Stream #0:\d+(?:\[[^\]]*\])?(?:\([^)]*\))?: Video: (?<codec>[a-z0-9_]+)[^,\n]*,\s*(?<pixfmt>[a-z0-9_]+)?[^\n]*?(?<width>\d{2,5})x(?<height>\d{2,5})[^\n]*",
        RegexOptions.CultureInvariant)]
    private static partial Regex VideoPattern();

    [GeneratedRegex(@"Stream #0:\d+(?:\[[^\]]*\])?(?:\([^)]*\))?: Audio: (?<codec>[a-z0-9_]+)[^,\n]*, \d+ Hz, (?<layout>[^,\n]+)", RegexOptions.CultureInvariant)]
    private static partial Regex AudioPattern();

    [GeneratedRegex(@"(?<fps>\d+(?:\.\d+)?) fps", RegexOptions.CultureInvariant)]
    private static partial Regex FpsPattern();

    [GeneratedRegex(@"DAR (?<dar>\d+:\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex DarPattern();
}
