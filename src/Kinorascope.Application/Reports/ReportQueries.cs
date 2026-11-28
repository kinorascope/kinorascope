using Kinorascope.Application.Catalog;
using Kinorascope.Application.Jobs;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Reports;

/// <summary>The quality facts of one present item (dashboard statistics).</summary>
/// <param name="LibraryId">Library.</param>
/// <param name="FinalScore">Final score, if scored.</param>
/// <param name="SourceType">AI source type, if assessed.</param>
/// <param name="IsAssessed">Whether an AI verdict exists.</param>
public sealed record QualityFact(LibraryId LibraryId, QualityScore? FinalScore, SourceType? SourceType, bool IsAssessed);

/// <summary>A catalogue item whose files are no longer on disk — one line of the removal list the user confirms.</summary>
/// <param name="LibraryId">Library.</param>
/// <param name="ItemId">Item.</param>
/// <param name="LibraryName">Library name.</param>
/// <param name="DisplayTitle">Title with year, or show and episode code.</param>
/// <param name="AbsoluteFolder">The folder where the files were.</param>
/// <param name="FinalScore">The last final score, if scored.</param>
/// <param name="Tier">The last tier, if scored.</param>
/// <param name="UserVerdict">The user's decision, if any.</param>
/// <param name="LastSeenAtUtc">When a scan last found the files.</param>
/// <param name="PresentInLibrary">A library where an item with the same title (and episode) is present — e.g. the new HD version.</param>
public sealed record MissingItemLine(
    LibraryId LibraryId,
    MediaItemId ItemId,
    string LibraryName,
    string DisplayTitle,
    string AbsoluteFolder,
    QualityScore? FinalScore,
    QualityTier? Tier,
    UserVerdictKind? UserVerdict,
    DateTime LastSeenAtUtc,
    string? PresentInLibrary);

/// <summary>Read-only queries for the dashboard and the reports.</summary>
public interface IReportReadModel
{
    /// <summary>Returns the quality facts of every present item.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The facts.</returns>
    Task<IReadOnlyList<QualityFact>> GetQualityFactsAsync(CancellationToken cancellationToken);

    /// <summary>Returns the final scores of every present episode.</summary>
    /// <param name="libraryId">Library filter, or <see langword="null"/> for all series libraries.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The episodes.</returns>
    Task<IReadOnlyList<EpisodeScore>> GetEpisodeScoresAsync(LibraryId? libraryId, CancellationToken cancellationToken);

    /// <summary>Returns the superseded analyses (their frames can be purged).</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The analyses.</returns>
    Task<IReadOnlyList<AnalysisLocation>> GetSupersededAnalysesAsync(CancellationToken cancellationToken);

    /// <summary>Returns every analysis of the items whose files are missing.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The analyses.</returns>
    Task<IReadOnlyList<AnalysisLocation>> GetMissingItemAnalysesAsync(CancellationToken cancellationToken);

    /// <summary>Returns the items whose files are missing — the list the user sees before removing them.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Every missing item, ordered by library and title.</returns>
    Task<IReadOnlyList<MissingItemLine>> GetMissingItemsAsync(CancellationToken cancellationToken);

    /// <summary>Returns the ids of all stored analyses.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The ids.</returns>
    Task<IReadOnlySet<QualityAnalysisId>> GetAnalysisIdsAsync(CancellationToken cancellationToken);

    /// <summary>Returns which of the given items still exist.</summary>
    /// <param name="itemIds">The items.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The existing ids.</returns>
    Task<IReadOnlySet<MediaItemId>> GetExistingItemIdsAsync(IReadOnlyCollection<MediaItemId> itemIds, CancellationToken cancellationToken);
}

/// <summary>Score distribution of one library.</summary>
/// <param name="LibraryId">Library.</param>
/// <param name="LibraryName">Library name.</param>
/// <param name="Buckets">Items per score band 0–0.9, 1–1.9, …, 9–10 (ten bands).</param>
/// <param name="Unscored">Items without a final score.</param>
public sealed record ScoreDistribution(LibraryId LibraryId, string LibraryName, IReadOnlyList<int> Buckets, int Unscored)
{
    /// <summary>Gets the number of scored items.</summary>
    public int Scored => Buckets.Sum();
}

