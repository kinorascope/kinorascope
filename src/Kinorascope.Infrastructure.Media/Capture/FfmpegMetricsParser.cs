using System.Globalization;
using Kinorascope.Domain.Analysis;

namespace Kinorascope.Infrastructure.Media.Capture;

/// <summary>
/// Parses the <c>metadata=mode=print</c> output of <c>signalstats</c>, <c>blurdetect</c> and <c>blockdetect</c>.
/// Only the first block is used (the filter may print once per filtered frame). Non-finite values (<c>nan</c>, <c>inf</c> —
/// e.g. <c>blockdetect</c> on a uniformly black frame) are ignored, because SQLite cannot store NaN.
/// </summary>
internal static class FfmpegMetricsParser
{
    /// <summary>Parses the metrics text.</summary>
    /// <param name="text">Content of the metrics file.</param>
    /// <returns>The metrics, or <see langword="null"/> when a required value is missing.</returns>
    public static FrameMetrics? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("frame:", StringComparison.Ordinal) && values.Count > 0)
            {
                break; // second frame block
            }

            var separator = line.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            var key = line[..separator];
            if (!values.ContainsKey(key) &&
                double.TryParse(line[(separator + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
                double.IsFinite(value))
            {
                values[key] = value;
            }
        }

        if (!values.TryGetValue("lavfi.signalstats.YAVG", out var average) ||
            !values.TryGetValue("lavfi.signalstats.YMIN", out var minimum) ||
            !values.TryGetValue("lavfi.signalstats.YMAX", out var maximum))
        {
            return null;
        }

        var bitDepthScale = maximum > 255 ? 255.0 / 1023.0 : 1.0;
        return new FrameMetrics(
            average * bitDepthScale,
            minimum * bitDepthScale,
            maximum * bitDepthScale,
            values.GetValueOrDefault("lavfi.signalstats.SATAVG") * bitDepthScale,
            values.GetValueOrDefault("lavfi.blur"),
            values.GetValueOrDefault("lavfi.block"));
    }
}
