using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Collection;
using Kinorascope.Domain.Common;

namespace Kinorascope.Infrastructure.Wikidata;

/// <summary>
/// Wikidata (<c>query.wikidata.org/sparql</c>, no account or key; data CC0) as a film crosswalk and runtime service:
/// a batch of films' TMDB ids (<c>P4947</c>) and IMDb ids (<c>P345</c>) → their items and the shortest duration (<c>P2047</c>, normalised to
/// seconds). One query at a time, ≥ 1 s apart, a descriptive User-Agent (Wikidata's policy, no personal data); a 429 / 503 waits its
/// <c>Retry-After</c> (else 10 s) and is tried three more times. Only ids are sent.
/// </summary>
public sealed class WikidataFilmSource : IFilmCrosswalkSource, IDisposable
{
    /// <summary>Most films per query (Wikidata's public endpoint answers a few hundred ids at once).</summary>
    public const int MostPerQuery = 200;

    private static readonly Uri Endpoint = new("https://query.wikidata.org/sparql");
    private static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(1);
    private readonly HttpClient _http;
    private readonly ILogger<WikidataFilmSource> _logger;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly SemaphoreSlim _pace = new(1, 1);
    private DateTime _lastCallUtc = DateTime.MinValue;

    /// <summary>Initializes a new instance of the <see cref="WikidataFilmSource"/> class.</summary>
    /// <param name="logger">Logger.</param>
    public WikidataFilmSource(ILogger<WikidataFilmSource> logger)
        : this(new HttpClient(), logger, Task.Delay)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="WikidataFilmSource"/> class (tests: their own handler and no waiting).</summary>
    /// <param name="http">The HTTP client.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="delay">How to wait.</param>
    internal WikidataFilmSource(HttpClient http, ILogger<WikidataFilmSource> logger, Func<TimeSpan, CancellationToken, Task> delay)
    {
        _http = http;
        _http.Timeout = TimeSpan.FromSeconds(60);
        var version = typeof(WikidataFilmSource).Assembly.GetName().Version?.ToString(3) ?? "1.0";
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"Kinorascope/{version} (https://kinorascope.com)");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/sparql-results+json");
        _logger = logger;
        _delay = delay;
    }

    /// <inheritdoc />
    public ServiceId Service => ServiceId.Wikidata;

    /// <inheritdoc />
    public string Name => "Wikidata";

    /// <inheritdoc />
    public async Task<IReadOnlyList<FilmCrosswalkAnswer>> LookUpAsync(IReadOnlyList<FilmIds> films, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(films);
        var answers = new List<FilmCrosswalkAnswer>();
        foreach (var batch in films.Chunk(MostPerQuery))
        {
            using var document = await QueryAsync(Query(batch), cancellationToken).ConfigureAwait(false);
            answers.AddRange(WikidataJson.ReadAnswers(document.RootElement, batch));
        }

        return answers;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _http.Dispose();
        _pace.Dispose();
    }

    /// <summary>The SPARQL query of a batch: items by TMDB id or by IMDb id, with their shortest duration in seconds.</summary>
    /// <param name="films">The films.</param>
    /// <returns>The query.</returns>
    internal static string Query(IReadOnlyCollection<FilmIds> films)
    {
        static string Literals(IEnumerable<string> values) => string.Join(' ', values.Distinct(StringComparer.Ordinal).Select(value => $"\"{value}\""));
        var tmdb = Literals(films.Where(film => film.TmdbId is not null).Select(film => film.TmdbId!.Value.ToString(CultureInfo.InvariantCulture)));
        var imdb = Literals(films.Where(film => IsImdbId(film.ImdbId)).Select(film => film.ImdbId!));
        var query = new StringBuilder("SELECT ?item ?tmdb ?imdb (MIN(?seconds) AS ?shortest) WHERE {");
        var parts = new List<string>();
        if (tmdb.Length > 0)
        {
            parts.Add($"{{ VALUES ?tmdb {{ {tmdb} }} ?item wdt:P4947 ?tmdb . }}");
        }

        if (imdb.Length > 0)
        {
            parts.Add($"{{ VALUES ?imdb {{ {imdb} }} ?item wdt:P345 ?imdb . }}");
        }

        query.Append(' ').Append(string.Join(" UNION ", parts));
        query.Append(" OPTIONAL { ?item p:P2047/psn:P2047/wikibase:quantityAmount ?seconds . } } GROUP BY ?item ?tmdb ?imdb");
        return query.ToString();
    }

    private static bool IsImdbId(string? id) => id is { Length: > 2 } && id.StartsWith("tt", StringComparison.Ordinal) && id[2..].All(char.IsAsciiDigit);

    private async Task<JsonDocument> QueryAsync(string query, CancellationToken cancellationToken)
    {
        await _pace.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                var wait = _lastCallUtc + MinimumInterval - DateTime.UtcNow;
                if (wait > TimeSpan.Zero)
                {
                    await _delay(wait, cancellationToken).ConfigureAwait(false);
                }

                HttpResponseMessage response;
                try
                {
                    using var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("query", query)]);
                    response = await _http.PostAsync(Endpoint, content, cancellationToken).ConfigureAwait(false);
                }
                catch (HttpRequestException ex)
                {
                    throw new MetadataSourceException(MetadataFailureKind.Unavailable, $"Wikidata could not be reached: {ex.Message}", ex);
                }
                catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new MetadataSourceException(MetadataFailureKind.Unavailable, "Wikidata did not answer in time.", ex);
                }
                finally
                {
                    _lastCallUtc = DateTime.UtcNow;
                }

                using (response)
                {
                    if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable && attempt < 3)
                    {
                        var retryAfter = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(10);
                        _logger.LogInformation("Wikidata asks to wait {Seconds} s (HTTP {Status})", retryAfter.TotalSeconds, (int)response.StatusCode);
                        await _delay(retryAfter, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    if (!response.IsSuccessStatusCode)
                    {
                        throw new MetadataSourceException(MetadataFailureKind.Unavailable,
                            string.Create(CultureInfo.InvariantCulture, $"Wikidata answered HTTP {(int)response.StatusCode}."));
                    }

                    var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        return JsonDocument.Parse(body);
                    }
                    catch (JsonException ex)
                    {
                        throw new MetadataSourceException(MetadataFailureKind.InvalidResponse, "Wikidata's answer could not be read.", ex);
                    }
                }
            }
        }
        finally
        {
            _pace.Release();
        }
    }
}
