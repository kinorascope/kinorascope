using System.Text;
using System.Text.Json;
using Kinorascope.Application.Analysis;
using Kinorascope.Infrastructure.Vision;

namespace Kinorascope.Infrastructure.ClaudeCli.Assessment;

/// <summary>How frames reach the model.</summary>
public enum ImageTransport
{
    /// <summary>Base64 image blocks in a <c>stream-json</c> user message on stdin (default; verified, not documented).</summary>
    Base64StreamJson = 0,

    /// <summary>Absolute file paths in the prompt plus the <c>Read</c> tool (documented fallback).</summary>
    FilePathReadTool = 1,
}

/// <summary>Builds the Claude Code user message of an assessment: the images and the shared text block (<see cref="VisionText"/>).</summary>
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
            writer.WriteString("text", VisionText.Build(request, includePaths: false));
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
