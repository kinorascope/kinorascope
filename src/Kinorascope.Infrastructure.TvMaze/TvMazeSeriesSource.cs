using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Collection;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;

namespace Kinorascope.Infrastructure.TvMaze;

/// <summary>
/// TVmaze (<c>api.tvmaze.com</c>, no account or key; data CC BY-SA 4.0 — the app credits it) as a reference database for shows:
/// search by title, lookup by IMDb id, a show with its regular episodes, status and next episode. At most 20 calls per 10 s
/// (TVmaze's limit per address): one call at a time, ≥ 550 ms apart; a 429 is waited out (its <c>Retry-After</c>) and tried twice more.
/// Only show titles, years and ids are sent; a generic client name, nothing about the user.
/// </summary>
public sealed class TvMazeSeriesSource : ISeriesMetadataSource, IDisposable
{
    private static readonly Uri BaseAddress = new("https://api.tvmaze.com/");
    private static readonly TimeSpan MinimumInterval = TimeSpan.FromMilliseconds(550);
    private readonly HttpClient _http;
    private readonly ILogger<TvMazeSeriesSource> _logger;
    private readonly SemaphoreSlim _pace = new(1, 1);
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private DateTime _lastCallUtc = DateTime.MinValue;

    /// <summary>Initializes a new instance of the <see cref="TvMazeSeriesSource"/> class.</summary>
    /// <param name="logger">Logger.</param>
    public TvMazeSeriesSource(ILogger<TvMazeSeriesSource> logger)
        : this(new HttpClient(), logger, Task.Delay)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="TvMazeSeriesSource"/> class (tests: their own handler and no waiting).</summary>
    /// <param name="http">The HTTP client.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="delay">How to wait.</param>
    internal TvMazeSeriesSource(HttpClient http, ILogger<TvMazeSeriesSource> logger, Func<TimeSpan, CancellationToken, Task> delay)
    {
        _http = http;
        _http.BaseAddress ??= BaseAddress;
        _http.Timeout = TimeSpan.FromSeconds(30);
        var version = typeof(TvMazeSeriesSource).Assembly.GetName().Version?.ToString(3) ?? "1.0";
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"Kinorascope/{version}");
        _logger = logger;
        _delay = delay;
    }

    /// <inheritdoc />
    public ServiceId Service => ServiceId.TvMaze;

    /// <inheritdoc />
    public bool IsConfigured => true;

    /// <inheritdoc />
    public string Name => "TVmaze";

    /// <inheritdoc />
    /// <remarks>TVmaze counts a double episode as two numbers (measured on a real catalogue: 17 false gaps without this).</remarks>
    public bool SplitsTwoPartEpisodes => true;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ShowSearchHit>> SearchShowsAsync(string title, int? year, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        // A folder name writes a subtitle after " - " where the show's name has ": " (Star Trek - Discovery); TVmaze's search finds
        // nothing for the dash (21 of the 26 shows of a real catalogue it did not find), so the words go as they are.
        var query = title.Replace(" - ", " ", StringComparison.Ordinal);
        using var document = await GetAsync($"search/shows?q={Uri.EscapeDataString(query)}", cancellationToken).ConfigureAwait(false);

        // TVmaze has no year filter: every hit is returned, the match policy weighs the first-air year.
        return document is null ? [] : TvMazeJson.ParseSearch(document.RootElement);
    }

    /// <inheritdoc />
    public async Task<ShowSearchHit?> FindByImdbIdAsync(string imdbId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imdbId);
        using var document = await GetAsync($"lookup/shows?imdb={Uri.EscapeDataString(imdbId)}", cancellationToken).ConfigureAwait(false);
        return document is null ? null : TvMazeJson.ParseHit(document.RootElement);
    }

    /// <inheritdoc />
    public async Task<ShowReference> GetShowAsync(int externalId, CancellationToken cancellationToken)
    {
        using var document = await GetAsync(string.Create(CultureInfo.InvariantCulture, $"shows/{externalId}?embed[]=episodes&embed[]=nextepisode"), cancellationToken)
            .ConfigureAwait(false);
        return document is null
            ? throw new MetadataSourceException(MetadataFailureKind.NotFound, string.Create(CultureInfo.InvariantCulture, $"TVmaze has no show {externalId} (HTTP 404)."))
            : TvMazeJson.ParseShow(document.RootElement);
    }

    /// <inheritdoc />
    public async Task<string> TestConnectionAsync(string? candidateKey, CancellationToken cancellationToken)
    {
        using var document = await GetAsync("shows/1", cancellationToken).ConfigureAwait(false);
        return "TVmaze answers (no key is needed).";
    }

    /// <inheritdoc />
    public Uri ShowPage(int externalId) => new(string.Create(CultureInfo.InvariantCulture, $"https://www.tvmaze.com/shows/{externalId}"));

    /// <inheritdoc />
    public void Dispose()
    {
        _http.Dispose();
        _pace.Dispose();
    }

    /// <summary>One call at TVmaze's pace; <see langword="null"/> for a 404.</summary>
    private async Task<JsonDocument?> GetAsync(string pathAndQuery, CancellationToken cancellationToken)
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
                    response = await _http.GetAsync(new Uri(pathAndQuery, UriKind.Relative), cancellationToken).ConfigureAwait(false);
                }
                catch (HttpRequestException ex)
                {
                    throw new MetadataSourceException(MetadataFailureKind.Unavailable, $"TVmaze could not be reached: {ex.Message}", ex);
                }
                catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new MetadataSourceException(MetadataFailureKind.Unavailable, "TVmaze did not answer in time.", ex);
                }
                finally
                {
                    _lastCallUtc = DateTime.UtcNow;
                }

                using (response)
                {
                    if (response.StatusCode == HttpStatusCode.NotFound)
                    {
                        return null;
                    }

                    if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < 2)
                    {
                        var retryAfter = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(10);
                        _logger.LogInformation("TVmaze asks to wait {Seconds} s (HTTP 429)", retryAfter.TotalSeconds);
                        await _delay(retryAfter, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    if (!response.IsSuccessStatusCode)
                    {
                        throw new MetadataSourceException(MetadataFailureKind.Unavailable,
                            string.Create(CultureInfo.InvariantCulture, $"TVmaze answered HTTP {(int)response.StatusCode} for {pathAndQuery.Split('?')[0]}."));
                    }

                    var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        return JsonDocument.Parse(body);
                    }
                    catch (JsonException ex)
                    {
                        throw new MetadataSourceException(MetadataFailureKind.InvalidResponse, "TVmaze's answer could not be read.", ex);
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
