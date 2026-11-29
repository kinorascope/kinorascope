using Kinorascope.Domain.Common;

namespace Kinorascope.Application.OnlineServices;

/// <summary>
/// What each service the app knows supplies — the one place the adapters register from, and the source of the guide's
/// feature × service table (a test keeps the guide in step). An edition registers only the services it builds in.
/// </summary>
public static class KnownServices
{
    /// <summary>Gets Plex Media Server on the user's PC: the ids of the user's own film files.</summary>
    public static ServicePlugin Plex { get; } = ServicePlugin.Of(ServiceId.Plex, ServiceCapability.FilmIdentityFromFiles);

    /// <summary>Gets TMDB (Full edition only).</summary>
    public static ServicePlugin Tmdb { get; } = ServicePlugin.Of(
        ServiceId.Tmdb,
        ServiceCapability.FilmIdCrosswalk,
        ServiceCapability.ShowIdCrosswalk,
        ServiceCapability.FilmSearch,
        ServiceCapability.FilmRuntime,
        ServiceCapability.FilmSeries,
        ServiceCapability.ShowSearch,
        ServiceCapability.ShowEpisodes,
        ServiceCapability.EpisodeRuntime);

    /// <summary>Gets TVmaze: shows, their episodes and status, ids at other services.</summary>
    public static ServicePlugin TvMaze { get; } = ServicePlugin.Of(
        ServiceId.TvMaze,
        ServiceCapability.ShowIdCrosswalk,
        ServiceCapability.ShowSearch,
        ServiceCapability.ShowEpisodes,
        ServiceCapability.EpisodeRuntime);

    /// <summary>Gets Wikidata: film ids at other services and films' running times.</summary>
    public static ServicePlugin Wikidata { get; } = ServicePlugin.Of(ServiceId.Wikidata, ServiceCapability.FilmIdCrosswalk, ServiceCapability.FilmRuntime);

    /// <summary>Gets the Anthropic API with the user's own key: AI verdicts and their cost.</summary>
    public static ServicePlugin AnthropicApi { get; } = ServicePlugin.Of(ServiceId.AnthropicApi, ServiceCapability.VisionAssessment, ServiceCapability.UsageCost);

    /// <summary>Gets the user's own Claude Code and plan (Full edition only): AI verdicts and the plan's usage limits.</summary>
    public static ServicePlugin ClaudeCode { get; } = ServicePlugin.Of(ServiceId.ClaudeCode, ServiceCapability.VisionAssessment, ServiceCapability.UsagePlanLimits);

    /// <summary>Gets every known service, in the default order.</summary>
    public static IReadOnlyList<ServicePlugin> All { get; } = [AnthropicApi, ClaudeCode, Tmdb, TvMaze, Wikidata, Plex];

    /// <summary>Gets the services only the Full edition builds in: TMDB's terms and the plan's terms keep them out of the Store edition.</summary>
    public static IReadOnlySet<ServiceId> FullOnly { get; } = new HashSet<ServiceId> { ServiceId.Tmdb, ServiceId.ClaudeCode };
}
