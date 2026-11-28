using Microsoft.EntityFrameworkCore;
using Kinorascope.Application.Collection;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Collection;

namespace Kinorascope.Infrastructure.Persistence.ReadModels;

/// <summary>The present, recognised episode files of the series libraries, grouped by show. Read-only.</summary>
/// <param name="db">The context.</param>
internal sealed class OwnedEpisodeReadModel(KinorascopeDbContext db) : IOwnedEpisodeReadModel
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<OwnedShow>> GetOwnedShowsAsync(CancellationToken cancellationToken)
    {
        var libraries = await db.Libraries.AsNoTracking()
            .Where(l => l.Kind == LibraryKind.Series)
            .ToDictionaryAsync(l => l.Id, l => l.Name, cancellationToken).ConfigureAwait(false);
        var ids = libraries.Keys.ToList();
        var rows = await db.MediaItems.AsNoTracking()
            .Where(i => ids.Contains(i.LibraryId) && i.Presence == ItemPresence.Present && i.Kind == MediaItemKind.Episode &&
                        i.Episode != null && i.Episode.IsRecognised && i.Episode.SeasonNumber != null && i.Episode.EpisodeNumber != null)
            .Select(i => new
            {
                i.LibraryId,
                i.Episode!.ShowTitle,
                i.Episode.ShowYear,
                Season = i.Episode.SeasonNumber!.Value,
                First = i.Episode.EpisodeNumber!.Value,
                Last = i.Episode.EpisodeNumberEnd,
                i.Episode.EpisodeTitle,
                i.DurationSeconds,
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return rows
            .GroupBy(r => (r.LibraryId, Title: r.ShowTitle.ToUpperInvariant(), r.ShowYear))
            .Select(g =>
            {
                var first = g.First();
                return new OwnedShow(
                    new ShowKey(first.LibraryId, first.ShowTitle, first.ShowYear),
                    libraries[first.LibraryId],
                    g.Select(r => new OwnedEpisode(r.Season, r.First, Math.Max(r.First, r.Last ?? r.First), r.DurationSeconds, r.EpisodeTitle)).ToList());
            })
            .ToList();
    }
}
