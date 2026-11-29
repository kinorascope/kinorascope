namespace Kinorascope.Domain.Collection;

/// <summary>A season of the reference database the user does not have at all.</summary>
/// <param name="Season">Season number.</param>
/// <param name="AiredEpisodes">Aired episodes of the season.</param>
/// <param name="FirstAirDate">Air date of its first episode.</param>
public sealed record SeasonGap(int Season, int AiredEpisodes, DateOnly? FirstAirDate);

/// <summary>An aired episode the user does not have.</summary>
/// <param name="Season">Season number.</param>
/// <param name="Number">Episode number.</param>
/// <param name="Name">Episode title.</param>
/// <param name="AirDate">Air date.</param>
public sealed record EpisodeGap(int Season, int Number, string? Name, DateOnly? AirDate)
{
    /// <summary>Gets the episode code, e.g. <c>S03E02</c>.</summary>
    public string Code => FormattableString.Invariant($"S{Season:00}E{Number:00}");
}

/// <summary>What is missing from one show. Computed live; never stored.</summary>
/// <param name="AiredEpisodes">Regular episodes aired up to today (ignored seasons and episodes excluded).</param>
/// <param name="OwnedAiredEpisodes">Of those, the ones the user has (or that are probably inside a double-length file).</param>
/// <param name="NewSeasons">Aired seasons after the user's last season.</param>
/// <param name="MissingSeasons">Aired seasons before the user's last season that the user does not have.</param>
/// <param name="MissingEpisodes">Missing episodes inside owned seasons.</param>
/// <param name="ProbablyInDoubleFile">Episodes most likely contained in the user's double-length file of the previous episode.</param>
/// <param name="AnnouncedEpisodes">Episodes listed without an air date or with a future one.</param>
/// <param name="IgnoredCount">Aired episodes left out because the user ignores them.</param>
/// <param name="IsLocalOnly">Computed from the user's files alone (no reference data): only gaps between owned seasons and
/// episodes are visible.</param>
public sealed record SeriesGaps(
    int AiredEpisodes,
    int OwnedAiredEpisodes,
    IReadOnlyList<SeasonGap> NewSeasons,
    IReadOnlyList<SeasonGap> MissingSeasons,
    IReadOnlyList<EpisodeGap> MissingEpisodes,
    IReadOnlyList<EpisodeGap> ProbablyInDoubleFile,
    int AnnouncedEpisodes,
    int IgnoredCount,
    bool IsLocalOnly = false)
{
    /// <summary>Gets an empty result (no reference data).</summary>
    public static SeriesGaps None { get; } = new(0, 0, [], [], [], [], 0, 0);

    /// <summary>Gets a value indicating whether nothing aired is missing.</summary>
    public bool IsComplete => NewSeasons.Count == 0 && MissingSeasons.Count == 0 && MissingEpisodes.Count == 0;

    /// <summary>Gets the number of missing aired episodes (whole seasons included).</summary>
    public int MissingEpisodeCount => NewSeasons.Sum(s => s.AiredEpisodes) + MissingSeasons.Sum(s => s.AiredEpisodes) + MissingEpisodes.Count;
}

/// <summary>
/// Compares the user's episode files with the reference episode list. Only regular episodes aired
/// up to today count; specials are not stored at all. Multi-episode files cover their range. A missing episode directly
/// after an owned file that lasts ≥ <see cref="DoubleLengthFactor"/> × one episode (the shorter of the previous episode's
/// runtime and the season median) is listed as "probably inside a double-length file" (two-part pilots named <c>E01</c>, the
/// double episodes of a sitcom), never as missing.
/// Pure.
/// </summary>
public static class SeriesGapPolicy
{
    /// <summary>A file this many times longer than an episode is taken to contain the next episode too.</summary>
    public const double DoubleLengthFactor = 1.6;

