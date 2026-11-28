namespace Kinorascope.Domain.Transcoding;

/// <summary>
/// What a run of the encode queue does with the waiting entries that have no accepted suggestion. Chosen when the queue is started; the last choice is offered again.
/// </summary>
public enum UnacceptedEntries
{
    /// <summary>
    /// A suggestion is accepted by itself once it is ready — the one <em>Accept all</em> takes (the target within the size limit, or a
    /// clip's video copied) — and the entry is encoded; a suggestion that misses the target and an entry never analysed stay waiting.
    /// </summary>
    AcceptWhenReady = 0,

    /// <summary>Only the accepted entries are encoded; the others stay waiting for the user's <em>Accept</em>.</summary>
    OnlyAccepted = 1,

    /// <summary>Every waiting entry is encoded with the settings it has (how the queue worked in earlier versions).</summary>
    All = 2,
}

/// <summary>What the queue does with one waiting entry now.</summary>
public enum QueueTake
{
    /// <summary>Encode it with its settings.</summary>
    Encode = 0,

    /// <summary>Accept its open suggestion, then encode it.</summary>
    AcceptAndEncode = 1,

    /// <summary>It is in the analysis line: the queue never starts it before its analysis ended, then decides again.</summary>
    WaitForAnalysis = 2,

    /// <summary>Leave it waiting for the user.</summary>
    Skip = 3,
}

/// <summary>
/// Which waiting entries a run of the encode queue takes: an accepted suggestion is encoded; a suggestion
/// measured with other video settings means the user changed them afterwards — their choice, encoded too; an entry in the analysis line is
/// never encoded before its analysis ended (it failed as "its encode started" before); an entry the queue already started once (kept
/// parts, a retry) goes on with its settings. The rest follows <see cref="UnacceptedEntries"/>.
/// </summary>
public static class QueueTakePolicy
{
    /// <summary>Decides what the queue does with an entry now.</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="inAnalysisLine">Whether it is being analysed or waits in the analysis line.</param>
    /// <param name="unaccepted">The user's choice for entries without an accepted suggestion.</param>
    /// <returns>What to do.</returns>
    public static QueueTake Decide(TranscodeEntry entry, bool inAnalysisLine, UnacceptedEntries unaccepted)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.State != TranscodeState.Queued)
        {
            return QueueTake.Skip;
        }

        if (inAnalysisLine)
        {
            return QueueTake.WaitForAnalysis;
        }

        if (entry.SuggestionStatus is SuggestionStatus.Accepted or SuggestionStatus.Outdated || unaccepted == UnacceptedEntries.All || entry.Attempts > 0)
        {
            return QueueTake.Encode;
        }

        return unaccepted == UnacceptedEntries.AcceptWhenReady && entry.SuggestionStatus == SuggestionStatus.Open && entry.Suggestion is { IsRecommended: true, CanAccept: true }
            ? QueueTake.AcceptAndEncode
            : QueueTake.Skip;
    }

    /// <summary>Returns whether the run may still take the entry (now, or after its analysis).</summary>
    /// <param name="take">The decision.</param>
    /// <returns><see langword="true"/> unless it stays waiting.</returns>
    public static bool IsTaken(QueueTake take) => take != QueueTake.Skip;
}
