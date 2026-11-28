using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Kinorascope.Desktop.Resources;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>
/// The question at <em>Start queue</em>: what the run does with the waiting entries without an accepted
/// suggestion, and — while <em>Analyse &amp; suggest</em> runs — whether the queue starts after the analysis or now. Rendered by its data
/// template in <c>SimpleViews.xaml</c> inside the confirmation dialog.
/// </summary>
public sealed partial class StartQueueChoiceModel : ObservableObject
{
    /// <summary>Initializes a new instance of the <see cref="StartQueueChoiceModel"/> class.</summary>
    /// <param name="counts">The waiting entries by suggestion, or <see langword="null"/> when every waiting entry is accepted.</param>
    /// <param name="unaccepted">The user's last choice (pre-selected).</param>
    /// <param name="analysis">The running analysis in one line, or <see langword="null"/> when none runs.</param>
    public StartQueueChoiceModel(StartQueueCounts? counts, UnacceptedEntries unaccepted, string? analysis)
    {
        Summary = counts?.Describe() ?? string.Empty;
        HasUnaccepted = counts is not null;
        Analysis = analysis;
        AcceptWhenReady = unaccepted == UnacceptedEntries.AcceptWhenReady;
        OnlyAccepted = unaccepted == UnacceptedEntries.OnlyAccepted;
        All = unaccepted == UnacceptedEntries.All;
    }

    /// <summary>Gets the waiting entries by suggestion in one line.</summary>
    public string Summary { get; }

    /// <summary>Gets a value indicating whether some waiting entries have no accepted suggestion (the first question is shown).</summary>
    public bool HasUnaccepted { get; }

    /// <summary>Gets the running analysis in one line, or <see langword="null"/>.</summary>
    public string? Analysis { get; }

    /// <summary>Gets a value indicating whether an analysis runs (the second question is shown).</summary>
    public bool HasAnalysis => Analysis is not null;

    /// <summary>Gets or sets a value indicating whether a ready suggestion is accepted by the queue itself.</summary>
    [ObservableProperty]
    public partial bool AcceptWhenReady { get; set; }

    /// <summary>Gets or sets a value indicating whether only the accepted entries are encoded.</summary>
    [ObservableProperty]
    public partial bool OnlyAccepted { get; set; }

    /// <summary>Gets or sets a value indicating whether every waiting entry is encoded with its settings.</summary>
    [ObservableProperty]
    public partial bool All { get; set; }

    /// <summary>Gets or sets a value indicating whether the queue starts after the analysis (one after the other).</summary>
    [ObservableProperty]
    public partial bool AfterAnalysis { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the queue starts now, together with the analysis.</summary>
    [ObservableProperty]
    public partial bool Together { get; set; }

    /// <summary>Gets the chosen way for the entries without an accepted suggestion.</summary>
    public UnacceptedEntries Unaccepted => All ? UnacceptedEntries.All : OnlyAccepted ? UnacceptedEntries.OnlyAccepted : UnacceptedEntries.AcceptWhenReady;
}

/// <summary>The waiting entries of the queue by their suggestion, for the question at <em>Start queue</em>.</summary>
/// <param name="Waiting">All waiting entries (not the one being encoded).</param>
/// <param name="Accepted">Accepted, or with video settings the user changed after the analysis.</param>
/// <param name="InLine">Being analysed or waiting in the analysis line.</param>
/// <param name="Ready">With an open suggestion <em>Accept all</em> would take.</param>
/// <param name="Missed">With an open suggestion that misses the target or does not pay off.</param>
/// <param name="NotAnalysed">Never analysed.</param>
public sealed record StartQueueCounts(int Waiting, int Accepted, int InLine, int Ready, int Missed, int NotAnalysed)
{
    /// <summary>Gets a value indicating whether the choice matters (some waiting entries have no accepted suggestion).</summary>
    public bool HasUnaccepted => InLine + Ready + Missed + NotAnalysed > 0;

    /// <summary>Counts the waiting entries.</summary>
    /// <param name="entries">The waiting entries (not the one being encoded).</param>
    /// <param name="inLine">Whether an entry is in the analysis line.</param>
    /// <returns>The counts.</returns>
    public static StartQueueCounts Of(IReadOnlyCollection<TranscodeEntry> entries, Func<TranscodeEntryId, bool> inLine)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(inLine);
        int accepted = 0, line = 0, ready = 0, missed = 0, none = 0;
        foreach (var entry in entries)
        {
            if (inLine(entry.Id))
            {
                line++;
                continue;
            }

            switch (entry.SuggestionStatus)
            {
                case SuggestionStatus.Accepted or SuggestionStatus.Outdated:
                    accepted++;
                    break;
                case SuggestionStatus.Open when entry.Suggestion is { IsRecommended: true, CanAccept: true }:
                    ready++;
                    break;
                case SuggestionStatus.Open:
                    missed++;
                    break;
                default:
                    none++;
                    break;
            }
        }

        return new StartQueueCounts(entries.Count, accepted, line, ready, missed, none);
    }

    /// <summary>Describes the counts in one line (only the kinds present).</summary>
    /// <returns>The line.</returns>
    public string Describe()
    {
        var culture = CultureInfo.CurrentCulture;
        return string.Format(culture, Strings.Encode_StartSummary, Waiting, Accepted)
            + (InLine > 0 ? string.Format(culture, Strings.Encode_StartInLine, InLine) : string.Empty)
            + (Ready > 0 ? string.Format(culture, Strings.Encode_StartReady, Ready) : string.Empty)
            + (Missed > 0 ? string.Format(culture, Strings.Encode_StartMissed, Missed) : string.Empty)
            + (NotAnalysed > 0 ? string.Format(culture, Strings.Encode_StartNotAnalysed, NotAnalysed) : string.Empty);
    }
}
