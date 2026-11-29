using System.Globalization;
using System.Text.Json;
using Kinorascope.Application.Collection;

namespace Kinorascope.Infrastructure.Wikidata;

/// <summary>Reads Wikidata's SPARQL answers (<c>application/sparql-results+json</c>).</summary>
internal static class WikidataJson
{
    /// <summary>Reads the answers of a batch: a film found by its TMDB id first, else by its IMDb id; the shortest duration in minutes.</summary>
    /// <param name="root">The answer.</param>
    /// <param name="films">The films asked for.</param>
    /// <returns>The films found.</returns>
    public static IReadOnlyList<FilmCrosswalkAnswer> ReadAnswers(JsonElement root, IReadOnlyCollection<FilmIds> films)
    {
        var byTmdb = new Dictionary<string, (string Item, int? Minutes)>(StringComparer.Ordinal);
        var byImdb = new Dictionary<string, (string Item, int? Minutes)>(StringComparer.Ordinal);
        if (root.TryGetProperty("results", out var results) && results.TryGetProperty("bindings", out var bindings) && bindings.ValueKind == JsonValueKind.Array)
        {
            foreach (var binding in bindings.EnumerateArray())
            {
                if (Value(binding, "item") is not { } uri || ItemId(uri) is not { } item)
                {
                    continue;
                }

                var minutes = Value(binding, "shortest") is { } seconds &&
                              double.TryParse(seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0
                    ? (int?)Math.Round(value / 60.0)
                    : null;
                if (Value(binding, "tmdb") is { } tmdb)
                {
                    byTmdb[tmdb] = Shorter(byTmdb.GetValueOrDefault(tmdb), (item, minutes));
                }

                if (Value(binding, "imdb") is { } imdb)
                {
                    byImdb[imdb] = Shorter(byImdb.GetValueOrDefault(imdb), (item, minutes));
                }
            }
        }

        var answers = new List<FilmCrosswalkAnswer>();
        foreach (var film in films)
        {
            var tmdb = film.TmdbId?.ToString(CultureInfo.InvariantCulture);
            if ((tmdb is not null && byTmdb.TryGetValue(tmdb, out var hit)) || (film.ImdbId is not null && byImdb.TryGetValue(film.ImdbId, out hit)))
            {
                answers.Add(new FilmCrosswalkAnswer(film.Key, hit.Item, hit.Minutes));
            }
        }

        return answers;
    }

    private static (string Item, int? Minutes) Shorter((string Item, int? Minutes) known, (string Item, int? Minutes) next) =>
        known.Item is null ? next
        : next.Minutes is { } minutes && (known.Minutes is null || minutes < known.Minutes) ? next
        : known;

    private static string? Value(JsonElement binding, string name) =>
        binding.TryGetProperty(name, out var cell) && cell.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? ItemId(string uri)
    {
        var slash = uri.LastIndexOf('/');
        var id = slash >= 0 ? uri[(slash + 1)..] : uri;
        return id.Length > 1 && id[0] == 'Q' && id[1..].All(char.IsAsciiDigit) ? id : null;
    }
}
