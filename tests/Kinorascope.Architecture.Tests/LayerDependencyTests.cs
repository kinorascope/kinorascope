using System.Reflection;
using NetArchTest.Rules;
using Shouldly;
using Xunit;

namespace Kinorascope.Architecture.Tests;

/// <summary>
/// Enforces the dependency direction: Wpf → Application → Domain; Infrastructure.* → Application;
/// adapters never depend on each other or on the UI.
/// </summary>
public sealed class LayerDependencyTests
{
    private static readonly Assembly Domain = typeof(Domain.DomainAssemblyMarker).Assembly;
    private static readonly Assembly Application = typeof(Application.ApplicationAssemblyMarker).Assembly;
    private static readonly Assembly Infrastructure = typeof(Infrastructure.InfrastructureAssemblyMarker).Assembly;
    private static readonly Assembly Persistence = typeof(Infrastructure.Persistence.PersistenceAssemblyMarker).Assembly;
    private static readonly Assembly Media = typeof(Infrastructure.Media.MediaAssemblyMarker).Assembly;
    private static readonly Assembly ClaudeCli = typeof(Infrastructure.ClaudeCli.ClaudeCliAssemblyMarker).Assembly;
    private static readonly Assembly Tmdb = typeof(Infrastructure.Tmdb.TmdbAssemblyMarker).Assembly;
    private static readonly Assembly Vision = typeof(Infrastructure.Vision.VisionAssemblyMarker).Assembly;
    private static readonly Assembly AnthropicApi = typeof(Infrastructure.AnthropicApi.AnthropicApiAssemblyMarker).Assembly;
    private static readonly Assembly TvMaze = typeof(Infrastructure.TvMaze.TvMazeAssemblyMarker).Assembly;
    private static readonly Assembly Wikidata = typeof(Infrastructure.Wikidata.WikidataAssemblyMarker).Assembly;

    [Fact]
    public void Domain_references_no_other_solution_assembly_and_no_packages()
    {
        ReferencedAssemblyNames(Domain).ShouldAllBe(
            name => name.StartsWith("System", StringComparison.Ordinal)
                 || name == "netstandard"
                 || name == "mscorlib");
    }

    [Fact]
    public void Application_depends_only_on_domain_and_extension_abstractions()
    {
        var forbidden = new[]
        {
            "Kinorascope.Infrastructure", "Kinorascope.Desktop", "Microsoft.EntityFrameworkCore", "NLog", "Wpf.Ui",
            "CommunityToolkit.Mvvm", "PresentationFramework",
        };

        ReferencedAssemblyNames(Application).ShouldAllBe(name => !forbidden.Any(f => name.StartsWith(f, StringComparison.Ordinal)));
    }

    [Fact]
    public void Infrastructure_adapters_do_not_depend_on_the_ui()
    {
        foreach (var assembly in new[] { Infrastructure, Persistence, Media, ClaudeCli, Tmdb, Vision, AnthropicApi, TvMaze, Wikidata })
        {
            var result = Types.InAssembly(assembly)
                .ShouldNot()
                .HaveDependencyOnAny("Kinorascope.Desktop", "Wpf.Ui", "CommunityToolkit.Mvvm", "System.Windows")
                .GetResult();

            result.IsSuccessful.ShouldBeTrue(
                $"{assembly.GetName().Name} must not depend on the UI: {string.Join(", ", result.FailingTypeNames ?? [])}");
        }
    }

    [Fact]
    public void Adapters_do_not_depend_on_each_other()
    {
        AssertNoDependency(Persistence, "Kinorascope.Infrastructure.Media", "Kinorascope.Infrastructure.ClaudeCli", "Kinorascope.Infrastructure.Tmdb");
        AssertNoDependency(Media, "Kinorascope.Infrastructure.Persistence", "Kinorascope.Infrastructure.ClaudeCli", "Kinorascope.Infrastructure.Tmdb");
        AssertNoDependency(ClaudeCli, "Kinorascope.Infrastructure.Persistence", "Kinorascope.Infrastructure.Media", "Kinorascope.Infrastructure.Tmdb");
        AssertNoDependency(Tmdb, "Kinorascope.Infrastructure.Persistence", "Kinorascope.Infrastructure.Media", "Kinorascope.Infrastructure.ClaudeCli");
        AssertNoDependency(Vision,
            "Kinorascope.Infrastructure.Persistence", "Kinorascope.Infrastructure.Media", "Kinorascope.Infrastructure.ClaudeCli", "Kinorascope.Infrastructure.Tmdb",
            "Kinorascope.Infrastructure.AnthropicApi");
        AssertNoDependency(AnthropicApi,
            "Kinorascope.Infrastructure.Persistence", "Kinorascope.Infrastructure.Media", "Kinorascope.Infrastructure.ClaudeCli", "Kinorascope.Infrastructure.Tmdb");
        AssertNoDependency(ClaudeCli, "Kinorascope.Infrastructure.AnthropicApi");
        AssertNoDependency(TvMaze,
            "Kinorascope.Infrastructure.Persistence", "Kinorascope.Infrastructure.Media", "Kinorascope.Infrastructure.ClaudeCli", "Kinorascope.Infrastructure.Tmdb",
            "Kinorascope.Infrastructure.AnthropicApi", "Kinorascope.Infrastructure.Vision");
        AssertNoDependency(Tmdb, "Kinorascope.Infrastructure.TvMaze", "Kinorascope.Infrastructure.Wikidata");
        AssertNoDependency(Wikidata,
            "Kinorascope.Infrastructure.Persistence", "Kinorascope.Infrastructure.Media", "Kinorascope.Infrastructure.ClaudeCli", "Kinorascope.Infrastructure.Tmdb",
            "Kinorascope.Infrastructure.AnthropicApi", "Kinorascope.Infrastructure.Vision", "Kinorascope.Infrastructure.TvMaze");
        AssertNoDependency(Infrastructure,
            "Kinorascope.Infrastructure.Persistence", "Kinorascope.Infrastructure.Media", "Kinorascope.Infrastructure.ClaudeCli",
            "Kinorascope.Infrastructure.Tmdb", "Kinorascope.Infrastructure.Vision");
    }

    [Fact]
    public void Domain_types_do_not_depend_on_application_or_infrastructure_namespaces()
    {
        var result = Types.InAssembly(Domain)
            .ShouldNot()
            .HaveDependencyOnAny("Kinorascope.Application", "Kinorascope.Infrastructure", "Kinorascope.Desktop")
            .GetResult();

        result.IsSuccessful.ShouldBeTrue(string.Join(", ", result.FailingTypeNames ?? []));
    }

    private static void AssertNoDependency(Assembly assembly, params string[] forbiddenNamespaces)
    {
        var result = Types.InAssembly(assembly).ShouldNot().HaveDependencyOnAny(forbiddenNamespaces).GetResult();
        result.IsSuccessful.ShouldBeTrue(
            $"{assembly.GetName().Name} must not depend on {string.Join(", ", forbiddenNamespaces)}: " +
            string.Join(", ", result.FailingTypeNames ?? []));
    }

    private static IReadOnlyList<string> ReferencedAssemblyNames(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToList();
}
