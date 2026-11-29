using Kinorascope.Application.OnlineServices;
using Shouldly;
using Xunit;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Tests;

/// <summary>The services, what they supply and which features they serve.</summary>
public sealed class OnlineServicesTests
{
    private static readonly ServicePlugin Plex = KnownServices.Plex;
    private static readonly ServicePlugin Tmdb = KnownServices.Tmdb;
    private static readonly ServicePlugin TvMaze = KnownServices.TvMaze;
    private static readonly ServicePlugin Wikidata = KnownServices.Wikidata;
    private static readonly ServicePlugin ClaudeCode = KnownServices.ClaudeCode;

    [Theory]
    [InlineData("plex")]
    [InlineData("tvmaze")]
    [InlineData("anthropic-api")]
    [InlineData("a1")]
    public void A_service_id_is_a_lower_case_name(string value) => new ServiceId(value).Value.ShouldBe(value);

    [Theory]
    [InlineData("")]
    [InlineData("x")]
    [InlineData("TMDB")]
    [InlineData("-tmdb")]
    [InlineData("tm db")]
    [InlineData("a-name-longer-than-thirty-two-chars")]
    public void Anything_else_is_refused(string value) => Should.Throw<ArgumentException>(() => new ServiceId(value));

    [Fact]
    public void Two_ids_of_the_same_name_are_equal() => new ServiceId("tvmaze").ShouldBe(ServiceId.TvMaze);

    [Fact]
    public void Every_feature_has_a_need() =>
        FeatureNeeds.Features.ShouldAllBe(feature => FeatureNeeds.Of(feature).Count > 0 && FeatureNeeds.Of(feature).All(alternative => alternative.Count > 0));

    [Fact]
    public void Without_services_no_feature_is_served() => FeatureNeeds.Features.ShouldAllBe(feature => !FeatureNeeds.IsServed(feature, Array.Empty<ServicePlugin>()));

    [Fact]
    public void Tmdb_alone_serves_the_collection_and_length_features()
    {
        ServicePlugin[] services = [Tmdb];
        FeatureNeeds.IsServed(AppFeature.SeriesCompleteness, services).ShouldBeTrue();
        FeatureNeeds.IsServed(AppFeature.FilmSeries, services).ShouldBeTrue();
        FeatureNeeds.IsServed(AppFeature.FilmLengthCheck, services).ShouldBeTrue();
        FeatureNeeds.IsServed(AppFeature.EpisodeLengthCheck, services).ShouldBeTrue();
        FeatureNeeds.IsServed(AppFeature.AiVerdicts, services).ShouldBeFalse();
    }

    [Fact]
    public void TvMaze_serves_the_series_but_not_the_films()
    {
        ServicePlugin[] services = [TvMaze];
        FeatureNeeds.IsServed(AppFeature.SeriesCompleteness, services).ShouldBeTrue();
        FeatureNeeds.IsServed(AppFeature.EpisodeLengthCheck, services).ShouldBeTrue();
        FeatureNeeds.IsServed(AppFeature.FilmSeries, services).ShouldBeFalse();
        FeatureNeeds.IsServed(AppFeature.FilmLengthCheck, services).ShouldBeFalse();
    }

    [Fact]
    public void Wikidata_measures_films_only_together_with_plex_ids()
    {
        FeatureNeeds.IsServed(AppFeature.FilmLengthCheck, [Wikidata]).ShouldBeFalse();
        FeatureNeeds.IsServed(AppFeature.FilmLengthCheck, [Plex, Wikidata]).ShouldBeTrue();
        FeatureNeeds.IsServed(AppFeature.FilmSeries, [Plex, Wikidata]).ShouldBeFalse();
    }

    [Fact]
    public void The_contributors_of_a_feature_are_the_services_that_supply_one_of_its_needs()
    {
        FeatureNeeds.Contributors(AppFeature.FilmLengthCheck, [Plex, TvMaze, Wikidata, ClaudeCode])
            .ShouldBe([ServiceId.Plex, ServiceId.Wikidata]);
        FeatureNeeds.Contributors(AppFeature.ClaudeUsage, [Plex, ClaudeCode]).ShouldBe([ServiceId.ClaudeCode]);
    }

    [Fact]
    public void A_feature_works_with_its_smallest_groups_of_services_and_is_helped_by_those_that_complete_another_way()
    {
        static string[] Texts(IEnumerable<IReadOnlyList<ServiceId>> groups) => [.. groups.Select(group => string.Join("+", group))];

        Texts(FeatureNeeds.Groups(AppFeature.FilmLengthCheck, KnownServices.All)).ShouldBe(["tmdb", "wikidata+plex"]);
        Texts(FeatureNeeds.Groups(AppFeature.SeriesCompleteness, KnownServices.All)).ShouldBe(["tmdb", "tvmaze"]);
        FeatureNeeds.Contributors(AppFeature.FilmSeries, KnownServices.All).ShouldBe([ServiceId.Tmdb], "Wikidata knows no film series");
        FeatureNeeds.Helpers(AppFeature.FilmSeries, KnownServices.All).ShouldBe([ServiceId.Plex], "Plex's ids spare TMDB the search");
        FeatureNeeds.Users(AppFeature.FilmSeries, KnownServices.All).ShouldBe([ServiceId.Tmdb, ServiceId.Plex]);
        FeatureNeeds.Helpers(AppFeature.FilmLengthCheck, KnownServices.All).ShouldBeEmpty("Plex is needed already, with Wikidata");
    }

    [Fact]
    public void An_edition_offers_what_its_services_serve_and_keeps_one_plug_in_per_service()
    {
        var store = new EditionInfo(AppEdition.Store, [Plex, Plex]);
        store.Services.Count.ShouldBe(1);
        store.Has(ServiceId.Tmdb).ShouldBeFalse();
        FeatureNeeds.Features.ShouldAllBe(feature => !store.Offers(feature));

        var full = new EditionInfo(AppEdition.Full, [Plex, Tmdb, ClaudeCode]);
        full.Offers(AppFeature.AiVerdicts).ShouldBeTrue();
        full.Offers(AppFeature.ClaudeUsage).ShouldBeTrue();
        full.Offers(AppFeature.FilmSeries).ShouldBeTrue();
    }
}
