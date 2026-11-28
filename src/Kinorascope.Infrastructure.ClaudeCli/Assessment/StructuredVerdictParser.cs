using System.Text.Json;
using Kinorascope.Application.Analysis;
using Kinorascope.Domain.Analysis;

namespace Kinorascope.Infrastructure.ClaudeCli.Assessment;

/// <summary>
/// Converts the structured output (schema v1) into a <see cref="VisionVerdict"/>. Tolerant of unknown enum values
/// (mapped to <see cref="SourceType.Unknown"/> / ignored flags); strict about the score.
/// </summary>
public static class StructuredVerdictParser
{
    /// <summary>Parses the structured output.</summary>
    /// <param name="json">The JSON object (<c>result.structured_output</c>, or <c>result.result</c> as a fallback).</param>
    /// <param name="modelId">Resolved model id.</param>
    /// <param name="promptVersion">Prompt version.</param>
    /// <returns>The verdict, or <see langword="null"/> when the JSON is not a valid verdict.</returns>
    public static VisionVerdict? Parse(string? json, string modelId, string promptVersion)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(ExtractObject(json));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("score", out var scoreElement) ||
                scoreElement.ValueKind != JsonValueKind.Number ||
                !double.IsFinite(scoreElement.GetDouble()))
            {
                return null;
            }

            var sourceType = root.TryGetProperty("sourceType", out var source) && source.ValueKind == JsonValueKind.String &&
                             Enum.TryParse<SourceType>(source.GetString(), ignoreCase: true, out var parsedSource) &&
                             Enum.IsDefined(parsedSource)
                ? parsedSource
                : SourceType.Unknown;

            var flags = QualityFlags.None;
            if (root.TryGetProperty("flags", out var flagArray) && flagArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var flag in flagArray.EnumerateArray())
                {
                    if (flag.ValueKind == JsonValueKind.String &&
                        Enum.TryParse<QualityFlags>(flag.GetString(), ignoreCase: true, out var parsedFlag) &&
                        Enum.IsDefined(parsedFlag))
                    {
                        flags |= parsedFlag;
                    }
                }
            }

            var notes = new List<FrameNote>();
            if (root.TryGetProperty("frames", out var frames) && frames.ValueKind == JsonValueKind.Array)
            {
                foreach (var frame in frames.EnumerateArray())
                {
                    if (frame.ValueKind != JsonValueKind.Object ||
                        !frame.TryGetProperty("note", out var note) || note.ValueKind != JsonValueKind.String ||
                        string.IsNullOrWhiteSpace(note.GetString()))
                    {
                        continue;
                    }

                    var index = frame.TryGetProperty("index", out var i) && i.ValueKind == JsonValueKind.Number ? i.GetInt32() : notes.Count + 1;
                    double? frameScore = frame.TryGetProperty("score", out var s) && s.ValueKind == JsonValueKind.Number && double.IsFinite(s.GetDouble())
                        ? Math.Clamp(s.GetDouble(), 0, 10)
                        : null;
                    notes.Add(new FrameNote(index, frameScore, note.GetString()!.Trim()));
                }
            }

            var confidence = root.TryGetProperty("confidence", out var c) && c.ValueKind == JsonValueKind.Number && double.IsFinite(c.GetDouble())
                ? Math.Clamp(c.GetDouble(), 0, 1)
                : 0.5;
            var reason = root.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString()!.Trim() : string.Empty;

            return new VisionVerdict(
                Math.Round(Math.Clamp(scoreElement.GetDouble(), 0, 10), 1),
                sourceType,
                confidence,
                flags,
                reason,
                notes,
                modelId,
                promptVersion);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Strips a Markdown code fence or leading text around a JSON object (free-text fallback).</summary>
    private static string ExtractObject(string text)
    {
        var start = text.IndexOf('{', StringComparison.Ordinal);
        var end = text.LastIndexOf('}');
        return start >= 0 && end > start ? text[start..(end + 1)] : text;
    }
}
