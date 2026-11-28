using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Analysis.Dataset;
using Kinorascope.Application.Catalog;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>Which items the review walks through.</summary>
public enum ReviewQueueKind
{
    /// <summary>CAM/TS suspects without a user verdict, worst first (default).</summary>
    CamSuspects = 0,

    /// <summary>Bad or unwatchable items (final &lt; 4.0) without a user verdict.</summary>
    LowScores = 1,

    /// <summary>Items marked "to replace".</summary>
    ToReplace = 2,

    /// <summary>Every item with a user verdict (re-check decisions).</summary>
    Decided = 3,
}

/// <summary>
/// The Review page: walks a queue of items with the detail view (large frames, verdict, technical summary)
/// and one-key decisions — C confirmed bad, O confirmed OK, R to replace, I ignore, ←/→ previous/next, F re-roll frames,
/// S second opinion. A decision is stored with the optional note and the next item opens (≈ 100 suspects in 15 minutes,
/// acceptance criterion 4). The decisions form the labelled set exported with the analysis dataset.
/// </summary>
public sealed partial class ReviewViewModel : PageViewModel
{
    private readonly UseCaseRunner _runner;
    private readonly ToastService _toasts;
    private readonly DialogService _dialogs;
    private readonly ILogger<ReviewViewModel> _logger;
    private const double MaxSecondsPerDecision = 120;
    private long _shownAt;
    private double _decisionSeconds;

    /// <summary>Initializes a new instance of the <see cref="ReviewViewModel"/> class.</summary>
    /// <param name="runner">Use-case runner.</param>
    /// <param name="services">Service provider (creates the embedded detail view model).</param>
    /// <param name="toasts">Toasts.</param>
    /// <param name="dialogs">Dialogs.</param>
    /// <param name="logger">Logger.</param>
    public ReviewViewModel(UseCaseRunner runner, IServiceProvider services, ToastService toasts, DialogService dialogs, ILogger<ReviewViewModel> logger)
    {
        _runner = runner;
        _toasts = toasts;
        _dialogs = dialogs;
        _logger = logger;
        Detail = services.GetRequiredService<ItemDetailViewModel>();
        QueueOptions =
        [
            new Option<ReviewQueueKind>(ReviewQueueKind.CamSuspects, Strings.Review_QueueSuspects),
            new Option<ReviewQueueKind>(ReviewQueueKind.LowScores, Strings.Review_QueueLowScores),
            new Option<ReviewQueueKind>(ReviewQueueKind.ToReplace, Strings.Review_QueueToReplace),
            new Option<ReviewQueueKind>(ReviewQueueKind.Decided, Strings.Review_QueueDecided),
        ];
        SelectedQueue = QueueOptions[0];
    }

    /// <summary>Gets the embedded detail of the current item.</summary>
    public ItemDetailViewModel Detail { get; }

    /// <summary>Gets the queue options.</summary>
    public IReadOnlyList<Option<ReviewQueueKind>> QueueOptions { get; }

    /// <summary>Gets the queue.</summary>
    public ObservableCollection<CatalogRow> Queue { get; } = [];

    /// <summary>Gets or sets the selected queue.</summary>
    [ObservableProperty]
    public partial Option<ReviewQueueKind> SelectedQueue { get; set; }

    /// <summary>Gets or sets the index of the current item in the queue.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PositionText), nameof(HasItem), nameof(IsEmpty))]
    public partial int Index { get; set; } = -1;

    /// <summary>Gets or sets the number of decisions in this session.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PositionText))]
    public partial int Decided { get; set; }

