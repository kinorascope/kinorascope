using System.Reflection;

namespace Kinorascope.Infrastructure.Vision.Prompts;

/// <summary>Versioned rubric (system prompt) and output schema, embedded in the assembly — the same for every AI provider.</summary>
public static class PromptLibrary
{
    /// <summary>The current prompt version, stored with every verdict.</summary>
    /// <remarks>
    /// v2: the bitrate and the source type lower the score only through what they visibly do to the picture, judged in the native crop
    /// (a clean 2160p web copy scored like a 1080p Blu-ray under v1 because of its bitrate). v3: a score measures what the copy lost, not
    /// how sharp the film was made — 10 is a reference copy, nothing to gain from another release, also of a film mastered in 2K; several
    /// crops, each where its frame shows the most detail. The schema is unchanged.
    /// </remarks>
    public const string CurrentVersion = "v3";

    private static readonly Lazy<string> Rubric = new(() => Load("rubric-v3.md"));
    private static readonly Lazy<string> Schema = new(() => Load("schema-v1.json"));

    /// <summary>Gets the rubric (system prompt) of the current version.</summary>
    public static string CurrentRubric => Rubric.Value;

    /// <summary>Gets the compact JSON schema of the current version (one line, for the command line).</summary>
    public static string CurrentSchema => Schema.Value;

    private static string Load(string name)
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resource = assembly.GetManifestResourceNames().Single(n => n.EndsWith(name, StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd().Trim();
        return name.EndsWith(".json", StringComparison.Ordinal)
            ? System.Text.Json.JsonSerializer.Serialize(System.Text.Json.JsonDocument.Parse(text).RootElement)
            : text;
    }
}
