using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Application.Transcoding;

/// <summary>What is in the data folder's <c>temp</c> and what of it may go (Settings → Storage).</summary>
/// <param name="TotalBytes">Size of everything in <c>temp</c>.</param>
/// <param name="Removable">The items that may be removed now, with their film and reason.</param>
public sealed record TempFilesView(long TotalBytes, IReadOnlyList<TempRemoval> Removable)
{
    /// <summary>Gets the size of the removable items.</summary>
    public long RemovableBytes => Removable.Sum(removal => removal.Item.Bytes);
}

/// <summary>Removes the temp items the user confirmed.</summary>
/// <param name="Paths">Exactly the paths of the list the user saw.</param>
public sealed record CleanTempFilesCommand(IReadOnlyCollection<string> Paths);

/// <summary>What a clean-up removed.</summary>
/// <param name="Items">Items removed.</param>
/// <param name="BytesFreed">Bytes freed.</param>
public sealed record TempCleanReport(int Items, long BytesFreed);

/// <summary>Lists <c>temp</c> and what of it may be removed (<see cref="TempFilesPolicy"/>).</summary>
/// <param name="store">The temp folder.</param>
/// <param name="entries">Queue entries and history.</param>
/// <param name="clock">Clock.</param>
public sealed class ListTempFilesHandler(ITempFileStore store, ITranscodeEntryRepository entries, IClock clock)
{
    /// <summary>Lists.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The view.</returns>
    public async Task<TempFilesView> HandleAsync(CancellationToken cancellationToken)
    {
        var items = store.List();
        var states = await TempEntries.LoadAsync(entries, cancellationToken).ConfigureAwait(false);
        return new TempFilesView(items.Sum(item => item.Bytes), TempFilesPolicy.Removable(items, states, clock.UtcNow));
    }
}

/// <summary>
/// Removes the temp items the user confirmed: only those of the list he saw that may still go now — a film queued
/// again or an encode that started since the list was loaded keeps its files.
/// </summary>
/// <param name="store">The temp folder.</param>
/// <param name="entries">Queue entries and history.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class CleanTempFilesHandler(ITempFileStore store, ITranscodeEntryRepository entries, IClock clock, ILogger<CleanTempFilesHandler> logger)
{
    /// <summary>Removes.</summary>
    /// <param name="command">The confirmed list.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What was removed.</returns>
    public async Task<TempCleanReport> HandleAsync(CleanTempFilesCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var confirmed = new HashSet<string>(command.Paths, StringComparer.OrdinalIgnoreCase);
        var states = await TempEntries.LoadAsync(entries, cancellationToken).ConfigureAwait(false);
        var removed = 0;
        var freed = 0L;
        foreach (var removal in TempFilesPolicy.Removable(store.List(), states, clock.UtcNow).Where(removal => confirmed.Contains(removal.Item.Path)))
        {
            try
            {
                freed += store.Remove(removal.Item);
                removed++;
                logger.LogInformation("Removed {Path} ({Kind}, {Title}, {Reason}, {Megabytes:0.0} MB)", removal.Item.Path, removal.Item.Kind, removal.Title ?? "-", removal.Reason,
                    removal.Item.Bytes / 1e6);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "The temporary item {Path} could not be removed", removal.Item.Path);
            }
        }

        logger.LogInformation("Temporary files cleaned by the user (Settings → Storage): {Items} of {Confirmed} confirmed item(s), {Gigabytes:0.00} GB freed",
            removed, confirmed.Count, freed / 1e9);
        return new TempCleanReport(removed, freed);
    }
}

/// <summary>The queue entries as the temp clean-up sees them, by their key.</summary>
internal static class TempEntries
{
    /// <summary>Loads every open and finished entry.</summary>
    /// <param name="entries">The repository.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Title and state by entry key.</returns>
    public static async Task<IReadOnlyDictionary<string, TempEntryState>> LoadAsync(ITranscodeEntryRepository entries, CancellationToken cancellationToken)
    {
        var open = await entries.GetOpenAsync(cancellationToken).ConfigureAwait(false);
        var finished = await entries.GetFinishedAsync(null, int.MaxValue, cancellationToken).ConfigureAwait(false);
        var states = new Dictionary<string, TempEntryState>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in open.Concat(finished))
        {
            states[entry.Id.ToString()] = new TempEntryState(entry.Title, entry.State);
        }

        return states;
    }
}
