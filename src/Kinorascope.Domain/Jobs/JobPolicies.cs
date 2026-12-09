using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Domain.Jobs;

/// <summary>Why an item does or does not go to the AI stage of a job.</summary>
public enum AiSelectionReason
{
    /// <summary>The library sends every item.</summary>
    AllItems = 0,

    /// <summary>The item is a suspect (low technical score, metrics signals or a provisional CAM suspect).</summary>
    Suspect = 1,

    /// <summary>Re-analysis was forced for an item that already has a verdict.</summary>
    Forced = 2,

    /// <summary>The library has the AI turned off.</summary>
    AiOff = 3,

    /// <summary>Suspects-only library and the item looks fine.</summary>
    NotSuspect = 4,

    /// <summary>Already has an AI verdict (of any prompt version: a new rubric never assesses an item again by itself).</summary>
    AlreadyAssessed = 5,

    /// <summary>No captured frames to send.</summary>
    NoFrames = 6,
}

/// <summary>
/// Decides after the capture stage whether an item needs an AI verdict: the library's AI mode,
/// "suspects only" (technical score below 7.0, metrics signals, provisional CAM suspect), already-assessed items and forced
/// re-analysis. A verdict of an older prompt version still counts as assessed: a new rubric applies to new items and to the ones
/// the user sends again — it never re-assesses a whole catalogue on its own. Pure.
/// </summary>
public static class AiSelectionPolicy
{
    /// <summary>Technical score below which an item of a "suspects only" library is sent to the AI.</summary>
    public const double SuspectTechnicalThreshold = 7.0;

    /// <summary>Decides for one item.</summary>
    /// <param name="mode">The library's AI mode.</param>
    /// <param name="technicalScore">The item's technical score.</param>
    /// <param name="analysis">The current analysis (with frames), if any.</param>
    /// <param name="skipAlreadyAssessed">Skip items that already have an AI verdict.</param>
    /// <param name="force">Force a new assessment.</param>
    /// <returns>Whether the AI is needed and why.</returns>
    public static (bool NeedsAi, AiSelectionReason Reason) Decide(
        AiMode mode, QualityScore? technicalScore, QualityAnalysis? analysis, bool skipAlreadyAssessed, bool force)
    {
        if (analysis is null || !analysis.SampledFrames.Any())
        {
            return (false, AiSelectionReason.NoFrames);
        }

        if (mode == AiMode.Off)
        {
            return (false, AiSelectionReason.AiOff);
        }

        // Force re-analysis only overrides "already assessed" — the library's AI mode still decides which items go.
        var assessed = analysis.AiVerdicts.Count > 0;
        if (assessed && skipAlreadyAssessed && !force)
        {
            return (false, AiSelectionReason.AlreadyAssessed);
        }

        var forced = force && assessed;
        if (mode == AiMode.AllItems)
        {
            return (true, forced ? AiSelectionReason.Forced : AiSelectionReason.AllItems);
        }

        var signals = AiPriorityPolicy.Rank(technicalScore, analysis.MetricsEvaluation).Signals;
        var suspect = technicalScore is null || technicalScore.Value.Value < SuspectTechnicalThreshold || signals != SuspicionSignals.None ||
                      analysis.IsCamSuspect;
        return suspect ? (true, forced ? AiSelectionReason.Forced : AiSelectionReason.Suspect) : (false, AiSelectionReason.NotSuspect);
    }
}

/// <summary>One episode as seen by the sampling policy.</summary>
/// <param name="ItemId">The episode item.</param>
/// <param name="Show">Show key (title + year).</param>
/// <param name="Season">Season number (0 when unknown).</param>
/// <param name="ResolutionClass">Resolution class.</param>
/// <param name="Codec">Video codec.</param>
/// <param name="BitrateKbps">Overall bitrate in kbps.</param>
public sealed record EpisodeCandidate(MediaItemId ItemId, string Show, int Season, ResolutionClass? ResolutionClass, string? Codec, long? BitrateKbps);

/// <summary>
/// Series sampling: episodes of one season are mostly the same quality, so only a
/// representative is analysed — by default one episode per <em>encode group</em> (resolution class + codec + bitrate band)
/// per season. The choice is reproducible (stable hash of the item id). Pure.
/// </summary>
public static class SeriesSamplingPolicy
{
    /// <summary>Bitrate bands grow by this factor (±25 % around a band centre ends in the same band).</summary>
    public const double BitrateBandFactor = 1.5;

    /// <summary>Selects the episodes to analyse.</summary>
    /// <param name="episodes">All candidate episodes.</param>
    /// <param name="mode">Sampling mode.</param>
    /// <returns>The selected item ids.</returns>
    public static IReadOnlyList<MediaItemId> Select(IEnumerable<EpisodeCandidate> episodes, SeriesSamplingMode mode)
    {
        ArgumentNullException.ThrowIfNull(episodes);
        var list = episodes.ToList();
        if (mode == SeriesSamplingMode.EveryEpisode)
        {
            return list.Select(e => e.ItemId).ToList();
        }

        return list
            .GroupBy(e => mode == SeriesSamplingMode.OnePerSeason
                ? (e.Show, e.Season, string.Empty)
                : (e.Show, e.Season, EncodeGroup(e)))
            .Select(g => g.OrderBy(e => StableHash(e.ItemId)).First().ItemId)
            .ToList();
    }

    /// <summary>The encode-group key of an episode: resolution class, codec and bitrate band.</summary>
    /// <param name="episode">The episode.</param>
    /// <returns>The key.</returns>
    public static string EncodeGroup(EpisodeCandidate episode)
    {
        ArgumentNullException.ThrowIfNull(episode);
        var band = episode.BitrateKbps is > 0 ? (int)Math.Floor(Math.Log(episode.BitrateKbps.Value) / Math.Log(BitrateBandFactor)) : -1;
        return $"{episode.ResolutionClass}|{episode.Codec}|{band}";
    }

    private static int StableHash(MediaItemId id)
    {
        var bytes = id.Value.ToByteArray();
        unchecked
        {
            var hash = 17;
            foreach (var b in bytes)
            {
                hash = (hash * 31) + b;
            }

            return hash;
        }
    }
}

/// <summary>
/// Queue priority of an item: library priority first, then suspicion
/// (<see cref="AiPriorityPolicy"/>), then the lowest technical score. Higher values are processed first. Pure.
/// </summary>
public static class JobPriorityPolicy
{
    /// <summary>Computes the queue priority.</summary>
    /// <param name="libraryPriority">The library's priority.</param>
    /// <param name="priority">The item's AI priority.</param>
    /// <returns>The integer priority.</returns>
    public static int Compute(LibraryPriority libraryPriority, AiPriority priority)
    {
        ArgumentNullException.ThrowIfNull(priority);
        var suspicion = (int)Math.Round(Math.Clamp(priority.Suspicion, 0, 99) * 100);         // 0 … 9,900
        var technical = 100 - (int)Math.Round(Math.Clamp(priority.TechnicalScore, 0, 10) * 10); // 0 … 100 (low score → high)
        return ((int)libraryPriority * 1_000_000) + (suspicion * 100) + technical;
    }
}
