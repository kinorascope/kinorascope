using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Desktop.Composition;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.ViewModels;
using Kinorascope.Infrastructure.Configuration;
using Kinorascope.Infrastructure.Persistence;
using Shouldly;
using Xunit;
using Kinorascope.Domain.Common;

namespace Kinorascope.Architecture.Tests;

/// <summary>
/// The two editions: the Store edition is built without TMDB and Claude Code — the app's assembly does not reference them and
/// registers no service of theirs — and the Full edition has both; the Anthropic API is in both. The tests run once per edition (the
/// build's constant decides which side is checked); the packaging script also checks the Store package's files.
/// </summary>
public sealed class EditionTests
{
    private const string ClaudeCodeAssembly = "Kinorascope.Infrastructure.ClaudeCli";
    private const string TmdbAssembly = "Kinorascope.Infrastructure.Tmdb";
    private const string AnthropicApiAssembly = "Kinorascope.Infrastructure.AnthropicApi";

    [Fact]
    public void Both_editions_reference_and_register_the_anthropic_api()
    {
        AppReferences.ShouldContain(AnthropicApiAssembly);
        var edition = BuildEdition();
        edition.Has(ServiceId.AnthropicApi).ShouldBeTrue();
        edition.Offers(AppFeature.AiVerdicts).ShouldBeTrue();
        edition.Offers(AppFeature.ClaudeUsage).ShouldBeTrue();
    }

    [Fact]
    public void Both_editions_register_wikidata_and_offer_the_films_length_with_plex()
    {
        var edition = BuildEdition();
        edition.Has(ServiceId.Wikidata).ShouldBeTrue();
        edition.Offers(AppFeature.FilmLengthCheck).ShouldBeTrue("Plex's ids and Wikidata's runtimes");
    }

    [Fact]
    public void Both_editions_register_tvmaze_and_offer_the_missing_episodes_and_their_length()
    {
        var edition = BuildEdition();
        edition.Has(ServiceId.TvMaze).ShouldBeTrue();
        edition.Offers(AppFeature.SeriesCompleteness).ShouldBeTrue();
        edition.Offers(AppFeature.EpisodeLengthCheck).ShouldBeTrue();
    }

    [Fact]
    public void The_about_page_names_only_the_services_and_credits_of_the_edition()
    {
        var about = new AboutViewModel(new DataFolderLayout(Path.Combine(Path.GetTempPath(), "kinorascope-about")), BuildEdition());
        about.ShowsTvMaze.ShouldBeTrue();
        about.ShowsWikidata.ShouldBeTrue();
#if KINORASCOPE_FULL
        about.ClaudeNoticeText.ShouldBe(Strings.About_NoticeClaude);
        about.ToolsText.ShouldContain(Strings.About_ToolsClaudeCode);
        about.Features.ShouldContain(Strings.About_FeatureCollections);
        about.ShowsTmdb.ShouldBeTrue();
#else
        about.ClaudeNoticeText.ShouldBe(Strings.About_NoticeAnthropicApi);
        about.ToolsText.ShouldNotContain("Claude Code");
        about.Features.ShouldContain(Strings.About_FeatureEpisodes);
        about.Features.ShouldNotContain(Strings.About_FeatureCollections);
        about.ShowsTmdb.ShouldBeFalse();
#endif
    }

    private static IReadOnlyList<string> AppReferences { get; } =
        typeof(AppHost).Assembly.GetReferencedAssemblies().Select(name => name.Name ?? string.Empty).ToList();

#if KINORASCOPE_FULL
    [Fact]
    public void The_full_edition_says_so() => AppHost.Edition.ShouldBe(AppEdition.Full);

    [Fact]
    public void The_full_edition_references_tmdb_and_claude_code()
    {
        AppReferences.ShouldContain(ClaudeCodeAssembly);
        AppReferences.ShouldContain(TmdbAssembly);
    }

    [Fact]
    public void The_full_edition_registers_tmdb_and_claude_code_and_offers_every_feature()
    {
        var edition = BuildEdition();
        edition.Has(ServiceId.Tmdb).ShouldBeTrue();
        edition.Has(ServiceId.ClaudeCode).ShouldBeTrue();
        edition.Offers(AppFeature.SeriesCompleteness).ShouldBeTrue();
        edition.Offers(AppFeature.FilmSeries).ShouldBeTrue();
        edition.Offers(AppFeature.AiVerdicts).ShouldBeTrue();
    }
#else
    [Fact]
    public void The_store_edition_says_so() => AppHost.Edition.ShouldBe(AppEdition.Store);

    [Fact]
    public void The_store_edition_references_neither_tmdb_nor_claude_code()
    {
        AppReferences.ShouldNotContain(ClaudeCodeAssembly);
        AppReferences.ShouldNotContain(TmdbAssembly);
    }

    [Fact]
    public void The_store_edition_registers_neither_tmdb_nor_claude_code()
    {
        var edition = BuildEdition();
        edition.Has(ServiceId.Tmdb).ShouldBeFalse();
        edition.Has(ServiceId.ClaudeCode).ShouldBeFalse();
        edition.Edition.ShouldBe(AppEdition.Store);
    }
#endif

    /// <summary>The edition as the app composes it: the Plex plug-in comes with the persistence (its database is read there) in both
    /// editions, the rest with the edition's services.</summary>
    private static EditionInfo BuildEdition()
    {
        using var provider = new ServiceCollection().AddKinorascopePersistence().AddKinorascopeEditionServices().BuildServiceProvider();
        return provider.GetRequiredService<EditionInfo>();
    }
}
