using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Bitrate;
using Kinorascope.Desktop.Controls;
using Kinorascope.Desktop.Converters;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Catalog;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>Which rows the page <i>Bitrate</i> lists.</summary>
public enum BitrateFilter
{
    /// <summary>Films and episodes with a graph (also outdated or gone).</summary>
    Measured = 0,

    /// <summary>Graphs that no longer match their file.</summary>
    Outdated = 1,

    /// <summary>Films and episodes without a graph.</summary>
    NotMeasured = 2,

    /// <summary>Everything.</summary>
    All = 3,
}

/// <summary>One row of the page <i>Bitrate</i>.</summary>
/// <param name="Row">The overview row.</param>
public sealed class BitrateRow(BitrateOverviewRow Row)
{
    /// <summary>Gets the overview row.</summary>
    public BitrateOverviewRow Row { get; } = Row;

    /// <summary>Gets the title.</summary>
    public string Title => Row.Title;

    /// <summary>Gets the library.</summary>
    public string Library => Row.LibraryName ?? (Row.Target is null ? string.Empty : Strings.Bitrate_OutsideCatalogue);

    /// <summary>Gets the state.</summary>
    public string StateText => DisplayFormat.Enum("BitrateState", Row.State);

    /// <summary>Gets when it was measured.</summary>
    public string MeasuredText => Row.MeasuredAtUtc is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc).ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : string.Empty;

    /// <summary>Gets the average bitrate.</summary>
    public string AverageText => Row.AverageKbps is { } kbps ? BitrateChart.FormatRate(kbps) : string.Empty;

    /// <summary>Gets the highest second (the column <i>Max</i>).</summary>
    public string HighestText => Row.HighestKbps is { } kbps ? BitrateChart.FormatRate(kbps) : string.Empty;

    /// <summary>Gets the weakest minute (the column <i>Min</i>).</summary>
    public string WeakestText => Row.WeakestMinuteKbps is { } kbps ? BitrateChart.FormatRate(kbps) : string.Empty;

    /// <summary>Gets the stored size.</summary>
    public string StoredText => Row.StoredBytes > 0 ? (Row.StoredBytes / 1024.0).ToString("N0", CultureInfo.CurrentCulture) + " KB" : string.Empty;

    /// <summary>Gets a key that identifies the row across reloads.</summary>
    public string Key => Row.ItemId?.ToString() ?? Row.Path.ToUpperInvariant();
}

/// <summary>
/// The page <i>Bitrate</i>: every film and episode with its graph's state, the measurement
/// line, the graphs' storage with <i>Remove unneeded graphs…</i> (the list first), and the graph of the selected row.
/// </summary>
public sealed partial class BitratePageViewModel : PageViewModel
{
    private readonly UseCaseRunner _runner;
    private readonly BitrateMeasureRunner _line;
    private readonly BitrateRemoval _removal;
    private readonly ToastService _toasts;
    private readonly ILogger<BitratePageViewModel> _logger;
    private IReadOnlyList<BitrateRow> _all = [];
    private bool _reloadPending;
    private bool _keepGraph;

    /// <summary>Initializes a new instance of the <see cref="BitratePageViewModel"/> class.</summary>
    /// <param name="runner">Use case runner.</param>
    /// <param name="line">The measurement line.</param>
    /// <param name="graph">The graph panel.</param>
    /// <param name="toasts">Toasts.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="removal">The confirmed removal of outdated graphs.</param>
    public BitratePageViewModel(
        UseCaseRunner runner, BitrateMeasureRunner line, BitrateViewModel graph, BitrateRemoval removal, ToastService toasts, ILogger<BitratePageViewModel> logger)
    {
        _runner = runner;
        _line = line;
        _removal = removal;
        _toasts = toasts;
        _logger = logger;
        Graph = graph;
        Filters =
        [
            new(BitrateFilter.Measured, Strings.Bitrate_FilterMeasured),
            new(BitrateFilter.Outdated, Strings.Bitrate_FilterOutdated),
            new(BitrateFilter.NotMeasured, Strings.Bitrate_FilterNotMeasured),
            new(BitrateFilter.All, Strings.Bitrate_FilterAll),
        ];
        SelectedFilter = Filters[0];
        _line.Changed += (_, _) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(UpdateLine);
        _line.Measured += (_, _) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(async () => await ReloadSoonAsync().ConfigureAwait(true));
    }

    /// <summary>Gets the graph of the selected row.</summary>
    public BitrateViewModel Graph { get; }

    /// <summary>Gets the filters.</summary>
    public IReadOnlyList<Option<BitrateFilter>> Filters { get; }

    /// <summary>Gets the libraries to filter by.</summary>
    public ObservableCollection<Option<string?>> Libraries { get; } = [];

    /// <summary>Gets the rows shown.</summary>
    public ObservableCollection<BitrateRow> Rows { get; } = [];

    /// <summary>Gets or sets the filter.</summary>
    [ObservableProperty]
    public partial Option<BitrateFilter> SelectedFilter { get; set; }

