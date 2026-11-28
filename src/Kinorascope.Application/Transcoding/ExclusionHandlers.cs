using System.Globalization;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Catalog;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Application.Transcoding;

/// <summary>Leave waiting films of the encode queue out of encoding.</summary>
/// <param name="Ids">The entries.</param>
public sealed record ExcludeEntriesCommand(IReadOnlyList<TranscodeEntryId> Ids);

/// <summary>
/// Leaves waiting catalogue films out of encoding: each leaves the queue (with the parts kept from an interrupted attempt, like a removal)
/// and is kept as excluded with what its analysis found — it is no longer listed among the candidates. A file outside the catalogue (never a
/// candidate) and a running or finished entry are not touched. An earlier exclusion of the same file is replaced.
/// </summary>
/// <param name="entries">Queue repository.</param>
/// <param name="exclusions">Exclusions.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="transcoder">Encoder (kept parts).</param>
/// <param name="dataFolder">Data folder.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class ExcludeEntriesHandler(
    ITranscodeEntryRepository entries,
    IEncodeExclusionRepository exclusions,
    IUnitOfWork unitOfWork,
    ITranscoder transcoder,
    IDataFolder dataFolder,
    IClock clock,
    ILogger<ExcludeEntriesHandler> logger)
{
    /// <summary>Excludes the entries.</summary>
    /// <param name="command">The entries.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of films excluded.</returns>
    public async Task<int> HandleAsync(ExcludeEntriesCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var existing = await exclusions.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var excluded = 0;
        foreach (var id in command.Ids.Distinct())
        {
            if (await entries.GetAsync(id, cancellationToken).ConfigureAwait(false) is not { State: TranscodeState.Queued, MediaItemId: not null } entry)
            {
                continue;
            }

            foreach (var earlier in existing.Where(exclusion => exclusion.AppliesTo(entry.SourcePath, entry.SourceSizeBytes)))
            {
                exclusions.Remove(earlier);
            }

            var exclusion = EncodeExclusion.Of(entry, clock.UtcNow);
            exclusions.Add(exclusion);
            entries.Remove(entry);
            transcoder.DiscardProgress(TranscodeTargetsFactory.WorkFolder(dataFolder, entry.Id.ToString()));
            logger.LogInformation("Excluded {Title} ({Source}) from encoding — {Reason}", entry.Title, entry.SourcePath, ExclusionLog.Describe(exclusion));
            excluded++;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return excluded;
    }
}

/// <summary>A catalogue file the user leaves out of encoding.</summary>
/// <param name="ItemId">The catalogue item.</param>
/// <param name="Title">The title shown.</param>
/// <param name="Path">The file's path.</param>
/// <param name="SizeBytes">The file's size.</param>
public sealed record ExcludedFile(MediaItemId ItemId, string Title, string Path, long SizeBytes);

/// <summary>Leave catalogue files out of encoding (ticked among the candidates).</summary>
/// <param name="Files">The files.</param>
public sealed record ExcludeFilesCommand(IReadOnlyList<ExcludedFile> Files);

/// <summary>
/// Leaves catalogue files out of encoding by the user's choice (ticked among the candidates). A file waiting in the encode queue leaves it, with
/// what its analysis found (as <see cref="ExcludeEntriesHandler"/>); a file being encoded is not touched; a file already excluded stays as it is.
/// </summary>
/// <param name="exclusions">Exclusions.</param>
/// <param name="entries">Queue repository.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="transcoder">Encoder (kept parts).</param>
/// <param name="dataFolder">Data folder.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class ExcludeFilesHandler(
    IEncodeExclusionRepository exclusions,
    ITranscodeEntryRepository entries,
    IUnitOfWork unitOfWork,
    ITranscoder transcoder,
    IDataFolder dataFolder,
    IClock clock,
    ILogger<ExcludeFilesHandler> logger)
{
    /// <summary>Excludes the files.</summary>
    /// <param name="command">The files.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of files excluded now.</returns>
    public async Task<int> HandleAsync(ExcludeFilesCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var existing = (await exclusions.GetAllAsync(cancellationToken).ConfigureAwait(false)).ToList();
        var open = await entries.GetOpenAsync(cancellationToken).ConfigureAwait(false);
        var excluded = 0;
        foreach (var file in command.Files.DistinctBy(file => file.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (existing.Any(exclusion => exclusion.AppliesTo(file.Path, file.SizeBytes)))
            {
                continue;
            }

            var queued = open.Where(entry => string.Equals(entry.SourcePath, file.Path, StringComparison.OrdinalIgnoreCase)).ToList();
            if (queued.Any(entry => entry.State != TranscodeState.Queued))
            {
                logger.LogInformation("{Title} ({Source}) is being encoded — not excluded", file.Title, file.Path);
                continue;
            }

            var exclusion = queued.FirstOrDefault() is { } waiting
                ? EncodeExclusion.Of(waiting, clock.UtcNow)
                : EncodeExclusion.ByUser(file.ItemId, file.Title, file.Path, file.SizeBytes, clock.UtcNow);
            foreach (var entry in queued)
            {
                entries.Remove(entry);
                transcoder.DiscardProgress(TranscodeTargetsFactory.WorkFolder(dataFolder, entry.Id.ToString()));
            }

            exclusions.Add(exclusion);
            existing.Add(exclusion);
            logger.LogInformation("Excluded {Title} ({Source}) from encoding{Queue} — {Reason}", exclusion.Title, exclusion.Path,
                queued.Count > 0 ? " (it left the encode queue)" : string.Empty, ExclusionLog.Describe(exclusion));
            excluded++;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return excluded;
    }
}

/// <summary>Take excluded films back among the candidates.</summary>
/// <param name="Ids">The exclusions.</param>
public sealed record ReturnToCandidatesCommand(IReadOnlyList<EncodeExclusionId> Ids);

/// <summary>Takes excluded films back among the candidates (the user's action): only the exclusions are removed — nothing else changes.</summary>
/// <param name="exclusions">Exclusions.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="logger">Logger.</param>
public sealed class ReturnToCandidatesHandler(IEncodeExclusionRepository exclusions, IUnitOfWork unitOfWork, ILogger<ReturnToCandidatesHandler> logger)
{
    /// <summary>Removes the exclusions.</summary>
    /// <param name="command">The exclusions.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of films returned.</returns>
    public async Task<int> HandleAsync(ReturnToCandidatesCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var ids = command.Ids.ToHashSet();
        var returned = 0;
        foreach (var exclusion in (await exclusions.GetAllAsync(cancellationToken).ConfigureAwait(false)).Where(exclusion => ids.Contains(exclusion.Id)))
        {
            exclusions.Remove(exclusion);
            logger.LogInformation("Returned {Title} ({Source}) to the encode candidates (excluded {Excluded:yyyy-MM-dd} — {Reason})", exclusion.Title, exclusion.Path,
                exclusion.ExcludedAtUtc, ExclusionLog.Describe(exclusion));
            returned++;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return returned;
    }
}

/// <summary>An excluded film as the list shows it.</summary>
/// <param name="Exclusion">The exclusion.</param>
/// <param name="StillApplies">
/// Whether the catalogue still has exactly that file; otherwise another release took its place (a candidate again) or the film is gone.
/// </param>
/// <param name="FormatLabel">The file's video badge (e.g. <c>1080p</c>), when the catalogue still has it.</param>
public sealed record ExcludedFilm(EncodeExclusion Exclusion, bool StillApplies, string? FormatLabel);

/// <summary>Lists the films left out of encoding, the newest first, each with whether it still holds for the file in the catalogue.</summary>
/// <param name="exclusions">Exclusions.</param>
/// <param name="libraries">Libraries.</param>
/// <param name="items">Items.</param>
public sealed class GetEncodeExclusionsHandler(IEncodeExclusionRepository exclusions, ILibraryRepository libraries, IMediaItemRepository items)
{
    /// <summary>Lists the excluded films.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The films.</returns>
    public async Task<IReadOnlyList<ExcludedFilm>> HandleAsync(CancellationToken cancellationToken)
    {
        var all = await exclusions.GetAllAsync(cancellationToken).ConfigureAwait(false);
        if (all.Count == 0)
        {
            return [];
        }

        var byLibrary = (await libraries.GetAllAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(library => library.Id);
        var result = new List<ExcludedFilm>(all.Count);
        foreach (var exclusion in all)
        {
            var item = exclusion.MediaItemId is { } id ? await items.GetAsync(id, cancellationToken).ConfigureAwait(false) : null;
            var file = item is { Presence: ItemPresence.Present } && byLibrary.TryGetValue(item.LibraryId, out var library)
                ? item.Files.FirstOrDefault(f => exclusion.AppliesTo(library.ToAbsolutePath(f.RelativePath), f.SizeBytes))
                : null;
            result.Add(new ExcludedFilm(exclusion, file is not null, file?.TechnicalProfile?.FormatLabel));
        }

        return result;
    }
}

/// <summary>An exclusion in a few words for the log.</summary>
internal static class ExclusionLog
{
    /// <summary>Describes why a film is excluded and what its analysis found.</summary>
    /// <param name="exclusion">The exclusion.</param>
    /// <returns>The text.</returns>
    public static string Describe(EncodeExclusion exclusion)
    {
        var reason = exclusion.Reason == ExclusionReason.DoesNotPayOff ? "does not pay off" : "the user's choice";
        return exclusion.Finding is { } finding
            ? string.Create(CultureInfo.InvariantCulture,
                $"{reason}: {QualityPolicy.EncoderName(finding.Encoder)} CRF {finding.Crf:0.#} → VMAF {finding.Vmaf:0.0} (target {finding.VmafTarget:0.#}), {finding.ExpectedBytes / 1e9:0.00} GB ({finding.ChangePercent:+0;-0} %, at least {finding.MinimumSavingPercent:0} % smaller asked for)")
            : $"{reason}, not analysed";
    }
}
