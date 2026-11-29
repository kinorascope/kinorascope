using Kinorascope.Application.OnlineServices;
using Kinorascope.Desktop.Resources;
using Kinorascope.Domain.Common;

namespace Kinorascope.Desktop.Services;

/// <summary>The words of the online services for the user: their names, what they send, the capabilities and the features.</summary>
public static class ServiceTexts
{
    /// <summary>Returns a service's name.</summary>
    /// <param name="service">The service.</param>
    /// <returns>The name.</returns>
    public static string Name(ServiceId service) =>
        service == ServiceId.Tmdb ? Strings.Service_Tmdb
        : service == ServiceId.TvMaze ? Strings.Service_TvMaze
        : service == ServiceId.Wikidata ? Strings.Service_Wikidata
        : service == ServiceId.Plex ? Strings.Service_Plex
        : service == ServiceId.AnthropicApi ? Strings.Service_AnthropicApi
        : service == ServiceId.ClaudeCode ? Strings.Service_ClaudeCode
        : service.Value;

    /// <summary>Returns what a service sends, and where.</summary>
    /// <param name="service">The service.</param>
    /// <returns>The sentence.</returns>
    public static string Sends(ServiceId service) =>
        service == ServiceId.Tmdb ? Strings.Service_Sends_Tmdb
        : service == ServiceId.TvMaze ? Strings.Service_Sends_TvMaze
        : service == ServiceId.Wikidata ? Strings.Service_Sends_Wikidata
        : service == ServiceId.Plex ? Strings.Service_Sends_Plex
        : service == ServiceId.AnthropicApi ? Strings.Service_Sends_AnthropicApi
        : service == ServiceId.ClaudeCode ? Strings.Service_Sends_ClaudeCode
        : string.Empty;

    /// <summary>Returns a capability's name.</summary>
    /// <param name="capability">The capability.</param>
    /// <returns>The name.</returns>
    public static string Capability(ServiceCapability capability) => capability switch
    {
        ServiceCapability.FilmIdentityFromFiles => Strings.Capability_FilmIdentityFromFiles,
        ServiceCapability.FilmIdCrosswalk => Strings.Capability_FilmIdCrosswalk,
        ServiceCapability.ShowIdCrosswalk => Strings.Capability_ShowIdCrosswalk,
        ServiceCapability.FilmSearch => Strings.Capability_FilmSearch,
        ServiceCapability.FilmRuntime => Strings.Capability_FilmRuntime,
        ServiceCapability.FilmSeries => Strings.Capability_FilmSeries,
        ServiceCapability.ShowSearch => Strings.Capability_ShowSearch,
        ServiceCapability.ShowEpisodes => Strings.Capability_ShowEpisodes,
        ServiceCapability.EpisodeRuntime => Strings.Capability_EpisodeRuntime,
        ServiceCapability.VisionAssessment => Strings.Capability_VisionAssessment,
        ServiceCapability.UsagePlanLimits => Strings.Capability_UsagePlanLimits,
        ServiceCapability.UsageCost => Strings.Capability_UsageCost,
        _ => capability.ToString(),
    };

    /// <summary>Returns a feature's name.</summary>
    /// <param name="feature">The feature.</param>
    /// <returns>The name.</returns>
    public static string Feature(AppFeature feature) => feature switch
    {
        AppFeature.SeriesCompleteness => Strings.Feature_SeriesCompleteness,
        AppFeature.FilmSeries => Strings.Feature_FilmSeries,
        AppFeature.FilmLengthCheck => Strings.Feature_FilmLengthCheck,
        AppFeature.EpisodeLengthCheck => Strings.Feature_EpisodeLengthCheck,
        AppFeature.AiVerdicts => Strings.Feature_AiVerdicts,
        AppFeature.ClaudeUsage => Strings.Feature_ClaudeUsage,
        _ => feature.ToString(),
    };

    /// <summary>Returns the names of several services joined for a sentence (<c>TMDB or TVmaze</c>).</summary>
    /// <param name="services">The services.</param>
    /// <param name="separator">The separator.</param>
    /// <returns>The text.</returns>
    public static string Names(IEnumerable<ServiceId> services, string separator = ", ") => string.Join(separator, services.Select(Name));
}
