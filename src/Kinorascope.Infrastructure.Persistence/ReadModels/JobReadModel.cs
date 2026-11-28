using Microsoft.EntityFrameworkCore;
using Kinorascope.Application.Jobs;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Jobs;

namespace Kinorascope.Infrastructure.Persistence.ReadModels;

/// <summary>
/// Read-only job queries for the Analysis page: history lines with entry counts computed in SQL (a DivX job has ≈ 7,000
/// queue entries, so the aggregates are never loaded for a list) and entry lines joined with the item titles.
/// </summary>
/// <param name="db">The database context.</param>
internal sealed class JobReadModel(KinorascopeDbContext db) : IJobReadModel
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<JobHistoryLine>> GetHistoryAsync(int count, CancellationToken cancellationToken) =>
        await db.AnalysisJobs.AsNoTracking()
            .OrderByDescending(j => j.CreatedAtUtc)
            .Take(count)
            .Select(j => new JobHistoryLine(
                j.Id,
                j.Name,
                j.Status,
                j.Stages,
                j.CreatedAtUtc,
                j.FinishedAtUtc,
                j.Entries.Count,
                j.Entries.Count(e => e.State == QueueEntryState.Done),
                j.Entries.Count(e => e.State == QueueEntryState.Failed),
                j.Entries.Count(e => e.State == QueueEntryState.Skipped),
                j.StatusReason))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<JobSnapshot?> GetOpenSnapshotAsync(CancellationToken cancellationToken) =>
        SnapshotAsync(db.AnalysisJobs.Where(j =>
            j.Status == JobStatus.Pending || j.Status == JobStatus.Running || j.Status == JobStatus.Paused || j.Status == JobStatus.PausedByQuota), cancellationToken);

    /// <inheritdoc />
    public Task<JobSnapshot?> GetSnapshotAsync(AnalysisJobId jobId, CancellationToken cancellationToken) =>
        SnapshotAsync(db.AnalysisJobs.Where(j => j.Id == jobId), cancellationToken);

    /// <inheritdoc />
    public Task<JobSnapshot?> GetLatestSnapshotAsync(CancellationToken cancellationToken) =>
        SnapshotAsync(db.AnalysisJobs, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<JobEntryLine>> GetEntriesAsync(
        AnalysisJobId jobId, QueueEntryState state, int count, CancellationToken cancellationToken)
    {
        var entries = await db.AnalysisJobs.AsNoTracking()
            .Where(j => j.Id == jobId)
            .SelectMany(j => j.Entries)
            .Where(e => e.State == state)
            .OrderByDescending(e => e.UpdatedAtUtc)
            .Take(count)
            .Select(e => new { e.MediaItemId, e.State, e.Outcome, e.LastError, e.Attempts, e.UpdatedAtUtc })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (entries.Count == 0)
        {
            return [];
        }

        var ids = entries.Select(e => e.MediaItemId).ToList();
        var titles = await db.MediaItems.AsNoTracking()
            .Where(i => ids.Contains(i.Id))
            .Select(i => new { i.Id, i.Title, i.Episode })
            .ToDictionaryAsync(i => i.Id, i => GetJobOverviewHandler.DisplayName(i.Title, i.Episode), cancellationToken)
            .ConfigureAwait(false);
        return entries
            .Select(e => new JobEntryLine(
                e.MediaItemId, titles.GetValueOrDefault(e.MediaItemId, e.MediaItemId.ToString()), e.State, e.Outcome ?? e.LastError, e.Attempts, e.UpdatedAtUtc))
            .ToList();
    }

    private static async Task<JobSnapshot?> SnapshotAsync(IQueryable<AnalysisJob> jobs, CancellationToken cancellationToken)
    {
        var row = await jobs.AsNoTracking()
            .OrderByDescending(j => j.CreatedAtUtc)
            .Select(j => new
            {
                j.Id,
                j.Name,
                j.Status,
                j.StatusReason,
                j.ResumeAtUtc,
                j.Stages,
                Total = j.Entries.Count,
                Captured = j.Entries.Count(e => (e.CompletedStages & JobStages.Capture) == JobStages.Capture),
                Assessed = j.Entries.Count(e => (e.CompletedStages & JobStages.Ai) == JobStages.Ai),
                Done = j.Entries.Count(e => e.State == QueueEntryState.Done),
                Failed = j.Entries.Count(e => e.State == QueueEntryState.Failed),
                Skipped = j.Entries.Count(e => e.State == QueueEntryState.Skipped),
                InProgress = j.Entries.Count(e => e.State == QueueEntryState.InProgress),
            })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return row is null
            ? null
            : new JobSnapshot(row.Id, row.Name, row.Status, row.StatusReason, row.ResumeAtUtc, row.Stages, row.Total, row.Captured, row.Assessed,
                row.Done, row.Failed, row.Skipped, row.InProgress, false, null, null, null, null);
    }
}
