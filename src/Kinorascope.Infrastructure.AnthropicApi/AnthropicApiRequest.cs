using System.Text.Json;
using Anthropic.Models.Messages;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Usage;
using Kinorascope.Infrastructure.Vision;
using Kinorascope.Infrastructure.Vision.Prompts;

namespace Kinorascope.Infrastructure.AnthropicApi;

/// <summary>
/// The Messages API request of one assessment: the rubric as the cached system prompt, the frames as base64 JPEG blocks with the shared
/// text, the verdict schema as the JSON output format (without the numeric bounds the API's structured output does not take — the parser
/// checks the score itself), the effort, and the output cap.
/// </summary>
public static class AnthropicApiRequest
{
    private static readonly string[] UnsupportedKeywords = ["minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum", "multipleOf", "minLength", "maxLength"];
    private static readonly Lazy<Dictionary<string, JsonElement>> Schema = new(() => ForApi(PromptLibrary.CurrentSchema));

    /// <summary>Gets the verdict schema as the API takes it.</summary>
    public static IReadOnlyDictionary<string, JsonElement> VerdictSchema => Schema.Value;

    /// <summary>Builds the request.</summary>
    /// <param name="request">The assessment.</param>
    /// <param name="readAllBytes">Reads an image (injected for tests).</param>
    /// <param name="effort">The effort setting (<c>low</c>, <c>medium</c>, <c>high</c>).</param>
    /// <returns>The request and the text block it carries.</returns>
    public static (MessageCreateParams Parameters, string Text) Build(VisionAssessmentRequest request, Func<string, byte[]> readAllBytes, string? effort)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(readAllBytes);
        var text = VisionText.Build(request, includePaths: false);
        var content = new List<ContentBlockParam>();
        foreach (var image in request.Images)
        {
            content.Add(new ImageBlockParam { Source = new Base64ImageSource { Data = Convert.ToBase64String(readAllBytes(image.AbsolutePath)), MediaType = MediaType.ImageJpeg } });
        }

        content.Add(new TextBlockParam { Text = text });
        var parameters = new MessageCreateParams
        {
            Model = ApiModels.Resolve(request.ModelAlias),
            MaxTokens = ApiModels.MaxOutputTokens,
            System = new List<TextBlockParam> { new() { Text = PromptLibrary.CurrentRubric, CacheControl = new CacheControlEphemeral() } },
            Messages = [new UserMessageParam { Content = content }],
            OutputConfig = new OutputConfig { Effort = EffortOf(effort), Format = new JsonOutputFormat { Schema = new Dictionary<string, JsonElement>(Schema.Value) } },
        };
        return (parameters, text);
    }

    /// <summary>Returns a JSON schema without the keywords the API's structured output does not take.</summary>
    /// <param name="schemaJson">The schema.</param>
    /// <returns>The schema's top-level properties.</returns>
    internal static Dictionary<string, JsonElement> ForApi(string schemaJson)
    {
        using var document = JsonDocument.Parse(schemaJson);
        var cleaned = JsonSerializer.SerializeToElement(Strip(document.RootElement));
        return cleaned.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.Clone(), StringComparer.Ordinal);
    }

    private static object? Strip(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject()
            .Where(property => !UnsupportedKeywords.Contains(property.Name, StringComparer.Ordinal))
            .ToDictionary(property => property.Name, property => Strip(property.Value), StringComparer.Ordinal),
        JsonValueKind.Array => element.EnumerateArray().Select(Strip).ToList(),
        _ => element.Clone(),
    };

    private static Effort EffortOf(string? effort) => effort?.Trim().ToLowerInvariant() switch
    {
        "medium" => Effort.Medium,
        "high" => Effort.High,
        _ => Effort.Low,
    };
}