    /// <summary>Computes the gaps of one show.</summary>
    /// <param name="owned">The user's episode files.</param>
    /// <param name="reference">The reference episodes (regular seasons).</param>
    /// <param name="ignores">The user's ignored seasons and episodes.</param>
    /// <param name="today">Today's date (local).</param>
    /// <returns>The gaps.</returns>
    public static SeriesGaps Evaluate(
        IReadOnlyList<OwnedEpisode> owned, IReadOnlyList<ReferenceEpisode> reference, IReadOnlyList<GapIgnore> ignores, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(owned);
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(ignores);
        if (reference.Count == 0)
        {
            return SeriesGaps.None;
        }

        var ownedNumbers = owned
            .Where(o => o.Season > 0)
            .SelectMany(o => Enumerable.Range(o.FirstNumber, Math.Max(1, o.LastNumber - o.FirstNumber + 1)).Select(n => (o.Season, Number: n)))
            .ToHashSet();
        var ownedSeasons = ownedNumbers.Select(n => n.Season).ToHashSet();
        var lastOwnedSeason = ownedSeasons.Count > 0 ? ownedSeasons.Max() : 0;

        var regular = reference.Where(e => e.Season > 0).ToList();
        var announced = regular.Count(e => e.AirDate is null || e.AirDate > today);
        var aired = regular.Where(e => e.AirDate is { } date && date <= today).ToList();
        var ignoredCount = aired.Count(e => ignores.Any(i => i.Covers(e.Season, e.Number)));
        aired = [.. aired.Where(e => !ignores.Any(i => i.Covers(e.Season, e.Number)))];

        var newSeasons = new List<SeasonGap>();
        var missingSeasons = new List<SeasonGap>();
        var missingEpisodes = new List<EpisodeGap>();
        var inDoubleFile = new List<EpisodeGap>();
        foreach (var season in aired.GroupBy(e => e.Season).OrderBy(g => g.Key))
        {
            var episodes = season.OrderBy(e => e.Number).ToList();
            if (!ownedSeasons.Contains(season.Key))
            {
                var gap = new SeasonGap(season.Key, episodes.Count, episodes[0].AirDate);
                (season.Key > lastOwnedSeason ? newSeasons : missingSeasons).Add(gap);
                continue;
            }

            var expectedSeconds = ExpectedEpisodeSeconds(season.Key, owned, regular);
            foreach (var episode in episodes.Where(e => !ownedNumbers.Contains((e.Season, e.Number))))
            {
                var gap = new EpisodeGap(episode.Season, episode.Number, episode.Name, episode.AirDate);
                (IsInsideDoubleFile(episode, owned, regular, expectedSeconds) ? inDoubleFile : missingEpisodes).Add(gap);
            }
        }

        var ownedAired = aired.Count(e => ownedNumbers.Contains((e.Season, e.Number))) + inDoubleFile.Count;
        return new SeriesGaps(aired.Count, ownedAired, newSeasons, missingSeasons, missingEpisodes, inDoubleFile, announced, ignoredCount);
    }

    /// <summary>
    /// Local check without reference data (show not listed or not checked yet): seasons missing between owned
    /// ones (episode count unknown) and episode numbers missing before the highest owned one of a season. New seasons and
    /// missing last episodes cannot be seen this way.
    /// </summary>
    /// <param name="owned">The user's episode files.</param>
    /// <param name="ignores">The user's ignored seasons and episodes.</param>
    /// <returns>The gaps (<see cref="SeriesGaps.IsLocalOnly"/>).</returns>
    public static SeriesGaps EvaluateLocal(IReadOnlyList<OwnedEpisode> owned, IReadOnlyList<GapIgnore> ignores)
    {
        ArgumentNullException.ThrowIfNull(owned);
        ArgumentNullException.ThrowIfNull(ignores);
        var highest = owned.Where(o => o.Season > 0).GroupBy(o => o.Season).ToDictionary(g => g.Key, g => g.Max(o => o.LastNumber));
        if (highest.Count == 0)
        {
            return SeriesGaps.None with { IsLocalOnly = true };
        }

        var synthetic = highest
            .SelectMany(season => Enumerable.Range(1, season.Value).Select(n => new ReferenceEpisode(season.Key, n, DateOnly.MinValue, null, null)))
            .ToList();
        var gaps = Evaluate(owned, synthetic, ignores, DateOnly.MaxValue);
        var missingSeasons = Enumerable.Range(1, highest.Keys.Max())
            .Where(s => !highest.ContainsKey(s) && !ignores.Any(i => i.Scope == GapIgnoreScope.Season && i.Season == s))
            .Select(s => new SeasonGap(s, 0, null))
            .ToList();
        // The synthetic list has no real air dates or titles.
        return gaps with
        {
            MissingSeasons = missingSeasons,
            MissingEpisodes = [.. gaps.MissingEpisodes.Select(g => g with { AirDate = null, Name = null })],
            ProbablyInDoubleFile = [.. gaps.ProbablyInDoubleFile.Select(g => g with { AirDate = null, Name = null })],
            IsLocalOnly = true,
        };
    }

