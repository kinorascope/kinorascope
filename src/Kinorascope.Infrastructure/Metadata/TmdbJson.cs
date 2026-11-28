using System.Globalization;
using System.Text.Json;
using Kinorascope.Application.Collection;
using Kinorascope.Domain.Collection;

namespace Kinorascope.Infrastructure.Metadata;

/// <summary>Reads TMDB v3 answers (search, find, TV details with appended seasons). Pure; tested against recorded samples.</summary>
internal static class TmdbJson
{
    /// <summary>The <c>append_to_response</c> limit of TMDB (20 sub-requests per call).</summary>
    public const int AppendLimit = 20;

    /// <summary>Reads <c>search/tv</c> or the <c>tv_results</c> of <c>find</c>.</summary>
    /// <param name="json">The answer.</param>
    /// <param name="arrayProperty"><c>results</c> (search) or <c>tv_results</c> (find).</param>
    /// <returns>The hits in TMDB's order.</returns>
    public static IReadOnlyList<ShowSearchHit> ParseHits(string json, string arrayProperty = "results")
    {
        using var document = Parse(json);
        if (!document.RootElement.TryGetProperty(arrayProperty, out var results) || results.ValueKind != JsonValueKind.Array)
        {
            throw new MetadataSourceException(MetadataFailureKind.InvalidResponse, $"TMDB answer without '{arrayProperty}'.");
        }

        return results.EnumerateArray()
            .Where(r => r.TryGetProperty("id", out _))
            .Select(r => new ShowSearchHit(
                r.GetProperty("id").GetInt32(),
                String(r, "name") ?? String(r, "original_name") ?? "?",
                String(r, "original_name"),
                Date(r, "first_air_date")))
            .ToList();
    }

    /// <summary>Reads the films of a <c>search/movie</c> answer.</summary>
    /// <param name="json">The answer.</param>
    /// <returns>The hits in TMDB's order.</returns>
    /// <param name="arrayProperty">The array: <c>results</c> of a search, <c>movie_results</c> of a <c>find</c>.</param>
    public static IReadOnlyList<FilmSearchHit> ParseFilmHits(string json, string arrayProperty = "results")
    {
        using var document = Parse(json);
        if (!document.RootElement.TryGetProperty(arrayProperty, out var results) || results.ValueKind != JsonValueKind.Array)
        {
            throw new MetadataSourceException(MetadataFailureKind.InvalidResponse, $"TMDB answer without '{arrayProperty}'.");
        }

        return results.EnumerateArray()
            .Where(r => r.TryGetProperty("id", out _))
            .Select(r => new FilmSearchHit(
                r.GetProperty("id").GetInt32(),
                String(r, "title") ?? String(r, "original_title") ?? "?",
                String(r, "original_title"),
                Date(r, "release_date")))
            .ToList();
    }

    /// <summary>Reads a film's details: its title, release date and the collection it belongs to.</summary>
    /// <param name="json">The answer of <c>movie/{id}</c>.</param>
    /// <returns>The film.</returns>
    public static FilmReference ParseFilm(string json)
    {
        using var document = Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("id", out var id))
        {
            throw new MetadataSourceException(MetadataFailureKind.InvalidResponse, "TMDB film answer without 'id'.");
        }

