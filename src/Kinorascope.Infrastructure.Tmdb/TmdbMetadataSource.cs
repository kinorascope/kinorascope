using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Collection;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;

namespace Kinorascope.Infrastructure.Tmdb;

/// <summary>
/// TMDB v3 adapter of <see cref="ISeriesMetadataSource"/>. Sends only titles, years and ids over HTTPS; the key
/// comes from <c>settings.json</c> (DPAPI-protected) or, for tooling only, from <see cref="KeyOverrideVariable"/>. A
/// Read Access Token (<c>eyJ…</c>) goes into the <c>Authorization</c> header, a v3 API key into the <c>api_key</c> parameter;
/// neither is ever logged. Calls are paced well below TMDB's limit (~40/s); HTTP 429 waits for <c>Retry-After</c>, network and
/// server errors are retried twice.
/// </summary>
public sealed class TmdbMetadataSource : ISeriesMetadataSource, IFilmMetadataSource, IDisposable
{
    /// <summary>Environment variable that overrides the stored key for one process (tooling and tests only).</summary>
    public const string KeyOverrideVariable = "KINORASCOPE_TMDB_KEY";

    private static readonly Uri BaseAddress = new("https://api.themoviedb.org/3/");
    private static readonly TimeSpan MinimumInterval = TimeSpan.FromMilliseconds(150);
    private readonly HttpClient _http;
    private readonly ISettingsStore _settings;
    private readonly ISecretProtector _protector;
    private readonly ILogger<TmdbMetadataSource> _logger;
    private readonly SemaphoreSlim _pace = new(1, 1);
    private DateTime _lastCallUtc = DateTime.MinValue;

