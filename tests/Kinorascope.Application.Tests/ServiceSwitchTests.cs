using Kinorascope.Application.Collection;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Domain.Common;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Kinorascope.Application.Tests;

/// <summary>The user's switches and order of the services: what is on, who answers first, which features work.</summary>
public sealed class ServiceSwitchTests
{
    private readonly FakeSettings _settings = new();

    private OnlineServiceRegistry Registry() => TestServices.Registry(_settings);

    [Fact]
    public void The_saved_order_comes_first_then_the_default_order_and_only_the_services_turned_on()
    {
        var registry = Registry();
        registry.Order(ServiceCapability.ShowEpisodes).ShouldBe([ServiceId.Tmdb, ServiceId.TvMaze]);
        registry.Order(ServiceCapability.VisionAssessment).ShouldBe([ServiceId.AnthropicApi, ServiceId.ClaudeCode], "the API before the plan by default");

        _settings.Current.Services.Order[nameof(ServiceCapability.ShowEpisodes)] = ["tvmaze", "not-a-service", "tvmaze"];
        registry.Order(ServiceCapability.ShowEpisodes).ShouldBe([ServiceId.TvMaze, ServiceId.Tmdb], "an unknown or repeated id is skipped");

        _settings.Current.Services.Off.Add("tvmaze");
        registry.Order(ServiceCapability.ShowEpisodes).ShouldBe([ServiceId.Tmdb]);
    }

    [Fact]
    public void Plex_follows_its_own_setting_and_the_other_services_the_list_of_services_turned_off()
    {
        var registry = Registry();
        _settings.Current.Metadata.UsePlexIds = false;
        registry.IsOn(ServiceId.Plex).ShouldBeFalse();
        _settings.Current.Metadata.UsePlexIds = true;
        _settings.Current.Services.Off.Add("plex");
        registry.IsOn(ServiceId.Plex).ShouldBeTrue("Plex is switched by Film ids from Plex only");

        registry.IsOn(ServiceId.Tmdb).ShouldBeTrue();
        _settings.Current.Services.Off.Add("tmdb");
        registry.IsOn(ServiceId.Tmdb).ShouldBeFalse();
    }

    [Fact]
    public void A_service_the_edition_did_not_build_in_is_never_on_and_its_features_are_not_in_the_edition()
    {
        var registry = new OnlineServiceRegistry(new EditionInfo(AppEdition.Store, [KnownServices.Plex]), _settings);
        _settings.Current.Metadata.UsePlexIds = true;

        registry.IsOn(ServiceId.Tmdb).ShouldBeFalse();
        registry.Order(ServiceCapability.FilmRuntime).ShouldBeEmpty();
        registry.State(AppFeature.FilmSeries).ShouldBe(FeatureState.NotInEdition);
        registry.State(AppFeature.AiVerdicts).ShouldBe(FeatureState.NotInEdition);
    }

    [Fact]
    public void A_feature_is_off_only_when_every_service_that_could_serve_it_is_turned_off()
    {
        var registry = Registry();
        _settings.Current.Metadata.UsePlexIds = true;
        registry.State(AppFeature.SeriesCompleteness).ShouldBe(FeatureState.Available);

        _settings.Current.Services.Off.Add("tmdb");
        registry.State(AppFeature.SeriesCompleteness).ShouldBe(FeatureState.Available, "TVmaze serves it");
        registry.State(AppFeature.FilmLengthCheck).ShouldBe(FeatureState.Available, "Plex's ids and Wikidata's runtimes");
        registry.State(AppFeature.FilmSeries).ShouldBe(FeatureState.TurnedOff, "only TMDB knows film series");

        _settings.Current.Metadata.UsePlexIds = false;
        registry.State(AppFeature.FilmLengthCheck).ShouldBe(FeatureState.TurnedOff, "Wikidata alone finds no film by its title");

        _settings.Current.Services.Off.Add("tvmaze");
        registry.State(AppFeature.SeriesCompleteness).ShouldBe(FeatureState.TurnedOff);

        _settings.Current.Services.Off.Add("claude-code");
        registry.State(AppFeature.AiVerdicts).ShouldBe(FeatureState.Available, "the API still serves it");
        _settings.Current.Services.Off.Add("anthropic-api");
        registry.State(AppFeature.AiVerdicts).ShouldBe(FeatureState.TurnedOff);
    }

    [Fact]
    public void The_handlers_take_the_sources_turned_on_in_the_users_order_and_the_placeholder_when_none_is()
    {
        var tmdb = Source(ServiceId.Tmdb);
        var tvmaze = Source(ServiceId.TvMaze);
        var sources = new MetadataSources([tvmaze, tmdb], [], Registry());

        sources.ShowSources(ServiceCapability.ShowEpisodes).ShouldBe([tmdb, tvmaze], "the order, not the registrations'");
        _settings.Current.Services.Order[nameof(ServiceCapability.ShowEpisodes)] = ["tvmaze"];
        sources.FirstShowSource(ServiceCapability.ShowEpisodes).ShouldBe(tvmaze);

        _settings.Current.Services.Off.AddRange(["tmdb", "tvmaze"]);
        MetadataSources.IsNone(sources.FirstShowSource(ServiceCapability.ShowEpisodes)).ShouldBeTrue();
        MetadataSources.IsNone(sources.ShowSourceIfOn(ServiceId.Tmdb)).ShouldBeTrue();
        MetadataSources.IsNone(sources.FirstFilmSource(ServiceCapability.FilmSeries)).ShouldBeTrue("no film source at all");
        sources.BuiltInShowSource(ServiceId.Tmdb).ShouldBe(tmdb, "Settings' key test works with TMDB turned off");
    }

    private static ISeriesMetadataSource Source(ServiceId service)
    {
        var source = Substitute.For<ISeriesMetadataSource>();
        source.Service.Returns(service);
        source.IsConfigured.Returns(true);
        return source;
    }
}
