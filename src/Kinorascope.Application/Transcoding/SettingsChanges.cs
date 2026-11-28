using System.Text.Json;
using System.Text.Json.Serialization;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Application.Transcoding;

/// <summary>
/// Describes what changed between two settings of a queue entry for the app log, e.g. <c>Quality 20 → 21; Preset Slow → Slower</c>,
/// so a change made by the user can be told from a bug. Every setting is compared, so nothing that is stored can change unnoticed.
/// </summary>
public static class SettingsChanges
{
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    /// <summary>Lists the changed settings.</summary>
    /// <param name="before">The stored settings.</param>
    /// <param name="after">The new settings.</param>
    /// <returns>One <c>Name old → new</c> per changed setting joined by "; ", or "no change".</returns>
    public static string Describe(TranscodeSettings before, TranscodeSettings after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var old = JsonSerializer.SerializeToNode(before, Json)!.AsObject();
        var changes = new List<string>();
        foreach (var (name, value) in JsonSerializer.SerializeToNode(after, Json)!.AsObject())
        {
            var was = Text(old[name]?.ToJsonString());
            var now = Text(value?.ToJsonString());
            if (was != now)
            {
                changes.Add($"{name} {was} → {now}");
            }
        }

        return changes.Count == 0 ? "no change" : string.Join("; ", changes);
    }

    private static string Text(string? json) => json is null or "null" ? "-" : json.Trim('"');
}
