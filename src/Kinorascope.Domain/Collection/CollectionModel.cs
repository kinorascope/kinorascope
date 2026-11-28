namespace Kinorascope.Domain.Collection;

/// <summary>How a show of the catalogue is linked to the reference database (TMDB).</summary>
public enum ShowMatchState
{
    /// <summary>Not searched yet.</summary>
    Unchecked = 0,

    /// <summary>Matched automatically (clear title + year match).</summary>
    Matched = 1,

    /// <summary>Confirmed or chosen by the user — never changed automatically.</summary>
    Confirmed = 2,

    /// <summary>Several or doubtful candidates — waits for the user.</summary>
    NeedsConfirmation = 3,

    /// <summary>The search found nothing.</summary>
    NotFound = 4,

    /// <summary>The user marked the show as not listed in the reference database (local checks only).</summary>
    NotListed = 5,
}

/// <summary>Production status of a show in the reference database.</summary>
public enum ShowStatus
{
    /// <summary>Unknown.</summary>
    Unknown = 0,

    /// <summary>Still running (returning series, in production).</summary>
    Running = 1,

    /// <summary>Ended.</summary>
    Ended = 2,

    /// <summary>Cancelled.</summary>
    Canceled = 3,

    /// <summary>Announced or planned, nothing aired yet.</summary>
    Planned = 4,
}

/// <summary>What a user's ignore entry covers.</summary>
public enum GapIgnoreScope
{
    /// <summary>A whole season.</summary>
    Season = 0,

    /// <summary>One episode.</summary>
    Episode = 1,
}

/// <summary>One episode in the reference database (regular seasons only; specials are not stored).</summary>
/// <param name="Season">Season number (≥ 1).</param>
/// <param name="Number">Episode number within the season.</param>
/// <param name="AirDate">First air date; <see langword="null"/> when not announced.</param>
/// <param name="RuntimeMinutes">Runtime in minutes, when known.</param>
/// <param name="Name">Episode title.</param>
public sealed record ReferenceEpisode(int Season, int Number, DateOnly? AirDate, int? RuntimeMinutes, string? Name);

/// <summary>The next episode announced by the reference database.</summary>
/// <param name="Season">Season number.</param>
/// <param name="Number">Episode number.</param>
/// <param name="AirDate">Air date, when known.</param>
/// <param name="Name">Episode title.</param>
public sealed record NextEpisodeInfo(int Season, int Number, DateOnly? AirDate, string? Name);

/// <summary>Everything the reference database says about one show.</summary>
/// <param name="ExternalId">Id in the reference database (TMDB).</param>
/// <param name="Name">Name in the reference database.</param>
/// <param name="ImdbId">IMDb id (<c>tt…</c>), when known.</param>
/// <param name="Status">Production status.</param>
/// <param name="FirstAirDate">First air date.</param>
/// <param name="LastAirDate">Last air date.</param>
/// <param name="Next">The next announced episode.</param>
/// <param name="Episodes">Every episode of the regular seasons.</param>
public sealed record ShowReference(
    int ExternalId,
    string Name,
    string? ImdbId,
    ShowStatus Status,
    DateOnly? FirstAirDate,
    DateOnly? LastAirDate,
    NextEpisodeInfo? Next,
    IReadOnlyList<ReferenceEpisode> Episodes);

/// <summary>One search hit of the reference database.</summary>
/// <param name="ExternalId">Id in the reference database.</param>
/// <param name="Name">Name.</param>
/// <param name="OriginalName">Original-language name.</param>
/// <param name="FirstAirDate">First air date.</param>
public sealed record ShowSearchHit(int ExternalId, string Name, string? OriginalName, DateOnly? FirstAirDate);

/// <summary>A candidate kept for the user's confirmation.</summary>
/// <param name="ExternalId">Id in the reference database.</param>
/// <param name="Name">Name.</param>
/// <param name="FirstAirYear">Year of the first air date.</param>
/// <param name="Similarity">Title similarity 0–1.</param>
public sealed record ShowCandidate(int ExternalId, string Name, int? FirstAirYear, double Similarity);

/// <summary>A user's decision to ignore a season or an episode in the gap list.</summary>
/// <param name="Scope">Season or episode.</param>
/// <param name="Season">Season number.</param>
/// <param name="Episode">Episode number (episode scope only).</param>
/// <param name="Note">Optional note.</param>
/// <param name="AtUtc">When the user decided.</param>
public sealed record GapIgnore(GapIgnoreScope Scope, int Season, int? Episode, string? Note, DateTime AtUtc)
{
    /// <summary>Returns whether the entry covers an episode.</summary>
    /// <param name="season">Season.</param>
    /// <param name="episode">Episode.</param>
    /// <returns><see langword="true"/> when ignored.</returns>
    public bool Covers(int season, int episode) => Season == season && (Scope == GapIgnoreScope.Season || Episode == episode);
}

/// <summary>An episode file of the catalogue as seen by the gap policy (a multi-episode file covers a range).</summary>
/// <param name="Season">Season number.</param>
/// <param name="FirstNumber">First episode number.</param>
/// <param name="LastNumber">Last episode number (same as the first for a single episode).</param>
/// <param name="DurationSeconds">Duration of the file, when probed.</param>
/// <param name="Title">Episode title from the file name, when present.</param>
public sealed record OwnedEpisode(int Season, int FirstNumber, int LastNumber, double? DurationSeconds, string? Title = null);

/// <summary>How the user's episode files are compared with the reference episode list.</summary>
public enum EpisodeNumberingMode
{
    /// <summary>Season and episode numbers of the file names (the default).</summary>
    FileNumbers = 0,

    /// <summary>Episode titles of the file names matched with the reference titles (another order or season split).</summary>
    Titles = 1,

    /// <summary>All episodes one after another in aired order (everything there, seasons cut differently).</summary>
    Order = 2,

    /// <summary>The user's season table (a folder holding another season, a season split in two).</summary>
    SeasonTable = 3,
}

/// <summary>
/// One row of the user's season table: the files of <paramref name="LocalSeason"/> from episode
/// <paramref name="LocalFromEpisode"/> on are <paramref name="ReferenceSeason"/> from episode
/// <paramref name="ReferenceFromEpisode"/> on in the reference database (until the next row of the same local season).
/// </summary>
/// <param name="LocalSeason">Season number in the file names.</param>
/// <param name="LocalFromEpisode">First episode number in the file names this row applies to.</param>
/// <param name="ReferenceSeason">Season number in the reference database.</param>
/// <param name="ReferenceFromEpisode">Episode number in the reference database of the row's first file.</param>
public sealed record SeasonMapping(int LocalSeason, int LocalFromEpisode, int ReferenceSeason, int ReferenceFromEpisode);
