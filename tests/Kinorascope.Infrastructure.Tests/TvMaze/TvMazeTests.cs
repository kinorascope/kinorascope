using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Collection;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;
using Kinorascope.Infrastructure.TvMaze;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.TvMaze;

/// <summary>
/// TVmaze against a stand-in that answers in its format (the shapes of the answers recorded 2026-10-06 and 2026-11-29 — knowledge
/// <i>series-metadata-sources</i>, <i>public-data-sources-coverage</i> — with invented titles and ids): search, lookup by IMDb id, a show
/// with its regular episodes, its status and next episode, the pace, a 429 waited out, failures.
/// </summary>
public sealed class TvMazeTests
{
    private const string Show = """
        {"id":4101,"url":"https://www.tvmaze.com/shows/4101/example-show","name":"Example Show","type":"Scripted","status":"To Be Determined",
         "premiered":"2019-03-01","ended":null,"externals":{"tvrage":null,"thetvdb":900001,"imdb":"tt7700001"},
         "_embedded":{"episodes":[
           {"id":1,"name":"Arrival","season":1,"number":1,"type":"regular","airdate":"2019-03-01","runtime":44},
           {"id":2,"name":"Arrival, Part Two","season":1,"number":2,"type":"regular","airdate":"2019-03-01","runtime":44},
           {"id":3,"name":"A Winter Special","season":1,"number":null,"type":"significant_special","airdate":"2019-12-24","runtime":60},
           {"id":4,"name":"Return","season":2,"number":1,"type":"regular","airdate":"2021-04-02","runtime":46},
           {"id":5,"name":"Not Yet","season":2,"number":2,"type":"regular","airdate":"","runtime":null}],
          "nextepisode":{"id":5,"name":"Not Yet","season":2,"number":2,"airdate":"2027-01-08"}}}
        """;

    private readonly CannedHandler _api = new();
    private readonly List<TimeSpan> _waits = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_search_gives_every_hit_with_its_first_air_date_in_tvmazes_order()
    {
        _api.Answer(HttpStatusCode.OK, """
            [{"score":1.18,"show":{"id":4101,"name":"Example Show","premiered":"2019-03-01"}},
             {"score":0.89,"show":{"id":4102,"name":"Example Show Extras","premiered":null}}]
            """);

        var hits = await Source().SearchShowsAsync("Example Show", 2019, Ct);

        hits.ShouldBe([new ShowSearchHit(4101, "Example Show", null, new DateOnly(2019, 3, 1)), new ShowSearchHit(4102, "Example Show Extras", null, null)]);
        _api.Requests.Single().ShouldBe("/search/shows?q=Example%20Show");
    }

    [Fact]
    public async Task A_show_has_its_regular_episodes_its_status_its_next_episode_and_its_imdb_id()
    {
        _api.Answer(HttpStatusCode.OK, Show);

        var show = await Source().GetShowAsync(4101, Ct);

        _api.Requests.Single().ShouldBe("/shows/4101?embed[]=episodes&embed[]=nextepisode");
        show.Name.ShouldBe("Example Show");
        show.ImdbId.ShouldBe("tt7700001");
        show.Status.ShouldBe(ShowStatus.Running, "To Be Determined counts as running");
        show.FirstAirDate.ShouldBe(new DateOnly(2019, 3, 1));
        show.LastAirDate.ShouldBe(new DateOnly(2021, 4, 2), "no end date: the last aired episode");
        show.Episodes.Select(e => (e.Season, e.Number)).ShouldBe([(1, 1), (1, 2), (2, 1), (2, 2)], "the special has no number and is not stored");
        show.Episodes[3].AirDate.ShouldBeNull();
        show.Episodes[0].RuntimeMinutes.ShouldBe(44);
        show.Next.ShouldBe(new NextEpisodeInfo(2, 2, new DateOnly(2027, 1, 8), "Not Yet"));
        Source().SplitsTwoPartEpisodes.ShouldBeTrue();
    }

    [Fact]
    public async Task A_lookup_by_imdb_id_finds_the_show_or_nothing()
    {
        _api.Answer(HttpStatusCode.OK, Show);
        _api.Answer(HttpStatusCode.NotFound, "");
        var source = Source();

        (await source.FindByImdbIdAsync("tt7700001", Ct)).ShouldBe(new ShowSearchHit(4101, "Example Show", null, new DateOnly(2019, 3, 1)));
        (await source.FindByImdbIdAsync("tt0000000", Ct)).ShouldBeNull();
        _api.Requests[0].ShouldBe("/lookup/shows?imdb=tt7700001");
    }

    [Fact]
    public async Task Calls_keep_tvmazes_pace_and_a_429_is_waited_out()
    {
        _api.Answer((HttpStatusCode)429, "", retryAfterSeconds: 3);
        _api.Answer(HttpStatusCode.OK, "[]");
        _api.Answer(HttpStatusCode.OK, "[]");
        var source = Source();

        (await source.SearchShowsAsync("Example Show", null, Ct)).ShouldBeEmpty();
        await source.SearchShowsAsync("Example Show", null, Ct);

        _api.Requests.Count.ShouldBe(3, "the 429 and its retry, then the next call");
        _waits.ShouldContain(TimeSpan.FromSeconds(3));
        _waits.Count(wait => wait > TimeSpan.Zero && wait <= TimeSpan.FromMilliseconds(550)).ShouldBeGreaterThanOrEqualTo(1, "calls ≥ 550 ms apart");
    }

    [Fact]
    public async Task A_failing_or_unreadable_answer_is_a_failure_of_the_service_and_a_missing_show_is_not_found()
    {
        _api.Answer(HttpStatusCode.InternalServerError, "");
        _api.Answer(HttpStatusCode.OK, "{not json");
        _api.Answer(HttpStatusCode.NotFound, "");
        var source = Source();

        (await Should.ThrowAsync<MetadataSourceException>(() => source.GetShowAsync(1, Ct))).Kind.ShouldBe(MetadataFailureKind.Unavailable);
        (await Should.ThrowAsync<MetadataSourceException>(() => source.GetShowAsync(1, Ct))).Kind.ShouldBe(MetadataFailureKind.InvalidResponse);
        (await Should.ThrowAsync<MetadataSourceException>(() => source.GetShowAsync(1, Ct))).Kind.ShouldBe(MetadataFailureKind.NotFound);
        source.Service.ShouldBe(ServiceId.TvMaze);
        source.IsConfigured.ShouldBeTrue("TVmaze needs no key");
        source.ShowPage(4101).ToString().ShouldBe("https://www.tvmaze.com/shows/4101");
    }

    private TvMazeSeriesSource Source() =>
        new(new HttpClient(_api), NullLogger<TvMazeSeriesSource>.Instance, (wait, _) =>
        {
            _waits.Add(wait);
            return Task.CompletedTask;
        });

    /// <summary>Answers every request with the next canned answer and records the paths asked.</summary>
    private sealed class CannedHandler : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Body, int? RetryAfter)> _answers = new();

        public List<string> Requests { get; } = [];

        public void Answer(HttpStatusCode status, string body, int? retryAfterSeconds = null) => _answers.Enqueue((status, body, retryAfterSeconds));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.PathAndQuery.Replace("%5B%5D", "[]", StringComparison.Ordinal));
            var (status, body, retryAfter) = _answers.Count > 0 ? _answers.Dequeue() : (HttpStatusCode.InternalServerError, "", null);
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (retryAfter is { } seconds)
            {
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
            }

            return Task.FromResult(response);
        }
    }
}
