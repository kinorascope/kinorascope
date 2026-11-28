using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Health;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Bitrate;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Application.Bitrate;

/// <summary>
/// What ties a graph to a film beyond its own catalogue item (only graphs of films in no library may go): an encode's output belongs to the film it was made from, and a film
/// replaced under another name lives on in the item that took its place (the scan's replacement records). Pure.
/// </summary>
public sealed class BitrateFilmLinks
{
    private const int MaxHops = 16;
    private readonly Dictionary<string, MediaItemId> _encodes;
    private readonly Dictionary<MediaItemId, MediaItemId> _replacedBy;

    /// <summary>Initializes a new instance of the <see cref="BitrateFilmLinks"/> class.</summary>
    /// <param name="encodeOutputs">Each encode's output path with the item it was made from.</param>
    /// <param name="replacedBy">Each replaced item with the item that took its place.</param>
    public BitrateFilmLinks(IEnumerable<KeyValuePair<string, MediaItemId>> encodeOutputs, IEnumerable<KeyValuePair<MediaItemId, MediaItemId>> replacedBy)
    {
        ArgumentNullException.ThrowIfNull(encodeOutputs);
        ArgumentNullException.ThrowIfNull(replacedBy);
        _encodes = new Dictionary<string, MediaItemId>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, item) in encodeOutputs)
        {
            _encodes[path] = item;
        }

        _replacedBy = replacedBy.Where(pair => pair.Key != pair.Value).ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    /// <summary>Gets links that tie nothing (a graph counts only by its own item).</summary>
    public static BitrateFilmLinks None { get; } = new([], []);

    /// <summary>Builds the links from the encodes and the replacement records.</summary>
    /// <param name="encodes">Encode entries (those with an output and an item count).</param>
    /// <param name="replacements">The scans' replacement records (newest first or in any order — the newest wins).</param>
    /// <returns>The links.</returns>
    public static BitrateFilmLinks From(IEnumerable<TranscodeEntry> encodes, IEnumerable<LibraryFileChange> replacements)
    {
        ArgumentNullException.ThrowIfNull(encodes);
        ArgumentNullException.ThrowIfNull(replacements);
        var outputs = encodes.Where(entry => !string.IsNullOrWhiteSpace(entry.OutputPath) && entry.MediaItemId is not null)
            .Select(entry => new KeyValuePair<string, MediaItemId>(entry.OutputPath, entry.MediaItemId!.Value));
        var replaced = replacements.Where(change => change.OldItemId is not null && change.NewItemId is not null && change.OldItemId != change.NewItemId)
            .OrderBy(change => change.DetectedAtUtc)
            .GroupBy(change => change.OldItemId!.Value)
            .Select(group => new KeyValuePair<MediaItemId, MediaItemId>(group.Key, group.Last().NewItemId!.Value));
        return new BitrateFilmLinks(outputs, replaced);
    }

    /// <summary>Returns the item an encode output was made from.</summary>
    /// <param name="path">A file's path.</param>
    /// <returns>The item, or <see langword="null"/> when the path is no encode's output.</returns>
    public MediaItemId? EncodeItem(string path) => _encodes.TryGetValue(path, out var item) ? item : null;

    /// <summary>Returns the present item that holds a film now: the item itself, or the one that replaced it (followed through renames).</summary>
    /// <param name="item">The graph's item.</param>
    /// <param name="present">The items present in the libraries.</param>
    /// <returns>The present item, or <see langword="null"/> when the film is in no library.</returns>
    public MediaItemId? PresentFilm(MediaItemId item, IReadOnlySet<MediaItemId> present)
    {
        ArgumentNullException.ThrowIfNull(present);
        for (var hop = 0; hop < MaxHops; hop++)
        {
            if (present.Contains(item))
            {
                return item;
            }

            if (!_replacedBy.TryGetValue(item, out var next))
            {
                return null;
            }

            item = next;
        }

        return null;
    }
}

/// <summary>Reads the links between graphs and films (encodes and replacement records).</summary>
/// <param name="entries">Encode entries.</param>
/// <param name="history">The scans' replacement records.</param>
public sealed class BitrateFilmLinksReader(ITranscodeEntryRepository entries, ILibraryHistoryRepository history)
{
    /// <summary>Reads.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The links.</returns>
    public async Task<BitrateFilmLinks> ReadAsync(CancellationToken cancellationToken)
    {
        var encodes = await entries.GetFinishedAsync(null, 100_000, cancellationToken).ConfigureAwait(false);
        var changes = await history.GetChangesAsync(cancellationToken).ConfigureAwait(false);
        return BitrateFilmLinks.From(encodes, changes);
    }
}

