using Kinorascope.Domain.Common;

namespace Kinorascope.Application.OnlineServices;

/// <summary>A feature of the app that depends on online services.</summary>
public enum AppFeature
{
    /// <summary>Page <i>Completeness</i>: the missing episodes of the user's shows.</summary>
    SeriesCompleteness = 0,

    /// <summary>Page <i>Film series</i>: the missing parts of the user's film series.</summary>
    FilmSeries = 1,

    /// <summary><i>Health</i>: a film's length against its known running time.</summary>
    FilmLengthCheck = 2,

    /// <summary><i>Health</i>: an episode's length against its known running time.</summary>
    EpisodeLengthCheck = 3,

    /// <summary>AI verdicts on the picture.</summary>
    AiVerdicts = 4,

    /// <summary>Page <i>Claude usage</i>: the plan's limits or the API's cost.</summary>
    ClaudeUsage = 5,
}

/// <summary>
/// The one map of what each feature needs: a feature is served when the services at hand together supply every
/// capability of at least one of its alternatives. Settings' texts and the guide's feature × service table come from the same map.
/// </summary>
public static class FeatureNeeds
{
    private static readonly Dictionary<AppFeature, IReadOnlyList<IReadOnlySet<ServiceCapability>>> Map = new()
    {
        [AppFeature.SeriesCompleteness] = [Set(ServiceCapability.ShowSearch, ServiceCapability.ShowEpisodes)],
        [AppFeature.FilmSeries] =
        [
            Set(ServiceCapability.FilmSeries, ServiceCapability.FilmSearch),
            Set(ServiceCapability.FilmSeries, ServiceCapability.FilmIdentityFromFiles, ServiceCapability.FilmIdCrosswalk),
        ],
        [AppFeature.FilmLengthCheck] =
        [
            Set(ServiceCapability.FilmRuntime, ServiceCapability.FilmSearch),
            Set(ServiceCapability.FilmRuntime, ServiceCapability.FilmIdentityFromFiles, ServiceCapability.FilmIdCrosswalk),
        ],
        [AppFeature.EpisodeLengthCheck] = [Set(ServiceCapability.EpisodeRuntime, ServiceCapability.ShowSearch)],
        [AppFeature.AiVerdicts] = [Set(ServiceCapability.VisionAssessment)],
        [AppFeature.ClaudeUsage] = [Set(ServiceCapability.UsagePlanLimits), Set(ServiceCapability.UsageCost)],
    };

    /// <summary>Gets every feature.</summary>
    public static IReadOnlyList<AppFeature> Features { get; } = Enum.GetValues<AppFeature>();

    /// <summary>Returns the alternatives of a feature: each a set of capabilities that serves it together.</summary>
    /// <param name="feature">The feature.</param>
    /// <returns>The alternatives.</returns>
    public static IReadOnlyList<IReadOnlySet<ServiceCapability>> Of(AppFeature feature) => Map[feature];

    /// <summary>Returns whether services that supply these capabilities serve a feature.</summary>
    /// <param name="feature">The feature.</param>
    /// <param name="services">The services at hand.</param>
    /// <returns><see langword="true"/> when one alternative is covered.</returns>
    public static bool IsServed(AppFeature feature, IEnumerable<ServicePlugin> services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var supplied = services.SelectMany(service => service.Capabilities).ToHashSet();
        return Map[feature].Any(alternative => alternative.IsSubsetOf(supplied));
    }

    /// <summary>
    /// Returns the smallest groups of the given services that serve a feature together: no service of a group can be left out (TMDB alone
    /// serves the length of films; Plex and Wikidata do it together).
    /// </summary>
    /// <param name="feature">The feature.</param>
    /// <param name="services">The services to look through.</param>
    /// <returns>The groups, the smaller ones first, each in the services' given order.</returns>
    public static IReadOnlyList<IReadOnlyList<ServiceId>> Groups(AppFeature feature, IEnumerable<ServicePlugin> services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return [.. SmallestGroups([.. services.DistinctBy(service => service.Id)], group => IsServed(feature, group))];
    }

    /// <summary>Returns the services a feature can work with: every member of one of its <see cref="Groups"/> (named in a "turn on …" hint).</summary>
    /// <param name="feature">The feature.</param>
    /// <param name="services">The services to look through.</param>
    /// <returns>The services, in their given order.</returns>
    public static IReadOnlyList<ServiceId> Contributors(AppFeature feature, IEnumerable<ServicePlugin> services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var list = services.DistinctBy(service => service.Id).ToList();
        var members = Groups(feature, list).SelectMany(group => group).ToHashSet();
        return [.. list.Select(service => service.Id).Where(members.Contains)];
    }

    /// <summary>
    /// Returns the services a feature uses when they are on but does not need: they make another way of serving it complete (Plex's ids
    /// spare TMDB the search of a film for its film series).
    /// </summary>
    /// <param name="feature">The feature.</param>
    /// <param name="services">The services to look through.</param>
    /// <returns>The services, in their given order.</returns>
    public static IReadOnlyList<ServiceId> Helpers(AppFeature feature, IEnumerable<ServicePlugin> services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var list = services.DistinctBy(service => service.Id).ToList();
        var contributors = Contributors(feature, list).ToHashSet();
        var members = Map[feature]
            .SelectMany(alternative => SmallestGroups(list, group => alternative.IsSubsetOf(group.SelectMany(service => service.Capabilities))))
            .SelectMany(group => group)
            .ToHashSet();
        return [.. list.Select(service => service.Id).Where(id => members.Contains(id) && !contributors.Contains(id))];
    }

    /// <summary>Returns the services a feature uses when they are on: its contributors and its helpers.</summary>
    /// <param name="feature">The feature.</param>
    /// <param name="services">The services to look through.</param>
    /// <returns>The services, in their given order.</returns>
    public static IReadOnlyList<ServiceId> Users(AppFeature feature, IEnumerable<ServicePlugin> services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var list = services.DistinctBy(service => service.Id).ToList();
        var used = Contributors(feature, list).Concat(Helpers(feature, list)).ToHashSet();
        return [.. list.Select(service => service.Id).Where(used.Contains)];
    }

    private static HashSet<ServiceCapability> Set(params ServiceCapability[] capabilities) => [.. capabilities];

    /// <summary>The smallest groups that pass a test: every group of the services, the smaller first; a group holding one that passed is skipped.</summary>
    private static List<IReadOnlyList<ServiceId>> SmallestGroups(IReadOnlyList<ServicePlugin> services, Func<IReadOnlyList<ServicePlugin>, bool> serves)
    {
        if (services.Count > 16)
        {
            throw new ArgumentException("Too many services to weigh every group of them.", nameof(services));
        }

        var found = new List<int>();
        foreach (var mask in Enumerable.Range(1, (1 << services.Count) - 1).OrderBy(mask => System.Numerics.BitOperations.PopCount((uint)mask)).ThenBy(mask => mask))
        {
            if (found.Exists(smaller => (smaller & mask) == smaller))
            {
                continue;
            }

            if (serves([.. services.Where((_, index) => (mask & (1 << index)) != 0)]))
            {
                found.Add(mask);
            }
        }

        return [.. found.Select(mask => (IReadOnlyList<ServiceId>)[.. services.Where((_, index) => (mask & (1 << index)) != 0).Select(service => service.Id)])];
    }
}
