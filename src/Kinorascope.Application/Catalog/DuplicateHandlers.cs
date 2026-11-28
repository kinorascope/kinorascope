using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis.Dataset;
using Kinorascope.Application.Reports;
using Kinorascope.Domain.Catalog;

namespace Kinorascope.Application.Catalog;

/// <summary>The duplicates of the catalogue: the open groups and the ones the user keeps as they are.</summary>
/// <param name="Groups">Groups to look at, the most space first.</param>
/// <param name="Kept">Groups hidden by <i>Keep all copies</i> (the same copies still exist).</param>
public sealed record DuplicatesView(IReadOnlyList<DuplicateGroup> Groups, IReadOnlyList<DuplicateGroup> Kept)
{
    /// <summary>Gets the space that could be freed by keeping the best copy of every open group.</summary>
    public long FreeableBytes => Groups.Sum(group => group.FreeableBytes);
}

/// <summary>Finds the duplicates (<see cref="DuplicatePolicy"/>) and separates the groups the user keeps.</summary>
/// <param name="catalog">Catalogue read model.</param>
/// <param name="ignores">Kept groups.</param>
public sealed class GetDuplicatesHandler(ICatalogReadModel catalog, IDuplicateIgnoreRepository ignores)
{
    /// <summary>Finds.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The view.</returns>
    public async Task<DuplicatesView> HandleAsync(CancellationToken cancellationToken)
    {
        var candidates = await catalog.GetDuplicateCandidatesAsync(cancellationToken).ConfigureAwait(false);
        var kept = await ignores.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var groups = DuplicatePolicy.Find(candidates);
        return new DuplicatesView(
            [.. groups.Where(group => !kept.Any(ignore => ignore.Covers(group)))],
            [.. groups.Where(group => kept.Any(ignore => ignore.Covers(group)))]);
    }
}

/// <summary>Keeps a group as it is, or shows it again.</summary>
/// <param name="GroupKey">The group's key.</param>
/// <param name="Keep"><see langword="true"/> to keep all copies, <see langword="false"/> to show the group again.</param>
public sealed record KeepDuplicateGroupCommand(string GroupKey, bool Keep);

/// <summary>
/// <i>Keep all copies</i> / <i>Show again</i>: stores the group's key with its current copies, or removes what is stored for the key.
/// The group is found again (the copies as they are now). Logged — the user's own decision.
/// </summary>
/// <param name="catalog">Catalogue read model.</param>
/// <param name="ignores">Kept groups.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class KeepDuplicateGroupHandler(
    ICatalogReadModel catalog, IDuplicateIgnoreRepository ignores, IUnitOfWork unitOfWork, IClock clock, ILogger<KeepDuplicateGroupHandler> logger)
{
    /// <summary>Applies the user's choice.</summary>
    /// <param name="command">The group and the choice.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when something changed.</returns>
    public async Task<bool> HandleAsync(KeepDuplicateGroupCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var stored = (await ignores.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .Where(ignore => string.Equals(ignore.GroupKey, command.GroupKey, StringComparison.Ordinal)).ToList();
        foreach (var ignore in stored)
        {
            ignores.Remove(ignore);
        }

        DuplicateGroup? group = null;
        if (command.Keep)
        {
            var candidates = await catalog.GetDuplicateCandidatesAsync(cancellationToken).ConfigureAwait(false);
            group = DuplicatePolicy.Find(candidates).FirstOrDefault(found => string.Equals(found.Key, command.GroupKey, StringComparison.Ordinal));
            if (group is not null)
            {
                ignores.Add(DuplicateIgnore.Keep(group, clock.UtcNow));
            }
        }

        if (stored.Count == 0 && group is null)
        {
            return false;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation(command.Keep
                ? "Duplicates: the user keeps all copies of {Group} ({Copies})"
                : "Duplicates: the user shows {Group} again",
            command.GroupKey, group is null ? "-" : string.Join(" | ", group.Copies.Select(copy => $"{copy.Item.LibraryName}: {copy.Item.AbsoluteFolder}")));
        return true;
    }
}

/// <summary>Writes the duplicates as CSV: one line per copy with its group, role and the space it frees.</summary>
/// <param name="duplicates">The duplicates.</param>
/// <param name="writer">Export folder writer.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class ExportDuplicatesHandler(GetDuplicatesHandler duplicates, IExportWriter writer, IClock clock, ILogger<ExportDuplicatesHandler> logger)
{
    /// <summary>File name of the export.</summary>
    public const string FileName = "duplicates.csv";

    /// <summary>Writes the export.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="format">CSV format (the user's list separator by default in the UI).</param>
    /// <returns>The export result.</returns>
    public async Task<ExportResult> HandleAsync(CancellationToken cancellationToken, CsvFormat? format = null)
    {
        format ??= CsvFormat.Invariant;
        var stopwatch = Stopwatch.StartNew();
        var view = await duplicates.HandleAsync(cancellationToken).ConfigureAwait(false);
        var folder = writer.CreateFolder($"duplicates-{clock.UtcNow.ToLocalTime():yyyyMMdd-HHmmss}");
        var rows = 0;
        using (var csv = folder.CreateText(FileName, byteOrderMark: true))
        {
            await csv.WriteLineAsync(Csv.Line(format,
                "group", "match", "kept_by_user", "role", "library", "title", "year", "edition", "season", "episode", "episode_end", "format", "codec",
                "width", "height", "size_bytes", "final", "tier", "user_verdict", "folder", "files")).ConfigureAwait(false);
            foreach (var (group, kept) in view.Groups.Select(group => (group, false)).Concat(view.Kept.Select(group => (group, true))))
            {
                foreach (var copy in group.Copies)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var item = copy.Item;
                    await csv.WriteLineAsync(Csv.Line(format,
                        group.Key, group.Match, kept, copy.Role, item.LibraryName, item.Title, item.Year, item.Edition, item.Season, item.Episode, item.EpisodeEnd,
                        item.FormatLabel, item.VideoCodec, item.Width, item.Height, item.SizeBytes, item.FinalScore?.Value, item.Tier, item.Verdict,
                        item.AbsoluteFolder, string.Join(" | ", item.Files))).ConfigureAwait(false);
                    rows++;
                }
            }
        }

        logger.LogInformation("Exported {Rows} duplicate copies ({Groups} groups, {Kept} kept) to {Folder}", rows, view.Groups.Count, view.Kept.Count, folder.AbsolutePath);
        return new ExportResult(folder.AbsolutePath, Path.Combine(folder.AbsolutePath, FileName), rows, stopwatch.Elapsed);
    }
}
