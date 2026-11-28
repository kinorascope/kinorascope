using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Kinorascope.Application.Analysis.Dataset;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Common;

namespace Kinorascope.Infrastructure.Persistence.ReadModels;

/// <summary>
/// Reads the recorded analysis data per item for the dataset export: items with files, their current analysis
/// (the one referenced by the item's quality summary) with frames and verdicts, and all AI calls of the item — read-only,
/// in pages, so a 7,000-item library never sits in memory at once.
/// </summary>
/// <param name="db">The database context.</param>
internal sealed class AnalysisDatasetSource(KinorascopeDbContext db) : IAnalysisDatasetSource
{
    private const int PageSize = 200;

    /// <inheritdoc />
    public async IAsyncEnumerable<DatasetSourceItem> ReadAsync(LibraryId libraryId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var library = await db.Libraries.AsNoTracking().FirstAsync(l => l.Id == libraryId, cancellationToken).ConfigureAwait(false);
        var itemIds = await db.MediaItems.AsNoTracking()
            .Where(i => i.LibraryId == libraryId)
            .OrderBy(i => i.Title.Title).ThenBy(i => i.ItemKey)
            .Select(i => i.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        foreach (var page in itemIds.Chunk(PageSize))
        {
            var pageIds = page.ToList();
            var items = await db.MediaItems.AsNoTracking()
                .Where(i => pageIds.Contains(i.Id))
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            // Every analysis of the page's items (current, superseded re-rolls, failed captures) - the history is part of the record.
            var analyses = (await db.QualityAnalyses.AsNoTracking()
                    .Where(a => pageIds.Contains(a.MediaItemId))
                    .ToListAsync(cancellationToken).ConfigureAwait(false))
                .GroupBy(a => a.MediaItemId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<QualityAnalysis>)g.OrderByDescending(a => a.CreatedAtUtc).ToList());

            var nullableIds = pageIds.Select(id => (MediaItemId?)id).ToList();
            var calls = (await db.AiUsageRecords.AsNoTracking()
                    .Where(r => nullableIds.Contains(r.MediaItemId))
                    .ToListAsync(cancellationToken).ConfigureAwait(false))
                .GroupBy(r => r.MediaItemId!.Value)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<Domain.Usage.AiUsageRecord>)g.OrderBy(r => r.StartedAtUtc).ToList());

            var byId = items.ToDictionary(i => i.Id);
            foreach (var id in pageIds)
            {
                if (!byId.TryGetValue(id, out var item))
                {
                    continue;
                }

                var history = analyses.TryGetValue(id, out var itemAnalyses) ? itemAnalyses : [];
                var current = item.Quality is { } summary ? history.FirstOrDefault(a => a.Id == summary.AnalysisId) : null;
                yield return new DatasetSourceItem(
                    item,
                    library.Name,
                    library.Kind,
                    current,
                    history,
                    calls.TryGetValue(id, out var itemCalls) ? itemCalls : []);
            }
        }
    }
}