/// <summary>
/// The graphs of catalogue items the user removes (<i>Remove missing items</i>): a film replaced under another name keeps its graphs — they
/// move to the item that took its place, as its earlier file's; the graphs of a film in no library any more are removed with it.
/// </summary>
/// <param name="files">The catalogue's present files.</param>
/// <param name="profiles">Profiles.</param>
/// <param name="unitOfWork">Unit of work.</param>
/// <param name="logger">Logger.</param>
public sealed class BitrateGraphKeeper(IHealthFileReadModel files, IBitrateProfileRepository profiles, IUnitOfWork unitOfWork, ILogger<BitrateGraphKeeper> logger)
{
    /// <summary>Moves or removes the graphs of removed items.</summary>
    /// <param name="removed">The items removed.</param>
    /// <param name="links">The links read <b>before</b> the items were removed (removing an item empties its replacement records).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The graphs moved and removed.</returns>
    public async Task<(int Moved, int Removed)> HandleRemovedItemsAsync(IReadOnlyCollection<MediaItemId> removed, BitrateFilmLinks links, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(removed);
        ArgumentNullException.ThrowIfNull(links);
        if (removed.Count == 0)
        {
            return (0, 0);
        }

        var present = await files.GetFilesAsync(cancellationToken).ConfigureAwait(false);
        var presentItems = present.Select(file => file.ItemId).ToHashSet();
        var moved = 0;
        var gone = new List<MediaItemId>();
        foreach (var item in removed)
        {
            if (links.PresentFilm(item, presentItems) is not { } now)
            {
                gone.Add(item);
                continue;
            }

            var newFiles = present.Where(file => file.ItemId == now).ToList();
            foreach (var profile in await profiles.GetForItemAsync(item, cancellationToken).ConfigureAwait(false))
            {
                profile.ReassignTo(now, newFiles.Count == 1 ? newFiles[0].FileId : null);
                moved++;
                logger.LogInformation("Kept the bitrate graph of {Title} (measured {At:u}, {Path}): its film was replaced under another name — now the earlier file of {New}",
                    profile.Title, profile.MeasuredAtUtc, profile.Path, newFiles.FirstOrDefault()?.ProgressTitle ?? now.ToString());
            }
        }

        if (moved > 0)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        var removedGraphs = gone.Count == 0 ? 0 : await profiles.RemoveForItemsAsync(gone, cancellationToken).ConfigureAwait(false);
        if (removedGraphs > 0)
        {
            logger.LogInformation("Removed {Graphs} bitrate graph(s) with the confirmed missing items (their films are in no library)", removedGraphs);
        }

        return (moved, removedGraphs);
    }
}

/// <summary>The files of catalogue items still to measure (after <i>Sync libraries</i>).</summary>
/// <param name="files">The catalogue's present files.</param>
/// <param name="profiles">Profiles (to leave out the files measured as they are).</param>
public sealed class GetBitrateTargetsForItemsHandler(IHealthFileReadModel files, IBitrateProfileRepository profiles)
{
    /// <summary>Loads.</summary>
    /// <param name="items">The items, in the order to measure.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Their present files without a graph of the file as it is, item by item in part order.</returns>
    public async Task<IReadOnlyList<BitrateTarget>> HandleAsync(IReadOnlyList<MediaItemId> items, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return [];
        }

        var byItem = (await files.GetFilesAsync(cancellationToken).ConfigureAwait(false)).ToLookup(file => file.ItemId);
        var measured = (await profiles.GetSummariesAsync(cancellationToken).ConfigureAwait(false))
            .Where(s => s.Role == BitrateProfileRole.Current && s.FileId is not null).ToLookup(s => s.FileId!.Value);
        return
        [
            .. items.Distinct().SelectMany(item => byItem[item].OrderBy(file => file.PartNumber))
                .Where(file => !measured[file.FileId].Any(s => BitrateRemovals.MatchesFile(s, file)))
                .Select(BitrateTargets.Of),
        ];
    }
}

/// <summary>
/// After <i>Sync libraries</i>: the new and replaced films and episodes go into the measurement line, one after another in the background — a replaced
/// file's earlier graph becomes the earlier file's, so the comparison is there at once (Settings <c>Bitrate.MeasureAfterSync</c>).
/// </summary>
/// <param name="scopeFactory">Scope factory.</param>
/// <param name="runner">The measurement line.</param>
/// <param name="settings">Settings.</param>
/// <param name="logger">Logger.</param>
public sealed class BitrateAfterSync(IServiceScopeFactory scopeFactory, BitrateMeasureRunner runner, ISettingsStore settings, ILogger<BitrateAfterSync> logger)
{
    /// <summary>Queues the measurements of a sync's new and replaced titles.</summary>
    /// <param name="titles">The titles.</param>
    /// <returns>The files queued.</returns>
    public async Task<int> OnSyncedAsync(IReadOnlyList<MediaItemId> titles)
    {
        ArgumentNullException.ThrowIfNull(titles);
        if (!settings.Current.Bitrate.MeasureAfterSync || titles.Count == 0)
        {
            return 0;
        }

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var targets = await scope.ServiceProvider.GetRequiredService<GetBitrateTargetsForItemsHandler>().HandleAsync(titles, CancellationToken.None).ConfigureAwait(false);
            if (targets.Count > 0)
            {
                runner.Enqueue([.. targets.Select(target => new BitrateJob(new MeasureBitrateCommand(target)))]);
            }

            logger.LogInformation("After the sync: {Files} file(s) of {Titles} new or replaced title(s) queued for their bitrate graphs", targets.Count, titles.Count);
            return targets.Count;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Queueing the bitrate graphs after the sync failed");
            return 0;
        }
    }
}
