using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Collection;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Collection;
using Kinorascope.Infrastructure.Metadata;
using Kinorascope.Infrastructure.Security;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.Metadata;

/// <summary>TMDB adapter: answer parsing on samples, authentication, paging of seasons, errors and the key protector.</summary>
public sealed class TmdbTests
{
    private const string ApiKey = "0123456789abcdef0123456789abcdef";
    private const string ReadToken = "eyJhbGciOiJIUzI1NiJ9.eyJhdWQiOiJ0ZXN0In0.c2lnbmF0dXJl";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Sample(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", "tmdb", name));

    [Fact]
    public void Recorded_search_and_imdb_lookups_are_read()
    {
        // Answers shaped like recorded ones: search/tv "Varrow" 2022, find tt0951362, find tt11293544.
        var hits = TmdbJson.ParseHits(Sample("search-tv-varrow.json"));
        hits.Count.ShouldBe(20, "first page");
        hits[0].ShouldBe(new ShowSearchHit(207431, "VARROW", "VARROW", new DateOnly(2022, 3, 13)));
        TmdbJson.ParseHits(Sample("find-imdb-tt0951362.json"), "tv_results").Single().Name.ShouldBe("Thornmarch");
        TmdbJson.ParseHits(Sample("find-imdb-tt11293544.json"), "tv_results").ShouldBeEmpty(
            "a documentary series' second season has an IMDb id of its own, but TMDB keeps it as season 2 of the series — that id finds no series");
        TmdbJson.ParseHits(Sample("search-tv-constructed.json"))[2].FirstAirDate.ShouldBeNull("an empty date is no date");
    }

    [Fact]
    public void Recorded_running_show_gives_status_imdb_seasons_and_dated_episodes()
    {
        var show = TmdbJson.ParseShow(Sample("tv-207431-appended.json"));

        (show.Id, show.Name, show.Status, show.ImdbId).ShouldBe((207431, "VARROW", ShowStatus.Running, "tt9840215"));
        show.FirstAirDate.ShouldBe(new DateOnly(2022, 3, 13));
        show.SeasonNumbers.ShouldBe([1, 2, 3, 4]);
        show.LoadedSeasons.ShouldBe([1, 2, 3, 4], ignoreOrder: true);
        show.Episodes.Count.ShouldBe(40);
        show.Episodes.ShouldAllBe(e => e.AirDate != null && e.RuntimeMinutes > 0 && e.Name != null);
    }

    [Fact]
    public void Recorded_shows_leave_out_specials_and_keep_the_double_length_on_the_first_part()
    {
        var documentary = TmdbJson.ParseShow(Sample("tv-61207-appended.json"));
        documentary.SeasonNumbers.ShouldBe([1, 2], "TMDB lists 4 specials as season 0 — not counted");
        documentary.Episodes.GroupBy(e => e.Season).Select(g => g.Count()).ShouldBe([13, 13], "both seasons");
        documentary.ImdbId.ShouldBe("tt2481730", "the IMDb id of the series, not of its second season");

        // A sitcom's S06: a two-part episode is one TMDB episode of 45 minutes in a 22-minute season —
        // the reason the double-length rule compares with the shorter of that runtime and the season median.
        var sitcom = TmdbJson.ParseShow(Sample("tv-3192-appended.json"));
        var season6 = sitcom.Episodes.Where(e => e.Season == 6).ToList();
        season6.Count.ShouldBe(23);
        season6.Single(e => e.Number == 15).RuntimeMinutes.ShouldBe(45);
        season6.Single(e => e.Number == 16).Name.ShouldBe("The Paper Lantern");
        sitcom.Episodes.Count.ShouldBe(228);
    }

    [Fact]
    public void Constructed_answer_covers_announced_episodes_and_the_next_one()
    {
        // No recorded show has an undated episode right now — this sample is constructed from the documented shape.
        var show = TmdbJson.ParseShow(Sample("tv-constructed-announced.json"));

        show.Next.ShouldBe(new NextEpisodeInfo(3, 1, new DateOnly(2027, 4, 18), "Episode 1"));
        show.SeasonNumbers.ShouldBe([1, 2], "specials (season 0) are not counted");
        show.Episodes.Single(e => e is { Season: 1, Number: 3 }).RuntimeMinutes.ShouldBeNull();
        show.Episodes.Single(e => e is { Season: 2, Number: 2 }).AirDate.ShouldBeNull("announced, not aired");
    }

    [Theory]
    [InlineData("Returning Series", ShowStatus.Running)]
    [InlineData("In Production", ShowStatus.Running)]
    [InlineData("Planned", ShowStatus.Planned)]
    [InlineData("Ended", ShowStatus.Ended)]
    [InlineData("Canceled", ShowStatus.Canceled)]
    [InlineData("something new", ShowStatus.Unknown)]
    public void Status_texts_are_mapped(string text, ShowStatus status) => TmdbJson.MapStatus(text).ShouldBe(status);

    [Fact]
    public void Invalid_json_is_an_invalid_response()
    {
        Should.Throw<MetadataSourceException>(() => TmdbJson.ParseShow("<html>")).Kind.ShouldBe(MetadataFailureKind.InvalidResponse);
    }

    [Fact]
    public async Task An_api_key_goes_into_the_query_and_a_read_token_into_the_header()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, Sample("search-tv-varrow.json")));
        using (var source = Source(ApiKey, handler))
        {
            await source.SearchShowsAsync("Varrow", 2022, Ct);
        }

        var request = handler.Requests.Single();
        request.Uri.Query.ShouldContain("api_key=" + ApiKey);
        request.Uri.Query.ShouldContain("first_air_date_year=2022");
        request.Authorization.ShouldBeNull();

        handler.Requests.Clear();
        using (var source = Source(ReadToken, handler))
        {
            await source.SearchShowsAsync("Varrow", null, Ct);
        }

        handler.Requests.Single().Authorization.ShouldBe("Bearer " + ReadToken);
        handler.Requests.Single().Uri.Query.ShouldNotContain("api_key");
        handler.Requests.Single().Uri.Query.ShouldNotContain("first_air_date_year");
    }

    [Fact]
    public async Task Recorded_film_answers_give_the_hits_the_collection_and_its_films()
    {
        // TMDB answers shaped like recorded ones: a film → its collection (5 films, not in date order), a second film → its own collection.
        var handler = new FakeHandler(uri => (HttpStatusCode.OK, uri.AbsolutePath switch
        {
            var path when path.EndsWith("/search/movie", StringComparison.Ordinal) => Sample("search-movie-brassfield-1988.json"),
            var path when path.EndsWith("/movie/7703", StringComparison.Ordinal) => Sample("movie-7703.json"),
            var path when path.EndsWith("/collection/7790", StringComparison.Ordinal) => Sample("collection-7790.json"),
            _ => "{}",
        }));
        using var source = Source(ApiKey, handler);

        var hits = await source.SearchFilmsAsync("Brassfield", 1988, Ct);
        hits.Select(h => (h.ExternalId, h.Title, h.ReleaseDate?.Year)).ShouldBe([(7703, "Brassfield", 1988), (45317, "The Clockmaker's Box", 1932)]);
        handler.Requests[0].Uri.Query.ShouldContain("year=1988");
        FilmSeriesPolicy.Decide("Brassfield", 1988, hits).Match.ShouldNotBeNull().ExternalId.ShouldBe(7703);

        var film = await source.GetFilmAsync(7703, Ct);
        film.ShouldBe(new FilmReference(7703, "Brassfield", new DateOnly(1988, 6, 24), 7790, "Brassfield Collection", 128)); // runtime for the health check

        var collection = await source.GetCollectionAsync(7790, Ct);
        (collection.ExternalId, collection.Name, collection.Parts.Count).ShouldBe((7790, "Brassfield Collection", 5));
        collection.Parts.ShouldContain(new CollectionPart(48120, "A Long Night for Brassfield", new DateOnly(2013, 2, 15)));
        source.CollectionPage(7790).AbsoluteUri.ShouldBe("https://www.themoviedb.org/collection/7790");

        TmdbJson.ParseFilm(Sample("movie-8121.json")).CollectionName.ShouldBe("Emberline Collection");
        TmdbJson.ParseFilm(Sample("movie-constructed-no-collection.json")).CollectionId.ShouldBeNull();
        TmdbJson.ParseFilm(Sample("movie-constructed-no-collection.json")).RuntimeMinutes.ShouldBe(0); // TMDB has none
        TmdbJson.ParseCollection(Sample("collection-constructed-announced.json")).Parts.Single(p => p.Title == "Emberline 2").ReleaseDate.ShouldBeNull();
        TmdbJson.ParseFilmHits(Sample("search-movie-emberline-1995.json")).First().ShouldBe(new FilmSearchHit(8121, "Emberline", "Emberline", new DateOnly(1995, 11, 3)));
    }

    [Fact]
    public async Task Shows_with_more_than_nineteen_seasons_are_loaded_in_further_calls()
    {
        // 25 seasons: the first call appends external_ids + seasons 1–19, the second one seasons 20–25.
        var handler = new FakeHandler(uri => (HttpStatusCode.OK, ShowJson(25, Appended(uri))));
        using var source = Source(ApiKey, handler);

        var show = await source.GetShowAsync(7, Ct);

        handler.Requests.Count.ShouldBe(2);
        Uri.UnescapeDataString(handler.Requests[0].Uri.Query).ShouldContain("append_to_response=external_ids,season/1,");
        Uri.UnescapeDataString(handler.Requests[1].Uri.Query).ShouldContain("append_to_response=season/20,season/21,season/22,season/23,season/24,season/25");
        show.Episodes.Select(e => e.Season).Distinct().Count().ShouldBe(25);
    }

    [Fact]
    public async Task Rejected_key_missing_entry_and_rate_limit_are_handled()
    {
        using (var source = Source(ApiKey, new FakeHandler(_ => (HttpStatusCode.Unauthorized, "{}"))))
        {
            (await Should.ThrowAsync<MetadataSourceException>(() => source.SearchShowsAsync("x", null, Ct))).Kind.ShouldBe(MetadataFailureKind.Unauthorized);
        }

        using (var source = Source(ApiKey, new FakeHandler(_ => (HttpStatusCode.NotFound, "{}"))))
        {
            (await Should.ThrowAsync<MetadataSourceException>(() => source.GetShowAsync(1, Ct))).Kind.ShouldBe(MetadataFailureKind.NotFound);
        }

        var calls = 0;
        var limited = new FakeHandler(_ => ++calls == 1 ? (HttpStatusCode.TooManyRequests, "{}") : (HttpStatusCode.OK, Sample("search-tv-varrow.json")))
        {
            RetryAfter = TimeSpan.FromMilliseconds(50),
        };
        using (var source = Source(ApiKey, limited))
        {
            (await source.SearchShowsAsync("Varrow", null, Ct)).Count.ShouldBe(20);
        }

        calls.ShouldBe(2, "HTTP 429 waits and retries");
    }

    [Fact]
    public void Without_a_key_the_source_is_not_configured_and_never_calls()
    {
        using var source = Source(null, new FakeHandler(_ => throw new InvalidOperationException("no call expected")));

        source.IsConfigured.ShouldBe(Environment.GetEnvironmentVariable(TmdbMetadataSource.KeyOverrideVariable) is { Length: > 0 });
        TmdbMetadataSource.IsReadAccessToken(ReadToken).ShouldBeTrue();
        TmdbMetadataSource.IsReadAccessToken(ApiKey).ShouldBeFalse();
    }

    [Fact]
    public void Dpapi_protects_for_the_current_user_and_refuses_garbage()
    {
        var protector = new DpapiSecretProtector(NullLogger<DpapiSecretProtector>.Instance);

        var stored = protector.Protect(" " + ApiKey + " ");

        stored.ShouldNotContain(ApiKey);
        protector.Unprotect(stored).ShouldBe(ApiKey);
        protector.Unprotect(Convert.ToBase64String(Encoding.UTF8.GetBytes("not protected"))).ShouldBeNull();
        protector.Unprotect("%%%").ShouldBeNull();
        protector.Unprotect(null).ShouldBeNull();
    }

    [Fact]
    public void A_key_protected_by_another_version_of_the_app_counts_as_missing_and_is_entered_again()
    {
        // The same Windows user, but other additional entropy — as a key stored before the app's protection changed.
        var other = Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(
            Encoding.UTF8.GetBytes(ApiKey), Encoding.UTF8.GetBytes("Another.Secret.v1"), System.Security.Cryptography.DataProtectionScope.CurrentUser));
        var logger = new RecordingLogger<DpapiSecretProtector>();
        var protector = new DpapiSecretProtector(logger);

        protector.Unprotect(other).ShouldBeNull();
        logger.Warnings.ShouldContain(line => line.Contains("enter it again", StringComparison.Ordinal));

        var settings = new StubSettings();
        settings.Current.Metadata.TmdbKeyProtected = other;
        using var source = new TmdbMetadataSource(settings, protector, NullLogger<TmdbMetadataSource>.Instance,
            new FakeHandler(_ => throw new InvalidOperationException("no call expected")));
        source.IsConfigured.ShouldBe(Environment.GetEnvironmentVariable(TmdbMetadataSource.KeyOverrideVariable) is { Length: > 0 });
    }

    private static TmdbMetadataSource Source(string? key, FakeHandler handler)
    {
        var settings = new StubSettings();
        settings.Current.Metadata.TmdbKeyProtected = key;
        return new TmdbMetadataSource(settings, new PlainProtector(), NullLogger<TmdbMetadataSource>.Instance, handler);
    }

    private static IEnumerable<int> Appended(Uri uri)
    {
        var query = Uri.UnescapeDataString(uri.Query);
        var start = query.IndexOf("append_to_response=", StringComparison.Ordinal) + "append_to_response=".Length;
        var end = query.IndexOf('&', start);
        var value = end < 0 ? query[start..] : query[start..end];
        return value.Split(',').Where(p => p.StartsWith("season/", StringComparison.Ordinal)).Select(p => int.Parse(p[7..], CultureInfo.InvariantCulture));
    }

    private static string ShowJson(int seasons, IEnumerable<int> appended)
    {
        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $"{{\"id\":7,\"name\":\"Long show\",\"status\":\"Ended\",\"seasons\":[");
        builder.Append(string.Join(',', Enumerable.Range(1, seasons).Select(s => string.Create(CultureInfo.InvariantCulture, $"{{\"season_number\":{s}}}"))));
        builder.Append(']');
        foreach (var season in appended.Where(s => s <= seasons))
        {
            builder.Append(CultureInfo.InvariantCulture,
                $",\"season/{season}\":{{\"episodes\":[{{\"episode_number\":1,\"season_number\":{season},\"air_date\":\"2000-01-01\",\"runtime\":45,\"name\":\"E1\"}}]}}");
        }

        return builder.Append('}').ToString();
    }

    private sealed class FakeHandler(Func<Uri, (HttpStatusCode Status, string Body)> respond) : HttpMessageHandler
    {
        public List<(Uri Uri, string? Authorization)> Requests { get; } = [];

        public TimeSpan? RetryAfter { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri!, request.Headers.Authorization?.ToString()));
            var (status, body) = respond(request.RequestUri!);
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (status == HttpStatusCode.TooManyRequests && RetryAfter is { } wait)
            {
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(wait);
            }

            return Task.FromResult(response);
        }
    }

    private sealed class StubSettings : ISettingsStore
    {
        public event EventHandler<AppSettings>? Changed;

        public AppSettings Current { get; } = new();

        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
        {
            Changed?.Invoke(this, settings);
            return Task.CompletedTask;
        }
    }

    private sealed class PlainProtector : ISecretProtector
    {
        public string Protect(string secret) => secret;

        public string? Unprotect(string? protectedValue) => protectedValue;
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }
}
