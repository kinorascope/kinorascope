using System.Globalization;
using System.Text;
using System.Text.Json;
using Kinorascope.Application.Analysis;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;

namespace Kinorascope.Infrastructure.ClaudeCli.Assessment;

/// <summary>How frames reach the model.</summary>
public enum ImageTransport
{
    /// <summary>Base64 image blocks in a <c>stream-json</c> user message on stdin (default; verified, not documented).</summary>
    Base64StreamJson = 0,

    /// <summary>Absolute file paths in the prompt plus the <c>Read</c> tool (documented fallback).</summary>
    FilePathReadTool = 1,
}

/// <summary>Builds the user message of an assessment: the images and one text block with the technical context.</summary>
public static class VisionMessageBuilder
{
    /// <summary>Builds the one-line <c>stream-json</c> user message with base64 image blocks.</summary>
    /// <param name="request">The request.</param>
    /// <param name="readAllBytes">Reads an image (injected for tests).</param>
    /// <returns>The JSON line.</returns>
    public static string BuildStreamJsonMessage(VisionAssessmentRequest request, Func<string, byte[]> readAllBytes)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(readAllBytes);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "user");
            writer.WriteStartObject("message");
            writer.WriteString("role", "user");
            writer.WriteStartArray("content");
            foreach (var image in request.Images)
            {
                writer.WriteStartObject();
                writer.WriteString("type", "image");
                writer.WriteStartObject("source");
                writer.WriteString("type", "base64");
                writer.WriteString("media_type", "image/jpeg");
                writer.WriteBase64String("data", readAllBytes(image.AbsolutePath));
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteStartObject();
            writer.WriteString("type", "text");
            writer.WriteString("text", BuildText(request, includePaths: false));
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>Builds the text block (technical context, image legend and the instruction).</summary>
    /// <param name="request">The request.</param>
    /// <param name="includePaths">List absolute image paths to read (file-path transport).</param>
    /// <returns>The text.</returns>
    public static string BuildText(VisionAssessmentRequest request, bool includePaths)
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
