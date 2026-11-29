using System.Globalization;
using System.Text.Json;
using Kinorascope.Application.Collection;
using Kinorascope.Domain.Collection;

namespace Kinorascope.Infrastructure.TvMaze;

/// <summary>Reads TVmaze's answers (tolerant: a missing field is a missing value, never an error).</summary>
internal static class TvMazeJson
{
    /// <summary>Reads a search answer: <c>[{score, show}]</c>.</summary>
    /// <param name="root">The answer.</param>
    /// <returns>The hits in TVmaze's order.</returns>
    public static IReadOnlyList<ShowSearchHit> ParseSearch(JsonElement root) =>
        root.ValueKind != JsonValueKind.Array
            ? []
            : [.. root.EnumerateArray()
                .Select(entry => entry.TryGetProperty("show", out var show) ? ParseHit(show) : null)
                .OfType<ShowSearchHit>()];

    /// <summary>Reads a show as a search hit.</summary>
    /// <param name="show">The show.</param>
    /// <returns>The hit, or <see langword="null"/> without an id or a name.</returns>
    public static ShowSearchHit? ParseHit(JsonElement show) =>
        Int(show, "id") is { } id && String(show, "name") is { } name ? new ShowSearchHit(id, name, null, Date(show, "premiered")) : null;

    /// <summary>Reads a show with its embedded episodes and next episode.</summary>
    /// <param name="show">The show.</param>
    /// <returns>The reference.</returns>
    public static ShowReference ParseShow(JsonElement show)
    {
        if (Int(show, "id") is not { } id || String(show, "name") is not { } name)
        {
            throw new MetadataSourceException(MetadataFailureKind.InvalidResponse, "TVmaze's show had no id or name.");
        }

        var embedded = show.TryGetProperty("_embedded", out var e) && e.ValueKind == JsonValueKind.Object ? e : default;
        var episodes = new List<ReferenceEpisode>();
        if (embedded.ValueKind == JsonValueKind.Object && embedded.TryGetProperty("episodes", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var episode in list.EnumerateArray())
            {
                // Regular episodes only: a special has no number (or a type other than "regular").
                if (Int(episode, "season") is { } season && season >= 1 && Int(episode, "number") is { } number &&
                    String(episode, "type") is null or "regular")
                {
                    episodes.Add(new ReferenceEpisode(season, number, Date(episode, "airdate"), Int(episode, "runtime"), String(episode, "name")));
                }
            }
        }

        NextEpisodeInfo? next = null;
        if (embedded.ValueKind == JsonValueKind.Object && embedded.TryGetProperty("nextepisode", out var n) && n.ValueKind == JsonValueKind.Object &&
            Int(n, "season") is { } nextSeason && Int(n, "number") is { } nextNumber)
        {
            next = new NextEpisodeInfo(nextSeason, nextNumber, Date(n, "airdate"), String(n, "name"));
        }

        var imdb = show.TryGetProperty("externals", out var externals) && externals.ValueKind == JsonValueKind.Object ? String(externals, "imdb") : null;
        var lastAired = episodes.Where(episode => episode.AirDate is not null).Select(episode => episode.AirDate).DefaultIfEmpty(null).Max();
        return new ShowReference(id, name, imdb, StatusOf(String(show, "status")), Date(show, "premiered"), Date(show, "ended") ?? lastAired, next,
            [.. episodes.OrderBy(episode => episode.Season).ThenBy(episode => episode.Number)]);
    }

    /// <summary>TVmaze's status: <i>Running</i>, <i>Ended</i>, <i>To Be Determined</i> (counts as running), <i>In Development</i>.</summary>
    /// <param name="status">The status text.</param>
    /// <returns>The status.</returns>
    public static ShowStatus StatusOf(string? status) => status switch
    {
        "Running" or "To Be Determined" => ShowStatus.Running,
        "Ended" => ShowStatus.Ended,
        "In Development" => ShowStatus.Planned,
        _ => ShowStatus.Unknown,
    };

    private static int? Int(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var number) ? number : null;

    private static string? String(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
        value.GetString() is { Length: > 0 } text ? text : null;

    private static DateOnly? Date(JsonElement element, string name) =>
        String(element, name) is { } text && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
}