        var collection = root.TryGetProperty("belongs_to_collection", out var element) && element.ValueKind == JsonValueKind.Object ? element : (JsonElement?)null;
        return new FilmReference(
            id.GetInt32(),
            String(root, "title") ?? String(root, "original_title") ?? "?",
            Date(root, "release_date"),
            collection is { } c ? Int(c, "id") : null,
            collection is { } named ? String(named, "name") : null,
            Int(root, "runtime") ?? 0);
    }

    /// <summary>Reads a collection and its films.</summary>
    /// <param name="json">The answer of <c>collection/{id}</c>.</param>
    /// <returns>The collection.</returns>
    public static CollectionReference ParseCollection(string json)
    {
        using var document = Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("id", out var id))
        {
            throw new MetadataSourceException(MetadataFailureKind.InvalidResponse, "TMDB collection answer without 'id'.");
        }

        var parts = root.TryGetProperty("parts", out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray()
                .Where(p => p.TryGetProperty("id", out _))
                .Select(p => new CollectionPart(p.GetProperty("id").GetInt32(), String(p, "title") ?? String(p, "original_title") ?? "?", Date(p, "release_date")))
                .ToList()
            : [];
        return new CollectionReference(id.GetInt32(), String(root, "name") ?? "?", parts);
    }

    /// <summary>Reads the TV details: status, dates, IMDb id, next episode, the regular season numbers and the appended seasons.</summary>
    /// <param name="json">The answer of <c>tv/{id}?append_to_response=…</c>.</param>
    /// <returns>The details and the episodes of every appended season.</returns>
    public static TmdbShowDetails ParseShow(string json)
    {
        using var document = Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("id", out var idElement))
        {
            throw new MetadataSourceException(MetadataFailureKind.InvalidResponse, "TMDB answer without a show id.");
        }

        var seasonNumbers = root.TryGetProperty("seasons", out var seasons) && seasons.ValueKind == JsonValueKind.Array
            ? seasons.EnumerateArray().Select(s => Int(s, "season_number")).OfType<int>().Where(n => n > 0).Distinct().Order().ToList()
            : [];
        string? imdb = null;
        if (root.TryGetProperty("external_ids", out var externals) && externals.ValueKind == JsonValueKind.Object)
        {
            imdb = String(externals, "imdb_id");
        }

        NextEpisodeInfo? next = null;
        if (root.TryGetProperty("next_episode_to_air", out var nextElement) && nextElement.ValueKind == JsonValueKind.Object &&
            Int(nextElement, "season_number") is { } nextSeason && Int(nextElement, "episode_number") is { } nextNumber)
        {
            next = new NextEpisodeInfo(nextSeason, nextNumber, Date(nextElement, "air_date"), String(nextElement, "name"));
        }

        var episodes = new List<ReferenceEpisode>();
        var loaded = new List<int>();
        foreach (var property in root.EnumerateObject().Where(p => p.Name.StartsWith("season/", StringComparison.Ordinal)))
        {
            if (!int.TryParse(property.Name.AsSpan("season/".Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
                property.Value.ValueKind != JsonValueKind.Object || !property.Value.TryGetProperty("episodes", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            loaded.Add(number);
            episodes.AddRange(list.EnumerateArray()
                .Where(e => Int(e, "episode_number") is not null)
                .Select(e => new ReferenceEpisode(Int(e, "season_number") ?? number, Int(e, "episode_number")!.Value, Date(e, "air_date"), Int(e, "runtime"), String(e, "name"))));
        }

        return new TmdbShowDetails(
            idElement.GetInt32(),
            String(root, "name") ?? String(root, "original_name") ?? "?",
            string.IsNullOrWhiteSpace(imdb) ? null : imdb,
            MapStatus(String(root, "status")),
            Date(root, "first_air_date"),
            Date(root, "last_air_date"),
            next,
            seasonNumbers,
            loaded,
            episodes.Where(e => e.Season > 0).ToList());
    }

    /// <summary>Maps the TMDB status text.</summary>
    /// <param name="status">"Returning Series", "In Production", "Planned", "Pilot", "Ended", "Canceled".</param>
    /// <returns>The status.</returns>
    public static ShowStatus MapStatus(string? status) => status switch
    {
        "Returning Series" or "In Production" => ShowStatus.Running,
        "Planned" or "Pilot" => ShowStatus.Planned,
        "Ended" => ShowStatus.Ended,
        "Canceled" or "Cancelled" => ShowStatus.Canceled,
        _ => ShowStatus.Unknown,
    };

    /// <summary>Builds the <c>append_to_response</c> value for a chunk of seasons (plus the external ids on the first call).</summary>
    /// <param name="seasons">Season numbers (at most the limit, minus one with external ids).</param>
    /// <param name="withExternalIds">Also append <c>external_ids</c>.</param>
    /// <returns>The parameter value.</returns>
    public static string AppendValue(IEnumerable<int> seasons, bool withExternalIds) =>
        string.Join(',', (withExternalIds ? ["external_ids"] : Array.Empty<string>()).Concat(seasons.Select(s => string.Create(CultureInfo.InvariantCulture, $"season/{s}"))));

    private static JsonDocument Parse(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new MetadataSourceException(MetadataFailureKind.InvalidResponse, "TMDB answer is not valid JSON.", ex);
        }
    }

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;

    private static int? Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;

    private static DateOnly? Date(JsonElement element, string name) =>
        String(element, name) is { } text && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
}

/// <summary>Parsed TV details of one TMDB call.</summary>
/// <param name="Id">TMDB id.</param>
/// <param name="Name">Name.</param>
/// <param name="ImdbId">IMDb id (when <c>external_ids</c> was appended).</param>
/// <param name="Status">Status.</param>
/// <param name="FirstAirDate">First air date.</param>
/// <param name="LastAirDate">Last air date.</param>
/// <param name="Next">Next episode.</param>
/// <param name="SeasonNumbers">Regular season numbers listed by the show.</param>
/// <param name="LoadedSeasons">Seasons whose episodes were appended in this answer.</param>
/// <param name="Episodes">Episodes of the appended seasons.</param>
internal sealed record TmdbShowDetails(
    int Id,
    string Name,
    string? ImdbId,
    ShowStatus Status,
    DateOnly? FirstAirDate,
    DateOnly? LastAirDate,
    NextEpisodeInfo? Next,
    IReadOnlyList<int> SeasonNumbers,
    IReadOnlyList<int> LoadedSeasons,
    IReadOnlyList<ReferenceEpisode> Episodes);
