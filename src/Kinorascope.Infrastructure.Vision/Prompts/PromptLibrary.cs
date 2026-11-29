using System.Reflection;

namespace Kinorascope.Infrastructure.Vision.Prompts;

/// <summary>Versioned rubric (system prompt) and output schema, embedded in the assembly — the same for every AI provider.</summary>
public static class PromptLibrary
{
    /// <summary>The current prompt version, stored with every verdict.</summary>
    public const string CurrentVersion = "v1";

    private static readonly Lazy<string> Rubric = new(() => Load("rubric-v1.md"));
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
