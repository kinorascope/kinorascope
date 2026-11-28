namespace Kinorascope.Domain.Transcoding;

/// <summary>What a folder or file in the data folder's <c>temp</c> holds.</summary>
public enum TempItemKind
{
    /// <summary><c>temp\encode\{entry}</c>: an encode's finished parts and stage files — the encode continues from them.</summary>
    EncodeParts = 0,

    /// <summary><c>temp\encode\{entry}-verify</c>: the verification's VMAF logs.</summary>
    Verification = 1,

    /// <summary><c>temp\segments\{entry}</c>: the editor's test segments and the probes of <i>Analyse &amp; suggest</i>.</summary>
    TestSegments = 2,

    /// <summary><c>temp\compare\{entry}</c>: the frames of <i>Compare with the original</i> (made again when it opens).</summary>
    CompareFrames = 3,

    /// <summary>Anything else: a frame capture's working folder, a helper-tool download, a leftover.</summary>
    Other = 4,
}

/// <summary>Why a temp item may be removed.</summary>
public enum TempRemovalReason
{
    /// <summary>Its queue entry was removed.</summary>
    EntryGone = 0,

    /// <summary>The film is encoded (with or without warnings).</summary>
    FilmEncoded = 1,

    /// <summary>The encode failed (its test segments are no longer used; its parts stay for another try).</summary>
    EncodeFailed = 2,

    /// <summary>The encode was cancelled.</summary>
    EncodeCancelled = 3,

    /// <summary>Frames of the compare window, made again when it opens.</summary>
    CompareFrames = 4,

    /// <summary>
    /// Not used by the app any more: an unknown item untouched for at least <see cref="TempFilesPolicy.OtherMinimumAge"/>, or the
    /// verification folder of a film that is not being verified.
    /// </summary>
    Leftover = 5,
}

/// <summary>One folder (or file) in <c>temp</c>.</summary>
/// <param name="Path">Full path.</param>
/// <param name="Kind">What it holds.</param>
/// <param name="EntryKey">The queue entry it belongs to (its id), or <see langword="null"/> for <see cref="TempItemKind.Other"/>.</param>
/// <param name="Bytes">Size of every file in it.</param>
/// <param name="LastWriteUtc">The latest write to it or to anything in it.</param>
public sealed record TempItem(string Path, TempItemKind Kind, string? EntryKey, long Bytes, DateTime LastWriteUtc);

/// <summary>A queue entry as the clean-up sees it.</summary>
/// <param name="Title">Film title.</param>
/// <param name="State">Its state.</param>
public sealed record TempEntryState(string Title, TranscodeState State);

/// <summary>A temp item that may be removed, and why.</summary>
/// <param name="Item">The item.</param>
/// <param name="Title">The film it belongs to, or <see langword="null"/>.</param>
/// <param name="Reason">Why it may go.</param>
public sealed record TempRemoval(TempItem Item, string? Title, TempRemovalReason Reason);

/// <summary>
/// Decides what in the data folder's <c>temp</c> may be removed (the test segments of finished films can grow to
/// gigabytes). Nothing still in use goes: the kept parts of an encode that continues (waiting, running, paused or
/// failed — a new try continues from them), the test segments of a waiting film (its editor's tries and a running <i>Analyse &amp;
/// suggest</i>), the verification of the film being encoded, and anything untouched for less than an hour that the app does not
/// know (a frame capture or a download in progress). Pure.
/// </summary>
public static class TempFilesPolicy
{
    /// <summary>Items of no queue entry written to within this time may belong to work in progress and stay.</summary>
    public static readonly TimeSpan OtherMinimumAge = TimeSpan.FromHours(1);

    /// <summary>
    /// Gets the kinds removed when a film is encoded without warnings (Settings → Encode, on by default): the encode removes its
    /// parts and the verification its logs anyway.
    /// </summary>
    public static IReadOnlyList<TempItemKind> AfterCleanEncode { get; } = [TempItemKind.TestSegments, TempItemKind.CompareFrames, TempItemKind.Verification];

    /// <summary>Returns the items that may be removed now, in the order given.</summary>
    /// <param name="items">Everything in <c>temp</c>.</param>
    /// <param name="entries">Every queue entry by its key (the id; compared ignoring case).</param>
    /// <param name="nowUtc">Now.</param>
    /// <returns>The removable items with the film and the reason.</returns>
    public static IReadOnlyList<TempRemoval> Removable(IEnumerable<TempItem> items, IReadOnlyDictionary<string, TempEntryState> entries, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(entries);
        var removable = new List<TempRemoval>();
        foreach (var item in items)
        {
            var entry = item.EntryKey is { } key ? Find(entries, key) : null;
            if (Reason(item, entry, nowUtc) is { } reason)
            {
                removable.Add(new TempRemoval(item, entry?.Title, reason));
            }
        }

        return removable;
    }

    /// <summary>Returns why an item may be removed, or <see langword="null"/> when it is still in use.</summary>
    /// <param name="item">The item.</param>
    /// <param name="entry">Its queue entry, or <see langword="null"/> when there is none (any more).</param>
    /// <param name="nowUtc">Now.</param>
    /// <returns>The reason, or <see langword="null"/>.</returns>
    public static TempRemovalReason? Reason(TempItem item, TempEntryState? entry, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Kind == TempItemKind.Other)
        {
            return nowUtc - item.LastWriteUtc >= OtherMinimumAge ? TempRemovalReason.Leftover : null;
        }

        if (entry is null)
        {
            return TempRemovalReason.EntryGone;
        }

        return item.Kind switch
        {
            TempItemKind.CompareFrames => TempRemovalReason.CompareFrames,
            TempItemKind.EncodeParts => entry.State switch
            {
                TranscodeState.Completed or TranscodeState.CompletedWithWarnings => TempRemovalReason.FilmEncoded,
                TranscodeState.Cancelled => TempRemovalReason.EncodeCancelled,
                _ => null, // waiting, running, paused or failed: the encode continues from its parts
            },
            TempItemKind.Verification => entry.State switch
            {
                TranscodeState.Running or TranscodeState.Paused => null,
                _ => Finished(entry.State) ?? TempRemovalReason.Leftover, // a waiting film's verification was stopped
            },
            _ => Finished(entry.State), // test segments: kept while the film waits, runs or is paused
        };
    }

    private static TempRemovalReason? Finished(TranscodeState state) => state switch
    {
        TranscodeState.Completed or TranscodeState.CompletedWithWarnings => TempRemovalReason.FilmEncoded,
        TranscodeState.Failed => TempRemovalReason.EncodeFailed,
        TranscodeState.Cancelled => TempRemovalReason.EncodeCancelled,
        _ => null,
    };

    private static TempEntryState? Find(IReadOnlyDictionary<string, TempEntryState> entries, string key)
    {
        if (entries.TryGetValue(key, out var exact))
        {
            return exact;
        }

        foreach (var (candidate, state) in entries)
        {
            if (string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase))
            {
                return state;
            }
        }

        return null;
    }
}