    /// <summary>Gets or sets the library filter.</summary>
    [ObservableProperty]
    public partial Option<string?>? SelectedLibrary { get; set; }

    /// <summary>Gets or sets the search text.</summary>
    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    /// <summary>Gets or sets the selected row.</summary>
    [ObservableProperty]
    public partial BitrateRow? SelectedRow { get; set; }

    /// <summary>Gets the storage summary.</summary>
    [ObservableProperty]
    public partial string SummaryText { get; set; } = string.Empty;

    /// <summary>Gets the measurement line's state.</summary>
    [ObservableProperty]
    public partial string LineText { get; set; } = Strings.Bitrate_LineIdle;

    /// <summary>Gets a value indicating whether the line runs.</summary>
    [ObservableProperty]
    public partial bool IsLineRunning { get; set; }

    /// <summary>Gets the line's share done (0–100).</summary>
    [ObservableProperty]
    public partial double LinePercent { get; set; }

    /// <summary>Gets a value indicating whether a row is selected.</summary>
    public bool HasSelection => SelectedRow is not null;

    /// <inheritdoc />
    public override async Task ActivateAsync()
    {
        Graph.SetActive(true);
        await ReloadAsync().ConfigureAwait(true);
    }

    partial void OnSelectedFilterChanged(Option<BitrateFilter> value) => ApplyFilter();

    partial void OnSelectedLibraryChanged(Option<string?>? value) => ApplyFilter();

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedRowChanged(BitrateRow? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        if (_keepGraph)
        {
            return;
        }

        if (value is null)
        {
            Graph.Clear();
            return;
        }

        _ = value.Row switch
        {
            { Target: { } target } => Graph.LoadTargetAsync(target),
            { ItemId: { } item } => Graph.LoadItemAsync(item, value.Row.Kind == MediaItemKind.Episode),
            _ => Task.CompletedTask,
        };
    }

    [RelayCommand]
    private Task ReloadAsync() => LoadAsync(refreshGraph: true);

    /// <summary>Reloads the list and, when asked, the graph of the row still selected (its file may have changed meanwhile).</summary>
    /// <param name="refreshGraph">Whether the selected row's graph is read again.</param>
    /// <returns>A task.</returns>
    private async Task LoadAsync(bool refreshGraph)
    {
        var before = SelectedRow?.Key;
        await LoadListAsync().ConfigureAwait(true);
        if (refreshGraph && before is not null && SelectedRow?.Key == before)
        {
            await Graph.RefreshAsync().ConfigureAwait(true);
        }
    }

    private async Task LoadListAsync()
    {
        IsBusy = true;
        try
        {
            var overview = await _runner.RunAsync<GetBitrateOverviewHandler, BitrateOverview>(h => Task.Run(() => h.HandleAsync(CancellationToken.None))).ConfigureAwait(true);
            _all = [.. overview.Rows.OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).Select(r => new BitrateRow(r))];
            var storage = overview.Storage;
            SummaryText = string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_Summary, storage.Profiles, Size(storage.StoredBytes), storage.Removable, Size(storage.RemovableBytes));
            var selected = SelectedLibrary?.Value;
            Libraries.Clear();
            Libraries.Add(new Option<string?>(null, Strings.Bitrate_AllLibraries));
            foreach (var name in _all.Select(r => r.Library).Where(n => n.Length > 0).Distinct().OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase))
            {
                Libraries.Add(new Option<string?>(name, name));
            }

            SelectedLibrary = Libraries.FirstOrDefault(l => l.Value == selected) ?? Libraries[0];
            ApplyFilter();
            UpdateLine();
            IsStale = false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Loading the page Bitrate failed");
            _toasts.Show(ToastKind.Error, Strings.Bitrate_Title, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void StopAll() => _line.CancelAll();

    [RelayCommand]
    private async Task RemoveDeletedAsync()
    {
        if (await _removal.ConfirmAndRemoveAsync().ConfigureAwait(true))
        {
            await ReloadAsync().ConfigureAwait(true);
        }
    }

    private static string Size(long bytes) => BitrateSize.Format(bytes);

    private async Task ReloadSoonAsync()
    {
        if (_reloadPending)
        {
            return;
        }

        _reloadPending = true;
        await Task.Delay(800).ConfigureAwait(true);
        _reloadPending = false;
        // The graph reloads itself when its own file was measured (BitrateViewModel.OnMeasured).
        await LoadAsync(refreshGraph: false).ConfigureAwait(true);
    }

    private void ApplyFilter()
    {
        var key = SelectedRow?.Key;
        var filter = SelectedFilter?.Value ?? BitrateFilter.Measured;
        var library = SelectedLibrary?.Value;
        var search = SearchText.Trim();
        var shown = _all.Where(r => filter switch
            {
                BitrateFilter.Measured => r.Row.State != BitrateState.NotMeasured,
                BitrateFilter.Outdated => r.Row.State is BitrateState.Outdated or BitrateState.Missing,
                BitrateFilter.NotMeasured => r.Row.State == BitrateState.NotMeasured,
                _ => true,
            })
            .Where(r => library is null || r.Library == library)
            .Where(r => search.Length == 0 || r.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase) || r.Row.Path.Contains(search, StringComparison.OrdinalIgnoreCase))
            .ToList();
        // Refilling the list makes the grid select nothing for a moment (its SelectedItem binding writes null back) — that must not empty
        // the graph of the row selected again right after (a filter change or a reload emptied it while the row
        // stayed selected).
        var again = key is null ? null : shown.FirstOrDefault(r => r.Key == key);
        _keepGraph = true;
        try
        {
            Rows.Clear();
            foreach (var row in shown)
            {
                Rows.Add(row);
            }

            SelectedRow = again;
        }
        finally
        {
            _keepGraph = false;
        }

        if (again is null && key is not null)
        {
            Graph.Clear();
        }
    }

    private void UpdateLine()
    {
        var snapshot = _line.Snapshot;
        IsLineRunning = snapshot.IsRunning;
        if (snapshot.Current is { } current)
        {
            LinePercent = current.Share * 100;
            LineText = string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_LineRunning, current.Job.Title, current.Share * 100,
                           current.Remaining is { } left ? string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_LineLeft, BitrateChart.FormatTime(left.TotalSeconds, false)) : string.Empty)
                       + (snapshot.Waiting.Count > 0 ? string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_LineWaiting, snapshot.Waiting.Count) : string.Empty);
        }
        else
        {
            LinePercent = 0;
            LineText = snapshot.Failed.Count > 0
                ? string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_LineFailed, snapshot.Failed.Count, snapshot.Failed[^1].Error)
                : Strings.Bitrate_LineIdle;
        }
    }
}