    /// <summary>Gets or sets the note stored with the next decision.</summary>
    [ObservableProperty]
    public partial string Note { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the selected frame is shown at 1:1, with scrolling.</summary>
    [ObservableProperty]
    public partial bool IsActualSize { get; set; }

    /// <summary>Gets a value indicating whether an item is shown.</summary>
    public bool HasItem => Index >= 0 && Index < Queue.Count;

    /// <summary>Gets a value indicating whether the queue is empty.</summary>
    public bool IsEmpty => !HasItem;

    /// <summary>Gets the position text ("12 of 78 · 5 decided · 1.2 min/item").</summary>
    public string PositionText
    {
        get
        {
            if (!HasItem)
            {
                return string.Format(CultureInfo.CurrentCulture, Strings.Review_EmptyQueue, Queue.Count);
            }

            var pace = Decided == 0 ? Strings.Common_None : (_decisionSeconds / Decided).ToString("0", CultureInfo.CurrentCulture);
            return string.Format(CultureInfo.CurrentCulture, Strings.Review_Position, Index + 1, Queue.Count, Decided, pace);
        }
    }

    /// <inheritdoc />
    public override Task ActivateAsync() => LoadQueueAsync(); // jobs add suspects while the app runs; keeps the current item

    /// <summary>Gets a value indicating whether the shown detail belongs to the current queue item (decisions only then).</summary>
    private bool IsCurrentLoaded => HasItem && Detail.Detail?.Id == Queue[Index].Id;

    /// <summary>Handles a review key (called by the view).</summary>
    /// <param name="key">The key name (C, O, R, I, F, S, Z, Left, Right, Up, Down).</param>
    /// <param name="isRepeat"><see langword="true"/> for an auto-repeated key press (held key).</param>
    /// <returns><see langword="true"/> when the key was handled.</returns>
    public bool HandleKey(string key, bool isRepeat = false)
    {
        // ← → go through the film's frames, ↑ ↓ through the films.
        switch (key)
        {
            case "Right":
                Detail.StepFrame(+1);
                return true;
            case "Left":
                Detail.StepFrame(-1);
                return true;
            case "Down":
                NextCommand.Execute(null);
                return true;
            case "Up":
                PreviousCommand.Execute(null);
                return true;
            case "Z":
                if (!isRepeat)
                {
                    IsActualSize = !IsActualSize;
                }

                return true;
        }

        // A held key must not decide the following items unseen; one decision at a time.
        if (isRepeat || !IsCurrentLoaded || Detail.IsWorking || Detail.IsBusy || DecideCommand.IsRunning)
        {
            return isRepeat;
        }

        switch (key)
        {
            case "C":
                DecideCommand.Execute(nameof(UserVerdictKind.ConfirmedBad));
                return true;
            case "O":
                DecideCommand.Execute(nameof(UserVerdictKind.ConfirmedOk));
                return true;
            case "R":
                DecideCommand.Execute(nameof(UserVerdictKind.ToReplace));
                return true;
            case "I":
                DecideCommand.Execute(nameof(UserVerdictKind.Ignore));
                return true;
            case "F":
                Detail.ReRollCommand.Execute(null);
                return true;
            case "S":
                if (Detail.Ai.IsAvailable)
                {
                    Detail.SecondOpinionCommand.Execute(null);
                }

                return true;
            default:
                return false;
        }
    }

    partial void OnSelectedQueueChanged(Option<ReviewQueueKind> value) => _ = LoadQueueAsync();

    [RelayCommand]
    private Task RefreshAsync() => LoadQueueAsync();

    [RelayCommand]
    private async Task NextAsync()
    {
        if (Index < Queue.Count - 1)
        {
            await ShowAsync(Index + 1).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task PreviousAsync()
    {
        if (Index > 0)
        {
            await ShowAsync(Index - 1).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task DecideAsync(string kind)
    {
        if (!IsCurrentLoaded || !Enum.TryParse<UserVerdictKind>(kind, out var verdict))
        {
            return;
        }

        var row = Queue[Index];
        var result = await _runner.RunAsync<SetUserVerdictHandler, Result>(h => h.HandleAsync(
            new SetUserVerdictCommand(row.Id, verdict, string.IsNullOrWhiteSpace(Note) ? null : Note.Trim()), CancellationToken.None)).ConfigureAwait(true);
        if (result.IsFailure)
        {
            _toasts.Show(ToastKind.Error, Strings.Review_Title, result.Error!.Message);
            return;
        }

        // Pace = time from showing an item to its decision, capped so that a break does not count (acceptance criterion 4).
        _decisionSeconds += Math.Min(Stopwatch.GetElapsedTime(_shownAt).TotalSeconds, MaxSecondsPerDecision);
        Decided++;
        Note = string.Empty;
        if (Index < Queue.Count - 1)
        {
            await ShowAsync(Index + 1).ConfigureAwait(true);
        }
        else
        {
            await Detail.LoadAsync(row.Id).ConfigureAwait(true);
            _toasts.Show(ToastKind.Success, Strings.Review_Title, string.Format(CultureInfo.CurrentCulture, Strings.Review_Finished, Decided));
        }
    }

    [RelayCommand]
    private async Task ExportLabelsAsync()
    {
        IsBusy = true;
        try
        {
            var report = await _runner.RunAsync<ExportAnalysisDatasetHandler, DatasetExportReport>(h =>
                Task.Run(() => h.HandleAsync(new ExportAnalysisDatasetCommand(null), null, CancellationToken.None))).ConfigureAwait(true);
            _toasts.Show(ToastKind.Success, Strings.Review_ExportLabels, string.Format(CultureInfo.CurrentCulture, Strings.Review_ExportDone, report.Items, report.Folder));
            _dialogs.OpenInExplorer(report.Folder);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exporting the labelled set failed");
            _toasts.Show(ToastKind.Error, Strings.Review_ExportLabels, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoadQueueAsync()
    {
        var currentId = HasItem ? Queue[Index].Id : (MediaItemId?)null;
        IsBusy = true;
        try
        {
            var query = SelectedQueue.Value switch
            {
                ReviewQueueKind.LowScores => new CatalogQuery { MaximumScore = 3.9, WithoutUserVerdict = true },
                ReviewQueueKind.ToReplace => new CatalogQuery { UserVerdict = UserVerdictKind.ToReplace },
                ReviewQueueKind.Decided => new CatalogQuery { AnalysisState = null },
                _ => new CatalogQuery { CamSuspectsOnly = true, WithoutUserVerdict = true },
            };
            var rows = await _runner.RunAsync<QueryCatalogHandler, IReadOnlyList<CatalogRow>>(h => h.HandleAsync(query, CancellationToken.None)).ConfigureAwait(true);
            if (SelectedQueue.Value == ReviewQueueKind.Decided)
            {
                rows = rows.Where(r => r.UserVerdict is not null).ToList();
            }

            // Suspects confirmed by the AI first (worst first), then provisional ones (low technical/metrics score, no AI yet).
            rows = rows.OrderByDescending(r => r.AnalysisState == AnalysisState.Assessed)
                .ThenBy(r => r.FinalScore?.Tenths ?? int.MaxValue)
                .ToList();

            Queue.Clear();
            foreach (var row in rows)
            {
                Queue.Add(row);
            }

            Index = -1;
            if (Queue.Count > 0)
            {
                var keep = currentId is { } id ? Queue.Select((r, i) => (r, i)).FirstOrDefault(p => p.r.Id == id).i : 0;
                await ShowAsync(keep).ConfigureAwait(true);
            }
            else
            {
                OnPropertyChanged(nameof(PositionText));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Loading the review queue failed");
            _toasts.Show(ToastKind.Error, Strings.Review_Title, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ShowAsync(int index)
    {
        Index = index;
        Note = string.Empty;
        await Detail.LoadAsync(Queue[index].Id).ConfigureAwait(true);

        // A failed load keeps the previous item in the detail; then no note is taken over and no decision is accepted.
        Note = IsCurrentLoaded ? Detail.VerdictNote : string.Empty;
        _shownAt = Stopwatch.GetTimestamp();
        OnPropertyChanged(nameof(PositionText));
    }
}