    /// <summary>Initializes a new instance of the <see cref="TmdbMetadataSource"/> class.</summary>
    /// <param name="settings">Settings (protected key, language).</param>
    /// <param name="protector">Secret protector.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="handler">HTTP handler (tests); the default handler otherwise.</param>
    public TmdbMetadataSource(ISettingsStore settings, ISecretProtector protector, ILogger<TmdbMetadataSource> logger, HttpMessageHandler? handler = null)
    {
        _settings = settings;
        _protector = protector;
        _logger = logger;
        _http = new HttpClient(handler ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) })
        {
            BaseAddress = BaseAddress,
            Timeout = TimeSpan.FromSeconds(30),
        };
        var version = typeof(TmdbMetadataSource).Assembly.GetName().Version?.ToString(3) ?? "0";
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"Kinorascope/{version} (personal catalogue)");
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    /// <inheritdoc />
    public ServiceId Service => ServiceId.Tmdb;

    /// <inheritdoc />
    public string Name => "TMDB";

    /// <inheritdoc />
    public bool IsConfigured => CurrentKey() is not null;

    /// <summary>Tells a Read Access Token (JWT, sent as Bearer) from a v3 API key (sent as <c>api_key</c>).</summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> for a Read Access Token.</returns>
    public static bool IsReadAccessToken(string key) => key.StartsWith("eyJ", StringComparison.Ordinal) && key.Count(c => c == '.') == 2;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ShowSearchHit>> SearchShowsAsync(string title, int? year, CancellationToken cancellationToken)
    {
        return TmdbJson.ParseHits(await GetAsync(SearchPath(title, year), null, cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async Task<ShowSearchHit?> FindByImdbIdAsync(string imdbId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imdbId);
        var json = await GetAsync(FindPath(imdbId), null, cancellationToken).ConfigureAwait(false);
        return TmdbJson.ParseHits(json, "tv_results").FirstOrDefault();
    }

    /// <inheritdoc />
    public async Task<ShowReference> GetShowAsync(int externalId, CancellationToken cancellationToken)
    {
        // First call: details + IMDb id + seasons 1–19. Shows with more (or year-numbered) seasons get further calls of 20.
        var first = TmdbJson.ParseShow(await GetAsync(ShowPath(externalId, Enumerable.Range(1, TmdbJson.AppendLimit - 1), true), null, cancellationToken)
            .ConfigureAwait(false));
        var episodes = first.Episodes.ToList();
        var missing = first.SeasonNumbers.Except(first.LoadedSeasons).ToList();
        foreach (var chunk in missing.Chunk(TmdbJson.AppendLimit))
        {
            var more = TmdbJson.ParseShow(await GetAsync(ShowPath(externalId, chunk, false), null, cancellationToken).ConfigureAwait(false));
            episodes.AddRange(more.Episodes);
        }

        return new ShowReference(first.Id, first.Name, first.ImdbId, first.Status, first.FirstAirDate, first.LastAirDate, first.Next,
            episodes.DistinctBy(e => (e.Season, e.Number)).ToList());
    }

    /// <inheritdoc />
    public async Task<string> TestConnectionAsync(string? candidateKey, CancellationToken cancellationToken)
    {
        await GetAsync("authentication", string.IsNullOrWhiteSpace(candidateKey) ? null : candidateKey.Trim(), cancellationToken).ConfigureAwait(false);
        return "TMDB accepted the key.";
    }

    /// <inheritdoc />
    public Uri ShowPage(int externalId) => new(string.Create(CultureInfo.InvariantCulture, $"https://www.themoviedb.org/tv/{externalId}"));

    /// <summary>
    /// TMDB's raw answer to the first call for a show (details, external ids, seasons 1–19) — tooling only, for recording test
    /// samples (roadmap 8.6). Answers never contain the key.
    /// </summary>
    /// <param name="externalId">TMDB id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The JSON answer.</returns>
    public Task<string> GetRawShowAsync(int externalId, CancellationToken cancellationToken) =>
        GetAsync(ShowPath(externalId, Enumerable.Range(1, TmdbJson.AppendLimit - 1), true), null, cancellationToken);

    /// <summary>TMDB's raw answer to a show search — tooling only (roadmap 8.6).</summary>
    /// <param name="title">Title.</param>
    /// <param name="year">First-air year.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The JSON answer.</returns>
    public Task<string> GetRawSearchAsync(string title, int? year, CancellationToken cancellationToken) => GetAsync(SearchPath(title, year), null, cancellationToken);

    /// <summary>TMDB's raw answer to an IMDb-id lookup — tooling only (roadmap 8.6).</summary>
    /// <param name="imdbId">IMDb id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The JSON answer.</returns>
    public Task<string> GetRawFindAsync(string imdbId, CancellationToken cancellationToken) => GetAsync(FindPath(imdbId), null, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<FilmSearchHit>> SearchFilmsAsync(string title, int? year, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        return TmdbJson.ParseFilmHits(await GetAsync(FilmSearchPath(title, year), null, cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async Task<FilmSearchHit?> FindFilmByImdbIdAsync(string imdbId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imdbId);
        return TmdbJson.ParseFilmHits(await GetAsync(FindPath(imdbId), null, cancellationToken).ConfigureAwait(false), "movie_results").FirstOrDefault();
    }

    /// <inheritdoc />
    public async Task<FilmReference> GetFilmAsync(int externalId, CancellationToken cancellationToken) =>
        TmdbJson.ParseFilm(await GetAsync(FilmPath(externalId), null, cancellationToken).ConfigureAwait(false));

    /// <inheritdoc />
    public async Task<CollectionReference> GetCollectionAsync(int collectionId, CancellationToken cancellationToken) =>
        TmdbJson.ParseCollection(await GetAsync(CollectionPath(collectionId), null, cancellationToken).ConfigureAwait(false));

    /// <inheritdoc />
    public Uri FilmPage(int externalId) => new(string.Create(CultureInfo.InvariantCulture, $"https://www.themoviedb.org/movie/{externalId}"));

    /// <inheritdoc />
    public Uri CollectionPage(int collectionId) => new(string.Create(CultureInfo.InvariantCulture, $"https://www.themoviedb.org/collection/{collectionId}"));

    /// <summary>Returns a raw <c>search/movie</c> answer (test samples).</summary>
    /// <param name="title">Title.</param>
    /// <param name="year">Year.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The JSON.</returns>
    public Task<string> GetRawFilmSearchAsync(string title, int? year, CancellationToken cancellationToken) => GetAsync(FilmSearchPath(title, year), null, cancellationToken);

    /// <summary>Returns a raw <c>movie/{id}</c> answer (test samples).</summary>
    /// <param name="externalId">TMDB film id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The JSON.</returns>
    public Task<string> GetRawFilmAsync(int externalId, CancellationToken cancellationToken) => GetAsync(FilmPath(externalId), null, cancellationToken);

    /// <summary>Returns a raw <c>collection/{id}</c> answer (test samples).</summary>
    /// <param name="collectionId">TMDB collection id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The JSON.</returns>
    public Task<string> GetRawCollectionAsync(int collectionId, CancellationToken cancellationToken) => GetAsync(CollectionPath(collectionId), null, cancellationToken);

    /// <inheritdoc />
    public void Dispose()
    {
        _http.Dispose();
        _pace.Dispose();
    }

    private string SearchPath(string title, int? year) =>
        $"search/tv?query={Uri.EscapeDataString(title)}&include_adult=false&page=1&language={Language()}" +
        (year is { } y ? string.Create(CultureInfo.InvariantCulture, $"&first_air_date_year={y}") : string.Empty);

    private string FilmSearchPath(string title, int? year) =>
        $"search/movie?query={Uri.EscapeDataString(title)}&include_adult=false&page=1&language={Language()}" +
        (year is { } y ? string.Create(CultureInfo.InvariantCulture, $"&year={y}") : string.Empty);

    private string FilmPath(int externalId) => string.Create(CultureInfo.InvariantCulture, $"movie/{externalId}?language={Language()}");

    private string CollectionPath(int collectionId) => string.Create(CultureInfo.InvariantCulture, $"collection/{collectionId}?language={Language()}");

    private string FindPath(string imdbId) => $"find/{Uri.EscapeDataString(imdbId)}?external_source=imdb_id&language={Language()}";

    private string ShowPath(int id, IEnumerable<int> seasons, bool withExternalIds) =>
        string.Create(CultureInfo.InvariantCulture, $"tv/{id}?language={Language()}&append_to_response={TmdbJson.AppendValue(seasons, withExternalIds)}");

    private string Language() => Uri.EscapeDataString(string.IsNullOrWhiteSpace(_settings.Current.Metadata.Language) ? "en-US" : _settings.Current.Metadata.Language);

    private string? CurrentKey()
    {
        var overrideKey = Environment.GetEnvironmentVariable(KeyOverrideVariable);
        return !string.IsNullOrWhiteSpace(overrideKey) ? overrideKey.Trim() : _protector.Unprotect(_settings.Current.Metadata.TmdbKeyProtected)?.Trim();
    }

    private async Task<string> GetAsync(string pathAndQuery, string? keyOverride, CancellationToken cancellationToken)
    {
        var key = keyOverride ?? CurrentKey() ?? throw new MetadataSourceException(MetadataFailureKind.Unauthorized, "No TMDB API key is set.");
        var path = pathAndQuery.Split('?')[0];
        for (var attempt = 1; ; attempt++)
        {
            await PaceAsync(cancellationToken).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Get, IsReadAccessToken(key) ? pathAndQuery : $"{pathAndQuery}{(pathAndQuery.Contains('?', StringComparison.Ordinal) ? '&' : '?')}api_key={Uri.EscapeDataString(key)}");
            if (IsReadAccessToken(key))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            }

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                if (attempt <= 2)
                {
                    _logger.LogDebug("TMDB GET {Path} failed ({Error}); retry {Attempt}", path, ex.GetType().Name, attempt);
                    await Task.Delay(TimeSpan.FromSeconds(attempt * 2), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                throw new MetadataSourceException(MetadataFailureKind.Unavailable, $"TMDB cannot be reached ({ex.GetType().Name}).", ex);
            }

            using (response)
            {
                _logger.LogTrace("TMDB GET {Path} → {Status}", path, (int)response.StatusCode);
                if (response.IsSuccessStatusCode)
                {
                    return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                }

                switch (response.StatusCode)
                {
                    case HttpStatusCode.Unauthorized:
                        throw new MetadataSourceException(MetadataFailureKind.Unauthorized, "TMDB rejected the API key (HTTP 401).");
                    case HttpStatusCode.NotFound:
                        throw new MetadataSourceException(MetadataFailureKind.NotFound, $"TMDB has no entry for {path} (HTTP 404).");
                    case HttpStatusCode.TooManyRequests when attempt <= 3:
                        var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2 * attempt);
                        _logger.LogInformation("TMDB rate limit reached; waiting {Seconds} s", wait.TotalSeconds);
                        await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
                        continue;
                    case >= HttpStatusCode.InternalServerError when attempt <= 2:
                        await Task.Delay(TimeSpan.FromSeconds(attempt * 2), cancellationToken).ConfigureAwait(false);
                        continue;
                    default:
                        throw new MetadataSourceException(MetadataFailureKind.Unavailable, $"TMDB answered HTTP {(int)response.StatusCode} for {path}.");
                }
            }
        }
    }

    private async Task PaceAsync(CancellationToken cancellationToken)
    {
        await _pace.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var wait = _lastCallUtc + MinimumInterval - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            }

            _lastCallUtc = DateTime.UtcNow;
        }
        finally
        {
            _pace.Release();
        }
    }
}