/// <summary>
/// The confirmed removal of graphs that no longer show their files — shared by the page <i>Bitrate</i> and Settings →
/// Storage: the list first, only the listed graphs removed.
/// </summary>
/// <param name="runner">Use case runner.</param>
/// <param name="dialogs">Dialogs.</param>
/// <param name="toasts">Toasts.</param>
/// <param name="logger">Logger.</param>
public sealed class BitrateRemoval(UseCaseRunner runner, DialogService dialogs, ToastService toasts, ILogger<BitrateRemoval> logger)
{
    /// <summary>Lists, asks and removes.</summary>
    /// <returns><see langword="true"/> when graphs were removed.</returns>
    public async Task<bool> ConfirmAndRemoveAsync()
    {
        try
        {
            var removable = await runner.RunAsync<ListRemovableBitrateProfilesHandler, IReadOnlyList<BitrateRemovable>>(h => Task.Run(() => h.HandleAsync(CancellationToken.None))).ConfigureAwait(true);
            if (removable.Count == 0)
            {
                toasts.Show(ToastKind.Info, Strings.Bitrate_RemoveTitle, Strings.Bitrate_RemoveNone);
                return false;
            }

            var model = new RemovalListModel(
                string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_RemoveQuestion, removable.Count, BitrateSize.Format(removable.Sum(r => r.StoredBytes))),
                null,
                [.. removable.Select(r => new RemovalListRow(r.Title,
                    string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_RemoveDetails, DisplayFormat.Enum("BitrateRemovalReason", r.Reason), BitrateSize.Format(r.StoredBytes),
                        DateTime.SpecifyKind(r.MeasuredAtUtc, DateTimeKind.Utc).ToLocalTime().ToString("g", CultureInfo.CurrentCulture)),
                    r.Path, null, null))]);
            if (!await dialogs.ConfirmAsync(Strings.Bitrate_RemoveTitle, model, Strings.Common_Remove, Strings.Common_Cancel).ConfigureAwait(true))
            {
                return false;
            }

            var ids = removable.Select(r => r.Id).ToList();
            var (removed, bytes) = await runner.RunAsync<RemoveBitrateProfilesHandler, (int, long)>(h => Task.Run(() => h.HandleAsync(ids, CancellationToken.None))).ConfigureAwait(true);
            toasts.Show(ToastKind.Success, Strings.Bitrate_RemoveTitle, string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_RemoveDone, removed, BitrateSize.Format(bytes)));
            return removed > 0;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Removing outdated bitrate graphs failed");
            toasts.Show(ToastKind.Error, Strings.Bitrate_RemoveTitle, ex.Message);
            return false;
        }
    }
}

/// <summary>Formats the small sizes of graphs (KB / MB).</summary>
public static class BitrateSize
{
    /// <summary>Formats bytes.</summary>
    /// <param name="bytes">Bytes.</param>
    /// <returns>The text.</returns>
    public static string Format(long bytes) => bytes >= 1L << 20
        ? (bytes / (double)(1L << 20)).ToString("0.0 'MB'", CultureInfo.CurrentCulture)
        : (bytes / 1024.0).ToString("0 'KB'", CultureInfo.CurrentCulture);
}
