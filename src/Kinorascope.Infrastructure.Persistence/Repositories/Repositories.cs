using Microsoft.EntityFrameworkCore;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Collection;
using Kinorascope.Application.Jobs;
using Kinorascope.Application.Transcoding;
using Kinorascope.Application.Usage;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Collection;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Jobs;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Domain.Usage;

namespace Kinorascope.Infrastructure.Persistence.Repositories;

/// <summary>EF Core implementation of <see cref="ILibraryRepository"/>.</summary>
/// <param name="db">The context.</param>
internal sealed class LibraryRepository(KinorascopeDbContext db) : ILibraryRepository
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<Library>> GetAllAsync(CancellationToken cancellationToken) =>
        await db.Libraries.OrderBy(l => l.Name).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<Library?> GetAsync(LibraryId id, CancellationToken cancellationToken) =>
        db.Libraries.FirstOrDefaultAsync(l => l.Id == id, cancellationToken);

    /// <inheritdoc />
    public void Add(Library library) => db.Libraries.Add(library);

    /// <inheritdoc />
    public void Remove(Library library) => db.Libraries.Remove(library);
}

/// <summary>EF Core implementation of <see cref="IMediaItemRepository"/>.</summary>
/// <param name="db">The context.</param>
internal sealed class MediaItemRepository(KinorascopeDbContext db) : IMediaItemRepository
{
    /// <inheritdoc />
    public Task<MediaItem?> GetAsync(MediaItemId id, CancellationToken cancellationToken) =>
        db.MediaItems.FirstOrDefaultAsync(i => i.Id == id, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<MediaItem>> GetByLibraryAsync(LibraryId libraryId, CancellationToken cancellationToken) =>
        await db.MediaItems.Where(i => i.LibraryId == libraryId).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public void AddRange(IEnumerable<MediaItem> items) => db.MediaItems.AddRange(items);

    /// <inheritdoc />
    public Task<int> DeleteByLibraryAsync(LibraryId libraryId, CancellationToken cancellationToken) =>
        db.MediaItems.Where(i => i.LibraryId == libraryId).ExecuteDeleteAsync(cancellationToken);

    /// <inheritdoc />
    public Task<int> DeleteMissingAsync(IReadOnlyCollection<MediaItemId> itemIds, CancellationToken cancellationToken)
    {
        var ids = itemIds.ToList();
        return db.MediaItems.Where(i => ids.Contains(i.Id) && i.Presence == ItemPresence.Missing).ExecuteDeleteAsync(cancellationToken);
    }
}

/// <summary>EF Core implementation of <see cref="IQualityAnalysisRepository"/>.</summary>
/// <param name="db">The context.</param>
internal sealed class QualityAnalysisRepository(KinorascopeDbContext db) : IQualityAnalysisRepository
{
    /// <inheritdoc />
    public Task<QualityAnalysis?> GetCurrentAsync(MediaItemId mediaItemId, CancellationToken cancellationToken) =>
        db.QualityAnalyses
            .Where(a => a.MediaItemId == mediaItemId && a.Status != AnalysisStatus.Superseded)
            .OrderByDescending(a => a.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public Task<QualityAnalysis?> GetAsync(QualityAnalysisId id, CancellationToken cancellationToken) =>
        db.QualityAnalyses.FirstOrDefaultAsync(a => a.Id == id, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<QualityAnalysis>> GetHistoryAsync(MediaItemId mediaItemId, CancellationToken cancellationToken) =>
        await db.QualityAnalyses
            .Where(a => a.MediaItemId == mediaItemId)
            .OrderByDescending(a => a.CreatedAtUtc)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<int> CountAsync(MediaItemId mediaItemId, CancellationToken cancellationToken) =>
        db.QualityAnalyses.CountAsync(a => a.MediaItemId == mediaItemId, cancellationToken);

    /// <inheritdoc />
    public void Add(QualityAnalysis analysis) => db.QualityAnalyses.Add(analysis);

    /// <inheritdoc />
    public void Remove(QualityAnalysis analysis) => db.QualityAnalyses.Remove(analysis);
}

/// <summary>EF Core implementation of <see cref="IUsageRepository"/>.</summary>
/// <param name="db">The context.</param>
internal sealed class UsageRepository(KinorascopeDbContext db) : IUsageRepository
{
    /// <inheritdoc />
    public void Add(AiUsageRecord record) => db.AiUsageRecords.Add(record);

    /// <inheritdoc />
    public void Add(QuotaSnapshot snapshot) => db.QuotaSnapshots.Add(snapshot);

    /// <inheritdoc />
    public Task<QuotaSnapshot?> GetLatestSnapshotAsync(CancellationToken cancellationToken) =>
        db.QuotaSnapshots.AsNoTracking().OrderByDescending(s => s.CapturedAtUtc).FirstOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<QuotaSnapshot>> GetSnapshotsSinceAsync(DateTime sinceUtc, CancellationToken cancellationToken) =>
        await db.QuotaSnapshots.AsNoTracking().Where(s => s.CapturedAtUtc >= sinceUtc).OrderBy(s => s.CapturedAtUtc)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<AiUsageRecord>> GetRecordsSinceAsync(DateTime sinceUtc, CancellationToken cancellationToken) =>
        await db.AiUsageRecords.AsNoTracking().Where(r => r.StartedAtUtc >= sinceUtc).OrderBy(r => r.StartedAtUtc)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<UsageTotals> GetTotalsAsync(ServiceId provider, DateTime sinceUtc, CancellationToken cancellationToken)
    {
        // Only the sums travel — a record's trace is never read here (the guard asks before every call).
        var rows = await db.AiUsageRecords.AsNoTracking()
            .Where(r => r.Provider == provider && r.StartedAtUtc >= sinceUtc)
            .Select(r => new
            {
                Cost = r.ListCostUsd ?? 0,
                Tokens = r.Tokens.InputTokens + r.Tokens.CacheReadTokens + r.Tokens.CacheWriteTokens + r.Tokens.OutputTokens,
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new UsageTotals(rows.Sum(r => r.Cost), rows.Sum(r => r.Tokens), rows.Count);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AiUsageRecord>> GetRecentRecordsAsync(int count, CancellationToken cancellationToken) =>
        await db.AiUsageRecords.AsNoTracking().OrderByDescending(r => r.StartedAtUtc).Take(count)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
}

/// <summary>EF Core implementation of <see cref="IAnalysisJobRepository"/>.</summary>
/// <param name="db">The database context.</param>
internal sealed class AnalysisJobRepository(KinorascopeDbContext db) : IAnalysisJobRepository
{
    /// <inheritdoc />
    public void Add(AnalysisJob job) => db.AnalysisJobs.Add(job);

    /// <inheritdoc />
    public Task<AnalysisJob?> GetAsync(AnalysisJobId id, CancellationToken cancellationToken) =>
        db.AnalysisJobs.FirstOrDefaultAsync(j => j.Id == id, cancellationToken);

    /// <inheritdoc />
    public Task<AnalysisJob?> GetOpenAsync(CancellationToken cancellationToken) =>
        db.AnalysisJobs
            .Where(j => j.Status == JobStatus.Pending || j.Status == JobStatus.Running || j.Status == JobStatus.Paused || j.Status == JobStatus.PausedByQuota)
            .OrderByDescending(j => j.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
}

/// <summary>EF Core implementation of <see cref="ITrackedShowRepository"/>.</summary>
/// <param name="db">The context.</param>
internal sealed class TrackedShowRepository(KinorascopeDbContext db) : ITrackedShowRepository
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<TrackedShow>> GetAllAsync(CancellationToken cancellationToken) =>
        await db.TrackedShows.ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public void Add(TrackedShow show) => db.TrackedShows.Add(show);
}

/// <summary>EF Core repository of the re-encoding queue and history.</summary>
/// <param name="db">The context.</param>
internal sealed class TranscodeEntryRepository(KinorascopeDbContext db) : ITranscodeEntryRepository
{
    private static readonly TranscodeState[] OpenStates = [TranscodeState.Queued, TranscodeState.Running, TranscodeState.Paused];

    /// <inheritdoc />
    public Task<TranscodeEntry?> GetAsync(TranscodeEntryId id, CancellationToken cancellationToken) =>
        db.TranscodeEntries.FirstOrDefaultAsync(e => e.Id == id, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<TranscodeEntry>> GetOpenAsync(CancellationToken cancellationToken) =>
        await db.TranscodeEntries.Where(e => OpenStates.Contains(e.State)).OrderBy(e => e.Position).ThenBy(e => e.QueuedAtUtc)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<TranscodeEntry>> GetFinishedAsync(MediaItemId? mediaItemId, int limit, CancellationToken cancellationToken)
    {
        var query = db.TranscodeEntries.Where(e => !OpenStates.Contains(e.State));
        if (mediaItemId is { } itemId)
        {
            query = query.Where(e => e.MediaItemId == itemId);
        }

        return await query.OrderByDescending(e => e.FinishedAtUtc).Take(limit).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int> GetLastPositionAsync(CancellationToken cancellationToken) =>
        await db.TranscodeEntries.Where(e => OpenStates.Contains(e.State)).MaxAsync(e => (int?)e.Position, cancellationToken).ConfigureAwait(false) ?? 0;

    /// <inheritdoc />
    public void Add(TranscodeEntry entry) => db.TranscodeEntries.Add(entry);

    /// <inheritdoc />
    public void Remove(TranscodeEntry entry) => db.TranscodeEntries.Remove(entry);
}

/// <summary>EF Core implementation of <see cref="ITrackedFilmRepository"/>.</summary>
/// <param name="db">The context.</param>
internal sealed class TrackedFilmRepository(KinorascopeDbContext db) : ITrackedFilmRepository
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<TrackedFilm>> GetAllAsync(CancellationToken cancellationToken) =>
        await db.TrackedFilms.ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public void Add(TrackedFilm film) => db.TrackedFilms.Add(film);
}

/// <summary>EF Core implementation of <see cref="IFilmCollectionRepository"/>.</summary>
/// <param name="db">The context.</param>
internal sealed class FilmCollectionRepository(KinorascopeDbContext db) : IFilmCollectionRepository
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<FilmCollection>> GetAllAsync(CancellationToken cancellationToken) =>
        await db.FilmCollections.ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public void Add(FilmCollection collection) => db.FilmCollections.Add(collection);
}

/// <summary>EF Core implementation of <see cref="IDuplicateIgnoreRepository"/>.</summary>
/// <param name="db">The context.</param>
internal sealed class DuplicateIgnoreRepository(KinorascopeDbContext db) : IDuplicateIgnoreRepository
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<DuplicateIgnore>> GetAllAsync(CancellationToken cancellationToken) =>
        await db.DuplicateIgnores.OrderBy(i => i.CreatedAtUtc).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public void Add(DuplicateIgnore ignore) => db.DuplicateIgnores.Add(ignore);

    /// <inheritdoc />
    public void Remove(DuplicateIgnore ignore) => db.DuplicateIgnores.Remove(ignore);
}

/// <summary>EF Core implementation of <see cref="IEncodeExclusionRepository"/>.</summary>
/// <param name="db">The context.</param>
internal sealed class EncodeExclusionRepository(KinorascopeDbContext db) : IEncodeExclusionRepository
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<EncodeExclusion>> GetAllAsync(CancellationToken cancellationToken) =>
        await db.EncodeExclusions.OrderByDescending(e => e.ExcludedAtUtc).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public void Add(EncodeExclusion exclusion) => db.EncodeExclusions.Add(exclusion);

    /// <inheritdoc />
    public void Remove(EncodeExclusion exclusion) => db.EncodeExclusions.Remove(exclusion);
}

/// <summary>EF Core implementation of <see cref="ILibraryHistoryRepository"/>.</summary>
/// <param name="db">The context.</param>
internal sealed class LibraryHistoryRepository(KinorascopeDbContext db) : ILibraryHistoryRepository
{
    /// <inheritdoc />
    public Task<bool> HasSnapshotsAsync(LibraryId libraryId, CancellationToken cancellationToken) =>
        db.LibrarySizeSnapshots.AnyAsync(s => s.LibraryId == libraryId, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<LibrarySizeSnapshot>> GetSnapshotsAsync(CancellationToken cancellationToken) =>
        await db.LibrarySizeSnapshots.AsNoTracking().OrderBy(s => s.TakenAtUtc).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<LibrarySizeSnapshot?> GetLatestSnapshotAsync(LibraryId libraryId, CancellationToken cancellationToken) =>
        db.LibrarySizeSnapshots.AsNoTracking().Where(s => s.LibraryId == libraryId).OrderByDescending(s => s.TakenAtUtc).FirstOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<LibraryFileChange>> GetChangesAsync(CancellationToken cancellationToken) =>
        await db.LibraryFileChanges.AsNoTracking().OrderByDescending(c => c.DetectedAtUtc).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public void Add(LibrarySizeSnapshot snapshot) => db.LibrarySizeSnapshots.Add(snapshot);

    /// <inheritdoc />
    public void Add(LibraryFileChange change) => db.LibraryFileChanges.Add(change);
}

/// <summary>EF Core implementation of <see cref="Application.Health.IFileHealthRepository"/>.</summary>
/// <param name="db">The context.</param>
internal sealed class FileHealthRepository(KinorascopeDbContext db) : Application.Health.IFileHealthRepository
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<Domain.Health.FileHealthRecord>> GetAllAsync(CancellationToken cancellationToken) =>
        await db.FileHealthRecords.ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public void Add(Domain.Health.FileHealthRecord record) => db.FileHealthRecords.Add(record);
}

/// <summary>EF Core implementation of <see cref="Application.Bitrate.IBitrateProfileRepository"/>.</summary>
/// <param name="db">The context.</param>
internal sealed class BitrateProfileRepository(KinorascopeDbContext db) : Application.Bitrate.IBitrateProfileRepository
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<Domain.Bitrate.BitrateProfile>> GetForFilesAsync(IReadOnlyCollection<MediaFileId> files, CancellationToken cancellationToken)
    {
        var ids = files.Select(id => (MediaFileId?)id).ToList();
        return await db.BitrateProfiles.Where(p => ids.Contains(p.FileId)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Domain.Bitrate.BitrateProfile>> GetForItemAsync(MediaItemId item, CancellationToken cancellationToken) =>
        await db.BitrateProfiles.Where(p => p.ItemId == item).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Domain.Bitrate.BitrateProfile>> GetForPathAsync(string path, CancellationToken cancellationToken)
    {
        var lower = path.ToLowerInvariant();
        var candidates = await db.BitrateProfiles.Where(p => p.FileId == null && p.Path.ToLower() == lower).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. candidates.Where(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase))];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Domain.Bitrate.BitrateProfile>> GetAsync(IReadOnlyCollection<BitrateProfileId> ids, CancellationToken cancellationToken)
    {
        var list = ids.ToList();
        return await db.BitrateProfiles.Where(p => list.Contains(p.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Application.Bitrate.BitrateProfileSummary>> GetSummariesAsync(CancellationToken cancellationToken) =>
        await db.BitrateProfiles.AsNoTracking()
            .Select(p => new Application.Bitrate.BitrateProfileSummary(
                p.Id, p.FileId, p.ItemId, p.Path, p.Title, p.Role, p.MeasuredSizeBytes, p.MeasuredLastWriteUtc, p.MeasuredAtUtc, p.Detail, p.StoredBytes,
                p.VideoBytes, p.DurationSeconds, p.HighestKbps, p.WeakestMinuteKbps))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public void Add(Domain.Bitrate.BitrateProfile profile) => db.BitrateProfiles.Add(profile);

    /// <inheritdoc />
    public void Remove(Domain.Bitrate.BitrateProfile profile) => db.BitrateProfiles.Remove(profile);

    /// <inheritdoc />
    public Task<int> RemoveForItemsAsync(IReadOnlyCollection<MediaItemId> items, CancellationToken cancellationToken)
    {
        var ids = items.Select(id => (MediaItemId?)id).ToList();
        return db.BitrateProfiles.Where(p => ids.Contains(p.ItemId)).ExecuteDeleteAsync(cancellationToken);
    }
}