    private static bool IsInsideDoubleFile(ReferenceEpisode missing, IReadOnlyList<OwnedEpisode> owned, IReadOnlyList<ReferenceEpisode> regular, double? seasonSeconds)
    {
        // The file of the previous episode (a single-episode file ending right before the missing one).
        var previous = owned.FirstOrDefault(o => o.Season == missing.Season && o.LastNumber == missing.Number - 1 && o.FirstNumber == o.LastNumber);
        if (previous?.DurationSeconds is not { } duration)
        {
            return false;
        }

        // TMDB often records the double length on the first part itself (a sitcom's S06E15 45 min in a 22-min season, a crime show's S01E01
        // 79 min), so the shorter of that runtime and the season's typical one is the expected length of one episode.
        var previousRuntime = regular.FirstOrDefault(e => e.Season == missing.Season && e.Number == missing.Number - 1)?.RuntimeMinutes;
        double?[] candidates = [previousRuntime is > 0 ? previousRuntime.Value * 60.0 : null, seasonSeconds is > 0 ? seasonSeconds : null];
        var known = candidates.OfType<double>().ToList();
        return known.Count > 0 && duration >= DoubleLengthFactor * known.Min();
    }

    private static double? ExpectedEpisodeSeconds(int season, IReadOnlyList<OwnedEpisode> owned, IReadOnlyList<ReferenceEpisode> regular)
    {
        var runtimes = regular.Where(e => e.Season == season && e.RuntimeMinutes is > 0).Select(e => e.RuntimeMinutes!.Value * 60.0).ToList();
        if (runtimes.Count > 0)
        {
            return Median(runtimes);
        }

        var durations = owned.Where(o => o.Season == season && o.FirstNumber == o.LastNumber && o.DurationSeconds is > 0)
            .Select(o => o.DurationSeconds!.Value)
            .ToList();
        return durations.Count >= 3 ? Median(durations) : null;
    }

    private static double Median(List<double> values)
    {
        values.Sort();
        var middle = values.Count / 2;
        return values.Count % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2;
    }
}

/// <summary>
/// Decides which tracked shows a click on <em>Check series</em> refreshes (user decision O2): never-checked and
/// running / planned / unknown shows every time, finished shows after <see cref="EndedRecheckAfter"/>. Shows waiting for the
/// user (needs confirmation, not listed) and ignored shows are skipped; "check all" also retries shows the search did not
/// find. Pure.
/// </summary>
public static class ShowRefreshPolicy
{
    /// <summary>How long the data of an ended or cancelled show stays fresh.</summary>
    public static readonly TimeSpan EndedRecheckAfter = TimeSpan.FromDays(180);

    /// <summary>Decides for one show.</summary>
    /// <param name="show">The show.</param>
    /// <param name="link">The show's link to the service, or <see langword="null"/> when it has none yet.</param>
    /// <param name="checkAll">The user asked to check every show again.</param>
    /// <param name="nowUtc">Current time.</param>
    /// <returns><see langword="true"/> when the show should be checked now.</returns>
    public static bool IsDue(TrackedShow show, ShowLink? link, bool checkAll, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(show);
        if (show.IsIgnored)
        {
            return false;
        }

        if (link is null)
        {
            return true;
        }

        return link.State switch
        {
            ShowMatchState.Unchecked => true,
            ShowMatchState.NotFound => checkAll,
            ShowMatchState.NeedsConfirmation or ShowMatchState.NotListed => false,
            _ => checkAll || link.CheckedAtUtc is null || link.Status is ShowStatus.Running or ShowStatus.Planned or ShowStatus.Unknown ||
                 nowUtc - link.CheckedAtUtc.Value >= EndedRecheckAfter,
        };
    }
}