/// <summary>Everything the dashboard shows.</summary>
/// <param name="Libraries">Per-library statistics.</param>
/// <param name="Distributions">Score distribution per library.</param>
/// <param name="SourceTypes">AI source types of the assessed items, most frequent first.</param>
/// <param name="ToReplace">Items marked "to replace".</param>
/// <param name="LastJob">The most recent job.</param>
/// <param name="WorstSeasons">The worst analysed series seasons (lowest minimum first).</param>
/// <param name="Items">The present titles (the cards limited to a library, the user's own cards).</param>
public sealed record DashboardStatistics(
    IReadOnlyList<LibrarySummary> Libraries,
    IReadOnlyList<ScoreDistribution> Distributions,
    IReadOnlyList<(SourceType SourceType, int Count)> SourceTypes,
    int ToReplace,
    JobHistoryLine? LastJob,
    IReadOnlyList<SeasonRollup> WorstSeasons,
    IReadOnlyList<CatalogRow>? Items = null);

/// <summary>Loads the dashboard statistics.</summary>
/// <param name="catalog">Catalogue read model.</param>
/// <param name="reports">Report read model.</param>
/// <param name="jobs">Job read model.</param>
public sealed class GetDashboardHandler(ICatalogReadModel catalog, IReportReadModel reports, IJobReadModel jobs)
{
    /// <summary>Number of worst seasons shown.</summary>
    public const int WorstSeasonCount = 8;

    /// <summary>Loads the statistics.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The statistics.</returns>
    public async Task<DashboardStatistics> HandleAsync(CancellationToken cancellationToken)
    {
        var libraries = await catalog.GetLibrarySummariesAsync(cancellationToken).ConfigureAwait(false);
        var facts = await reports.GetQualityFactsAsync(cancellationToken).ConfigureAwait(false);
        var items = await catalog.QueryAsync(new CatalogQuery(), cancellationToken).ConfigureAwait(false);
        var lastJob = (await jobs.GetHistoryAsync(1, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
        var episodes = await reports.GetEpisodeScoresAsync(null, cancellationToken).ConfigureAwait(false);

        var worstSeasons = SeriesRollupPolicy.Compute(episodes)
            .SelectMany(s => s.Seasons)
            .Where(s => s.Minimum is not null)
            .OrderBy(s => s.Minimum!.Value)
            .ThenBy(s => s.Average!.Value)
            .Take(WorstSeasonCount)
            .ToList();
        return new DashboardStatistics(libraries, Distribute(libraries, facts), SourceTypes(facts), items.Count(item => item.UserVerdict == UserVerdictKind.ToReplace), lastJob,
            worstSeasons, items);
    }

    /// <summary>Builds the score distribution per library.</summary>
    /// <param name="libraries">The libraries.</param>
    /// <param name="facts">The quality facts.</param>
    /// <returns>One distribution per library, in library order.</returns>
    public static IReadOnlyList<ScoreDistribution> Distribute(IReadOnlyList<LibrarySummary> libraries, IReadOnlyList<QualityFact> facts)
    {
        ArgumentNullException.ThrowIfNull(libraries);
        ArgumentNullException.ThrowIfNull(facts);
        var byLibrary = facts.ToLookup(f => f.LibraryId);
        return libraries
            .Select(library =>
            {
                var buckets = new int[10];
                var unscored = 0;
                foreach (var fact in byLibrary[library.Id])
                {
                    if (fact.FinalScore is { } score)
                    {
                        buckets[Math.Min(9, score.Tenths / 10)]++;
                    }
                    else
                    {
                        unscored++;
                    }
                }

                return new ScoreDistribution(library.Id, library.Name, buckets, unscored);
            })
            .ToList();
    }

    private static IReadOnlyList<(SourceType, int)> SourceTypes(IReadOnlyList<QualityFact> facts) =>
        facts.Where(f => f.IsAssessed && f.SourceType is not null)
            .GroupBy(f => f.SourceType!.Value)
            .Select(g => (g.Key, g.Count()))
            .OrderByDescending(p => p.Item2)
            .ToList();
}

/// <summary>Loads the series roll-ups of a library.</summary>
/// <param name="reports">Report read model.</param>
public sealed class GetSeriesRollupsHandler(IReportReadModel reports)
{
    /// <summary>Loads the roll-ups.</summary>
    /// <param name="libraryId">Library filter, or <see langword="null"/> for all series libraries.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The roll-ups.</returns>
    public async Task<IReadOnlyList<SeriesRollup>> HandleAsync(LibraryId? libraryId, CancellationToken cancellationToken) =>
        SeriesRollupPolicy.Compute(await reports.GetEpisodeScoresAsync(libraryId, cancellationToken).ConfigureAwait(false));
}
