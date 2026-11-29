using Kinorascope.Domain.Common;

namespace Kinorascope.Application.OnlineServices;

/// <summary>What a service can supply.</summary>
public enum ServiceCapability
{
    /// <summary>The ids of the user's own film files (Plex matched them).</summary>
    FilmIdentityFromFiles = 0,

    /// <summary>A film's id at one service finds the same film at this one (IMDb / TMDB ids ↔ the service's own).</summary>
    FilmIdCrosswalk = 1,

    /// <summary>Finds a film by its title and year.</summary>
    FilmSearch = 2,

    /// <summary>A film's running time.</summary>
    FilmRuntime = 3,

    /// <summary>The film series a film belongs to, with its parts.</summary>
    FilmSeries = 4,

    /// <summary>Finds a show by its title and year.</summary>
    ShowSearch = 5,

    /// <summary>A show's status and its episodes with season, number and air date.</summary>
    ShowEpisodes = 6,

    /// <summary>An episode's running time.</summary>
    EpisodeRuntime = 7,

    /// <summary>Judges the picture of a few frames (AI verdicts).</summary>
    VisionAssessment = 8,

    /// <summary>Reports the usage limits of the user's plan.</summary>
    UsagePlanLimits = 9,

    /// <summary>Reports the cost of the calls (API).</summary>
    UsageCost = 10,

    /// <summary>A show's id at one service finds the same show at this one (IMDb / TheTVDB ids ↔ the service's own).</summary>
    ShowIdCrosswalk = 11,
}

/// <summary>
/// A service an edition built in: its id and what it supplies. Every adapter registers one; what is not compiled into
/// an edition registers none, so the features it would serve are not part of that edition.
/// </summary>
/// <param name="Id">The service.</param>
/// <param name="Capabilities">What it supplies.</param>
public sealed record ServicePlugin(ServiceId Id, IReadOnlySet<ServiceCapability> Capabilities)
{
    /// <summary>Creates a plug-in.</summary>
    /// <param name="id">The service.</param>
    /// <param name="capabilities">What it supplies.</param>
    /// <returns>The plug-in.</returns>
    public static ServicePlugin Of(ServiceId id, params ServiceCapability[] capabilities) => new(id, capabilities.ToHashSet());
}
