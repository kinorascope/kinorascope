using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Domain.Tests.Collection;

/// <summary>A show's and a film's links to several services: one per service, independent of each other.</summary>
public sealed class ServiceLinkTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

    private static ShowReference Reference(int id, string name) =>
        new(id, name, "tt0000001", ShowStatus.Ended, new DateOnly(2001, 1, 1), new DateOnly(2002, 1, 1), null,
            [new ReferenceEpisode(1, 1, new DateOnly(2001, 1, 1), 45, "Pilot"), new ReferenceEpisode(0, 1, null, null, "Special")]);

    [Fact]
    public void A_show_keeps_one_link_per_service_and_each_service_decides_on_its_own()
    {
        var show = TrackedShow.Track(LibraryId.New(), "Example Show", 2001, Now);
        show.Confirm(ServiceId.Tmdb, 101, "Example Show", Now);
        var applied = show.ApplyAutomaticMatch(ServiceId.TvMaze,
            new ShowMatchDecision(ShowMatchState.Matched, new ShowCandidate(202, "Example Show", 2001, 1.0), []), Now);

        applied.ShouldBeTrue("the user's decision at TMDB does not hold the search at TVmaze back");
        show.Links.Count.ShouldBe(2);
        (show.LinkAt(ServiceId.Tmdb)!.ExternalId, show.LinkAt(ServiceId.Tmdb)!.State, show.LinkAt(ServiceId.Tmdb)!.Source)
            .ShouldBe(("101", ShowMatchState.Confirmed, LinkSource.Owner));
        (show.LinkAt(ServiceId.TvMaze)!.ExternalId, show.LinkAt(ServiceId.TvMaze)!.State, show.LinkAt(ServiceId.TvMaze)!.Source)
            .ShouldBe(("202", ShowMatchState.Matched, LinkSource.Search));
        show.LinkAt(ServiceId.Wikidata).ShouldBeNull();
        show.ApplyAutomaticMatch(ServiceId.Tmdb, new ShowMatchDecision(ShowMatchState.Matched, new ShowCandidate(999, "Other", 2001, 1.0), []), Now)
            .ShouldBeFalse("a search never changes the user's decision");
    }

    [Fact]
    public void Facts_belong_to_the_service_that_answered_them_and_go_only_with_that_service()
    {
        var show = TrackedShow.Track(LibraryId.New(), "Example Show", 2001, Now);
        show.Confirm(ServiceId.Tmdb, 101, "Example Show", Now);
        show.ApplyReference(ServiceId.Tmdb, Reference(101, "Example Show"), Now);
        show.Confirm(ServiceId.TvMaze, 202, "Example Show", Now);
        show.ApplyReference(ServiceId.TvMaze, Reference(202, "Example Show"), Now);

        show.LinkAt(ServiceId.Tmdb)!.Episodes.Count.ShouldBe(1, "regular seasons only");
        show.RemoveServiceData(ServiceId.Tmdb, Now.AddMonths(7)).ShouldBeTrue();
        show.LinkAt(ServiceId.Tmdb)!.Facts.ShouldBeNull();
        show.LinkAt(ServiceId.Tmdb)!.ExternalId.ShouldBe("101", "the link stays");
        show.LinkAt(ServiceId.TvMaze)!.Episodes.Count.ShouldBe(1, "another service's facts stay");
        show.RemoveServiceData(ServiceId.Wikidata, Now).ShouldBeFalse();
    }

    [Fact]
    public void Facts_are_applied_only_to_the_linked_entry_of_their_service()
    {
        var show = TrackedShow.Track(LibraryId.New(), "Example Show", 2001, Now);
        Should.Throw<DomainException>(() => show.ApplyReference(ServiceId.Tmdb, Reference(101, "Example Show"), Now));
        show.Confirm(ServiceId.Tmdb, 101, "Example Show", Now);
        Should.Throw<DomainException>(() => show.ApplyReference(ServiceId.Tmdb, Reference(102, "Another"), Now));
    }

    [Fact]
    public void The_media_server_match_keeps_the_server_key_on_its_own_link()
    {
        var film = TrackedFilm.Track("Example Film", 2020, Now);
        film.ApplyServerMatch(ServiceId.Tmdb, 603, "Example Film", "tmdb:603", Now).ShouldBeTrue();

        film.ServerKey.ShouldBe("tmdb:603");
        (film.LinkAt(ServiceId.Plex)!.ExternalId, film.LinkAt(ServiceId.Plex)!.Source).ShouldBe(("tmdb:603", LinkSource.MediaServer));
        (film.LinkAt(ServiceId.Tmdb)!.ExternalId, film.LinkAt(ServiceId.Tmdb)!.Source).ShouldBe(("603", LinkSource.MediaServer));
        FilmSeriesPolicy.IsServerDue(film, ServiceId.Tmdb, new ServerFilmId(603, null)).ShouldBeFalse("the same key");
        FilmSeriesPolicy.IsServerDue(film, ServiceId.Tmdb, new ServerFilmId(604, null)).ShouldBeTrue("another key");

        film.Reject(ServiceId.Tmdb, Now);
        film.ApplyServerMatch(ServiceId.Tmdb, 604, null, "tmdb:604", Now).ShouldBeFalse("never over the user's decision");
        FilmSeriesPolicy.IsServerDue(film, ServiceId.Tmdb, new ServerFilmId(604, null)).ShouldBeFalse();
    }

    [Fact]
    public void A_film_series_belongs_to_its_service_and_keeps_text_ids()
    {
        var series = FilmCollection.Read(ServiceId.Tmdb, new CollectionReference(10, "Example Collection",
            [new CollectionPart(2, "Example Film 2", new DateOnly(2022, 1, 1)), new CollectionPart(1, "Example Film", new DateOnly(2020, 1, 1))]), Now);

        (series.Service, series.ExternalId).ShouldBe((ServiceId.Tmdb, "10"));
        series.Parts.Select(part => part.Id).ShouldBe(["1", "2"], "in release order");
        series.SetPartIgnored("2", ignored: true);
        series.IgnoredParts.ShouldBe(["2"]);
        Should.Throw<DomainException>(() => series.Apply(new CollectionReference(11, "Another", []), Now));
    }
}
