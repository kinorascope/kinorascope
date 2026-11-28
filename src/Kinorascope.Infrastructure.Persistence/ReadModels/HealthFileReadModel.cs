using Microsoft.EntityFrameworkCore;
using Kinorascope.Application.Health;
using Kinorascope.Domain.Catalog;

namespace Kinorascope.Infrastructure.Persistence.ReadModels;

/// <summary>
/// The present media files for the health check: one row per file with its item's title and episode numbers, and a film's
/// part with its place among the film's files.
/// </summary>
/// <param name="db">The context.</param>
internal sealed class HealthFileReadModel(KinorascopeDbContext db) : IHealthFileReadModel
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<HealthFile>> GetFilesAsync(CancellationToken cancellationToken, Domain.Common.MediaItemId? item = null)
    {
        var libraries = await db.Libraries.AsNoTracking().ToDictionaryAsync(l => l.Id, cancellationToken).ConfigureAwait(false);
        var query = db.MediaItems.AsNoTracking().Where(i => i.Presence == ItemPresence.Present);
        if (item is { } id)
        {
            query = query.Where(i => i.Id == id);
        }

        var rows = await query
            .Select(i => new
            {
                i.Id,
                i.LibraryId,
                i.Kind,
                i.Title,
                i.Episode,
                i.VideoCodec,
                Files = i.Files.Select(f => new { f.Id, f.RelativePath, f.SizeBytes, f.LastWriteUtc, f.PartNumber }).ToList(),
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return [.. rows.SelectMany(r =>
        {
            var library = libraries[r.LibraryId];
            var episode = r.Kind == MediaItemKind.Episode ? r.Episode : null;
            var title = episode?.ShowTitle ?? r.Title.Title;
            var year = episode is not null ? episode.ShowYear : r.Title.Year;
            var display = episode is { IsRecognised: true } ? $"{episode.ShowTitle} {episode.Code}" : r.Title.DisplayTitle;
            // A film's parts in order (CD1 = 1): the page words "part 2 of 2" itself.
            var parts = r.Files.OrderBy(f => f.PartNumber).ToList();
            return parts.Select((f, index) => new HealthFile(
                f.Id, r.Id, r.LibraryId, library.Name, r.Kind, display,
                title, year,
                episode is { IsRecognised: true } ? episode.SeasonNumber : null,
                episode is { IsRecognised: true } ? episode.EpisodeNumber : null,
                episode is { IsRecognised: true } ? episode.EpisodeNumberEnd : null,
                library.ToAbsolutePath(f.RelativePath), f.RelativePath, f.SizeBytes, f.LastWriteUtc, r.VideoCodec, index + 1, parts.Count));
        })];
    }
}
