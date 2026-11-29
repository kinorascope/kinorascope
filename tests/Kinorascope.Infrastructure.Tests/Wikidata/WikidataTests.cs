using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Kinorascope.Application.Collection;
using Kinorascope.Domain.Common;
using Kinorascope.Infrastructure.Wikidata;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.Wikidata;

/// <summary>
/// Wikidata against a stand-in that answers in the SPARQL results format (the shape of the answers measured 2026-11-29 — knowledge
/// <i>public-data-sources-coverage</i> — with invented ids): the query sent (TMDB and IMDb ids, only ids), the items and the shortest
/// duration read back, the pace and a 429 waited out.
/// </summary>
public sealed class WikidataTests
{
    private readonly CannedHandler _api = new();
    private readonly List<TimeSpan> _waits = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Films_are_found_by_their_tmdb_or_imdb_ids_with_their_shortest_duration()
    {
        _api.Answer(HttpStatusCode.OK, """
            {"head":{"vars":["item","tmdb","imdb","shortest"]},"results":{"bindings":[
              {"item":{"type":"uri","value":"http://www.wikidata.org/entity/Q900001"},"tmdb":{"type":"literal","value":"640101"},
               "shortest":{"type":"literal","datatype":"http://www.w3.org/2001/XMLSchema#decimal","value":"5880"}},
              {"item":{"type":"uri","value":"http://www.wikidata.org/entity/Q900001"},"tmdb":{"type":"literal","value":"640101"},
               "shortest":{"type":"literal","value":"7200"}},
              {"item":{"type":"uri","value":"http://www.wikidata.org/entity/Q900002"},"imdb":{"type":"literal","value":"tt7700002"}},
              {"item":{"type":"uri","value":"http://www.wikidata.org/entity/Q900003"},"tmdb":{"type":"literal","value":"640103"},
               "shortest":{"type":"literal","value":"6300"}}]}}
            """);
        FilmIds[] films = [new("kestrel point|1988", 640101, null), new("the ninth bell|2013", null, "tt7700002"), new("wolvenmoor|2008", 640109, "tt7700009")];

        var answers = await Source().LookUpAsync(films, Ct);

        answers.ShouldBe([new FilmCrosswalkAnswer("kestrel point|1988", "Q900001", 98), new FilmCrosswalkAnswer("the ninth bell|2013", "Q900002", null)]);
        var sent = _api.Requests.ShouldHaveSingleItem();
        sent.ShouldContain("wdt:P4947");
        sent.ShouldContain("\"640101\"");
        sent.ShouldContain("\"tt7700002\"");
        sent.ShouldContain("wdt:P345");
        sent.ShouldContain("psn:P2047");
        sent.ShouldNotContain("kestrel", Case.Insensitive, "only ids are sent, never a title");
    }

    [Fact]
    public async Task A_429_is_waited_out_and_queries_keep_a_second_apart()
    {
        _api.Answer((HttpStatusCode)429, "", retryAfterSeconds: 4);
        _api.Answer(HttpStatusCode.OK, Empty);
        _api.Answer(HttpStatusCode.OK, Empty);
        var source = Source();
        FilmIds[] one = [new("a|2000", 1, null)];

        (await source.LookUpAsync(one, Ct)).ShouldBeEmpty();
        await source.LookUpAsync(one, Ct);

        _api.Requests.Count.ShouldBe(3);
        _waits.ShouldContain(TimeSpan.FromSeconds(4));
        _waits.Any(wait => wait > TimeSpan.Zero && wait <= TimeSpan.FromSeconds(1)).ShouldBeTrue("a second between queries");
        source.Service.ShouldBe(ServiceId.Wikidata);
    }

    [Fact]
    public async Task A_failure_of_the_endpoint_is_reported_and_a_batch_never_goes_over_its_size()
    {
        _api.Answer(HttpStatusCode.InternalServerError, "");
        (await Should.ThrowAsync<MetadataSourceException>(() => Source().LookUpAsync([new("a|2000", 1, null)], Ct))).Kind.ShouldBe(MetadataFailureKind.Unavailable);

        for (var i = 0; i < 3; i++)
        {
            _api.Answer(HttpStatusCode.OK, Empty);
        }

        _api.Requests.Clear();
        var many = Enumerable.Range(1, WikidataFilmSource.MostPerQuery + 5).Select(n => new FilmIds($"film {n}|2000", n, null)).ToList();
        await Source().LookUpAsync(many, Ct);
        _api.Requests.Count.ShouldBe(2, "two batches");
    }

    private const string Empty = """{"head":{"vars":["item"]},"results":{"bindings":[]}}""";

    private WikidataFilmSource Source() =>
        new(new HttpClient(_api), NullLogger<WikidataFilmSource>.Instance, (wait, _) =>
        {
            _waits.Add(wait);
            return Task.CompletedTask;
        });

    /// <summary>Answers every request with the next canned answer and records the queries sent.</summary>
    private sealed class CannedHandler : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Body, int? RetryAfter)> _answers = new();

        public List<string> Requests { get; } = [];

        public void Answer(HttpStatusCode status, string body, int? retryAfterSeconds = null) => _answers.Enqueue((status, body, retryAfterSeconds));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var form = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Requests.Add(Uri.UnescapeDataString(form.Replace('+', ' ')));
            var (status, body, retryAfter) = _answers.Count > 0 ? _answers.Dequeue() : (HttpStatusCode.InternalServerError, "", null);
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/sparql-results+json") };
            if (retryAfter is { } seconds)
            {
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
            }

            return response;
        }
    }
}
