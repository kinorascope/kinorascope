using System.Globalization;
using System.Text;
using Kinorascope.Application.Analysis;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;

namespace Kinorascope.Infrastructure.Vision;

/// <summary>The text block of an assessment — the same for every provider: the technical context, the image legend and the instruction.</summary>
public static class VisionText
{
    /// <summary>Builds the text block.</summary>
    /// <param name="request">The request.</param>
    /// <param name="includePaths">List absolute image paths to read (the Claude Code file-path transport).</param>
    /// <returns>The text.</returns>
    public static string Build(VisionAssessmentRequest request, bool includePaths)
    {
        ArgumentNullException.ThrowIfNull(request);
        var m = request.Metadata;
        var c = CultureInfo.InvariantCulture;
        var text = new StringBuilder();

        var kind = m.LibraryKind == LibraryKind.Series ? "TV episode" : "Movie";
        text.Append(c, $"{kind}: ");
        text.AppendLine(m.Title is null ? "(title withheld)" : m.Year is { } year ? $"{m.Title} ({year})" : m.Title);

        text.Append(c, $"File: {m.Container}, {m.Codec}, {m.Width}x{m.Height}");
        if (m.FrameRate > 0)
        {
            text.Append(c, $", {m.FrameRate:0.###} fps");
        }

        if (m.BitrateKbps is { } bitrate)
        {
            text.Append(c, $", {bitrate} kbps");
        }

        if (m.BitsPerPixel is { } bpp)
        {
            text.Append(c, $", {bpp:0.000} bits/pixel");
        }

        if (m.DurationMinutes is { } minutes)
        {
            text.Append(c, $", {minutes:0} min");
        }

        if (m.PartCount > 1)
        {
            text.Append(c, $", {m.PartCount} parts");
        }

        text.AppendLine(".");
        if (m.HdrFormat != HdrFormat.Sdr)
        {
            text.AppendLine(m.FramesTonemapped
                ? $"HDR: {m.HdrFormat}; the frames were tonemapped to SDR."
                : $"HDR: {m.HdrFormat}; the frames are NOT tonemapped (colours may look washed out — not a defect).");
        }

        text.AppendLine("Images:");
        var position = 1;
        foreach (var image in request.Images)
        {
            var what = image.Kind == FrameKind.NativeCrop ? "native 1:1 crop" : "full frame";
            text.Append(c, $"{position}. {what} at {FormatTime(image.Timestamp)}");
            if (includePaths)
            {
                text.Append(c, $" — {image.AbsolutePath}");
            }

            text.AppendLine();
            position++;
        }

        if (includePaths)
        {
            text.AppendLine("Read every image file listed above with the Read tool before answering.");
        }

        text.Append("Rate the quality of this copy per the rubric and return ONLY the structured output.");
        return text.ToString();
    }

    private static string FormatTime(TimeSpan time) =>
        time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss", CultureInfo.InvariantCulture);
}
