using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Kinorascope.Application.Reports;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Infrastructure.Persistence.ReadModels;

/// <summary>Read-only queries for the dashboard and the reports.</summary>
/// <param name="db">The database context.</param>
internal sealed class ReportReadModel(KinorascopeDbContext db) : IReportReadModel
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<QualityFact>> GetQualityFactsAsync(CancellationToken cancellationToken)
    {
        var rows = await db.MediaItems.AsNoTracking()
            .Where(i => i.Presence == ItemPresence.Present)
            .Select(i => new { i.LibraryId, i.Quality })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows
            .Select(r => new QualityFact(r.LibraryId, r.Quality?.FinalScore, r.Quality?.SourceType, r.Quality?.AiScore is not null))
            .ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EpisodeScore>> GetEpisodeScoresAsync(LibraryId? libraryId, CancellationToken cancellationToken)
    {
        var items = db.MediaItems.AsNoTracking()
            .Where(i => i.Presence == ItemPresence.Present && i.Kind == MediaItemKind.Episode && i.Episode != null);
        if (libraryId is { } id)
        {
            items = items.Where(i => i.LibraryId == id);
        }

        var rows = await items
            .Select(i => new { i.Id, i.Episode, i.Quality })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows
            .Select(r => new EpisodeScore(r.Id, r.Episode!.ShowTitle, r.Episode.ShowYear, r.Episode.SeasonNumber ?? 0, r.Quality?.FinalScore))
            .ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AnalysisLocation>> GetSupersededAnalysesAsync(CancellationToken cancellationToken) =>
        await (from analysis in db.QualityAnalyses.AsNoTracking()
               join item in db.MediaItems.AsNoTracking() on analysis.MediaItemId equals item.Id
               where analysis.Status == AnalysisStatus.Superseded
               select new AnalysisLocation(item.LibraryId, item.Id, analysis.Id))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<MissingItemLine>> GetMissingItemsAsync(CancellationToken cancellationToken)
    {
        var missing = await db.MediaItems.AsNoTracking()
            .Where(i => i.Presence == ItemPresence.Missing)
            .Select(i => new
            {
                i.Id,
                i.LibraryId,
                i.Kind,
                i.Title,
                i.Episode,
                i.RelativeFolder,
                i.Quality,
                Verdict = i.UserVerdict != null ? i.UserVerdict.Kind : (UserVerdictKind?)null,
                i.LastSeenAtUtc,
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (missing.Count == 0)
        {
            return [];
        }

        var libraries = await db.Libraries.AsNoTracking().ToDictionaryAsync(l => l.Id, cancellationToken).ConfigureAwait(false);

        // The same title (and episode) present in any library — e.g. the new HD version of a film that left the DivX folder.
        var present = await db.MediaItems.AsNoTracking()
            .Where(i => i.Presence == ItemPresence.Present)
            .Select(i => new
            {
                i.LibraryId,
                i.Kind,
                i.Title.Title,
                i.Title.Year,
                Season = i.Episode != null ? i.Episode.SeasonNumber : null,
                Number = i.Episode != null ? i.Episode.EpisodeNumber : null,
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var presentIn = present
            .GroupBy(p => SameItemKey(p.Kind, p.Title, p.Year, p.Season, p.Number), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().LibraryId, StringComparer.OrdinalIgnoreCase);

        var comparer = StringComparer.CurrentCultureIgnoreCase;
        return missing
            .Select(m =>
            {
                var library = libraries[m.LibraryId];
                var display = m.Kind == MediaItemKind.Episode && m.Episode is { } episode
                    ? $"{m.Title.Title} {episode.Code}{(episode.EpisodeTitle is null ? string.Empty : " - " + episode.EpisodeTitle)}"
                    : m.Title.DisplayTitle;
                var key = SameItemKey(m.Kind, m.Title.Title, m.Title.Year, m.Episode?.SeasonNumber, m.Episode?.EpisodeNumber);
                return new MissingItemLine(m.LibraryId, m.Id, library.Name, display, library.ToAbsolutePath(m.RelativeFolder),
                    m.Quality?.FinalScore, m.Quality?.Tier, m.Verdict, m.LastSeenAtUtc,
                    presentIn.TryGetValue(key, out var where) ? libraries[where].Name : null);
            })
            .OrderBy(l => l.LibraryName, comparer)
            .ThenBy(l => l.DisplayTitle, comparer)
            .ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlySet<QualityAnalysisId>> GetAnalysisIdsAsync(CancellationToken cancellationToken) =>
        (await db.QualityAnalyses.AsNoTracking().Select(a => a.Id).ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();

    /// <inheritdoc />
    public async Task<IReadOnlySet<MediaItemId>> GetExistingItemIdsAsync(IReadOnlyCollection<MediaItemId> itemIds, CancellationToken cancellationToken)
    {
        var ids = itemIds.ToList();
        return (await db.MediaItems.AsNoTracking().Where(i => ids.Contains(i.Id)).Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToHashSet();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AnalysisLocation>> GetMissingItemAnalysesAsync(CancellationToken cancellationToken) =>
        await (from analysis in db.QualityAnalyses.AsNoTracking()
               join item in db.MediaItems.AsNoTracking() on analysis.MediaItemId equals item.Id
               where item.Presence == ItemPresence.Missing
               select new AnalysisLocation(item.LibraryId, item.Id, analysis.Id))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    private static string SameItemKey(MediaItemKind kind, string title, int? year, int? season, int? episode) =>
        string.Create(CultureInfo.InvariantCulture, $"{kind}|{title}|{year}|{season}|{episode}");
}
