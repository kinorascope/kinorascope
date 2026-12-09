using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Analysis.Dataset;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Reports;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Desktop.Converters;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>The catalogue grid: filters, presets, selection actions and batch progress.</summary>
public sealed partial class CatalogViewModel : PageViewModel
{
    private readonly UseCaseRunner _runner;
    private readonly Navigator _navigator;
    private readonly DialogService _dialogs;
    private readonly ToastService _toasts;
    private readonly ActivityBoard _activities;
    private readonly AiCapability _ai;
    private readonly ILogger<CatalogViewModel> _logger;
    private readonly DispatcherTimer _searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private CancellationTokenSource? _batchCancellation;
    private bool _suppressRefresh;
    private bool _loadedOnce;

    /// <summary>Initializes a new instance of the <see cref="CatalogViewModel"/> class.</summary>
    /// <param name="runner">Use-case runner.</param>
    /// <param name="navigator">Navigator.</param>
    /// <param name="dialogs">Dialogs and shell integration.</param>
    /// <param name="toasts">Toasts.</param>
    /// <param name="activities">What runs now (the notification-area panel).</param>
    /// <param name="ai">AI availability.</param>
    /// <param name="logger">Logger.</param>
    public CatalogViewModel(UseCaseRunner runner, Navigator navigator, DialogService dialogs, ToastService toasts, ActivityBoard activities, AiCapability ai, ILogger<CatalogViewModel> logger)
    {
        _runner = runner;
        _navigator = navigator;
        _dialogs = dialogs;
        _toasts = toasts;
        _activities = activities;
        _ai = ai;
        _logger = logger;
        _searchDebounce.Tick += async (_, _) =>
        {
            _searchDebounce.Stop();
            await RefreshAsync().ConfigureAwait(true);
        };

        TierOptions = WithAny(Enum.GetValues<QualityTier>().Select(t => new Option<QualityTier?>(t, DisplayFormat.Enum("Tier", t))));
        SourceOptions = WithAny(Enum.GetValues<SourceType>().Select(s => new Option<SourceType?>(s, DisplayFormat.Enum("Source", s))));
        ResolutionOptions = WithAny(Enum.GetValues<ResolutionClass>().Select(r => new Option<ResolutionClass?>(r, DisplayFormat.Enum("DashboardResolution", r))));
        HdrOptions = WithAny(Enum.GetValues<HdrFormat>().Select(h => new Option<HdrFormat?>(h, DisplayFormat.Enum("DashboardHdr", h))));
        StateOptions = WithAny(Enum.GetValues<AnalysisState>().Select(s => new Option<AnalysisState?>(s, DisplayFormat.Enum("State", s))));
        VerdictOptions = WithAny(Enum.GetValues<UserVerdictKind>().Select(v => new Option<UserVerdictKind?>(v, DisplayFormat.Enum("Verdict", v))));
        LibraryOptions = [new Option<LibraryId?>(null, Strings.Common_All)];
        SelectedLibrary = LibraryOptions[0];
        SelectedTier = TierOptions[0];
        SelectedSource = SourceOptions[0];
        SelectedResolution = ResolutionOptions[0];
        SelectedHdr = HdrOptions[0];
        SelectedState = StateOptions[0];
        SelectedVerdict = VerdictOptions[0];
    }

    /// <summary>Gets the library filter options.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<Option<LibraryId?>> LibraryOptions { get; set; }

    /// <summary>Gets the tier filter options.</summary>
    public IReadOnlyList<Option<QualityTier?>> TierOptions { get; }

    /// <summary>Gets the source filter options.</summary>
    public IReadOnlyList<Option<SourceType?>> SourceOptions { get; }

    /// <summary>Gets the resolution filter options.</summary>
    public IReadOnlyList<Option<ResolutionClass?>> ResolutionOptions { get; }

    /// <summary>Gets the HDR filter options.</summary>
    public IReadOnlyList<Option<HdrFormat?>> HdrOptions { get; }

    /// <summary>Gets the analysis state filter options.</summary>
    public IReadOnlyList<Option<AnalysisState?>> StateOptions { get; }

    /// <summary>Gets the verdict filter options.</summary>
    public IReadOnlyList<Option<UserVerdictKind?>> VerdictOptions { get; }

    /// <summary>Gets or sets the rows.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<CatalogRow> Rows { get; set; } = [];

    /// <summary>Gets or sets the selected rows (set by the view).</summary>
    [ObservableProperty]
    public partial IReadOnlyList<CatalogRow> SelectedRows { get; set; } = [];

    /// <summary>
    /// Gets the titles to select again when the grid is back:
    /// the opened film first, then the other selected rows. The view takes them once it shows them.
    /// </summary>
    public IReadOnlyList<MediaItemId> PlaceIds { get; private set; } = [];

    /// <summary>Forgets the place once the view showed it.</summary>
    public void PlaceShown() => PlaceIds = [];

    /// <summary>Gets or sets the subtitle (row count).</summary>
    [ObservableProperty]
    public partial string Subtitle { get; set; } = string.Empty;

    /// <summary>Gets or sets the search text.</summary>
    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    /// <summary>Gets or sets the library filter.</summary>
    [ObservableProperty]
    public partial Option<LibraryId?> SelectedLibrary { get; set; }

    /// <summary>Gets or sets the tier filter.</summary>
    [ObservableProperty]
    public partial Option<QualityTier?> SelectedTier { get; set; }

    /// <summary>Gets or sets the source filter.</summary>
    [ObservableProperty]
    public partial Option<SourceType?> SelectedSource { get; set; }

    /// <summary>Gets or sets the resolution filter.</summary>
    [ObservableProperty]
    public partial Option<ResolutionClass?> SelectedResolution { get; set; }

    /// <summary>Gets or sets the HDR filter.</summary>
    [ObservableProperty]
    public partial Option<HdrFormat?> SelectedHdr { get; set; }

    /// <summary>Gets or sets the analysis state filter.</summary>
    [ObservableProperty]
    public partial Option<AnalysisState?> SelectedState { get; set; }

    /// <summary>Gets or sets the verdict filter.</summary>
    [ObservableProperty]
    public partial Option<UserVerdictKind?> SelectedVerdict { get; set; }

    /// <summary>Gets or sets a value indicating whether only CAM suspects are shown.</summary>
    [ObservableProperty]
    public partial bool CamSuspectsOnly { get; set; }

    /// <summary>Gets or sets a value indicating whether missing items are shown.</summary>
    [ObservableProperty]
    public partial bool IncludeMissing { get; set; }

    /// <summary>Gets or sets a value indicating whether a batch runs.</summary>
    [ObservableProperty]
    public partial bool IsBatchRunning { get; set; }

    /// <summary>Gets or sets the batch status text.</summary>
    [ObservableProperty]
    public partial string BatchText { get; set; } = string.Empty;

    /// <summary>Gets or sets the batch progress (0–100).</summary>
    [ObservableProperty]
    public partial double BatchProgress { get; set; }

    /// <summary>Gets whether Claude is connected (its actions are off without it).</summary>
    public AiCapability Ai => _ai;

    /// <inheritdoc />
    public override async Task ActivateAsync()
    {
        await LoadLibraryOptionsAsync().ConfigureAwait(true);
        if (!_loadedOnce || IsStale)
        {
            _loadedOnce = true;
            IsStale = false;
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Reloads the rows with the current filters.</summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (_suppressRefresh)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var query = BuildQuery();
            Rows = await _runner.RunAsync<QueryCatalogHandler, IReadOnlyList<CatalogRow>>(h => h.HandleAsync(query, CancellationToken.None)).ConfigureAwait(true);
            Subtitle = string.Format(CultureInfo.CurrentCulture, Strings.Catalog_Subtitle, Rows.Count.ToString("N0", CultureInfo.CurrentCulture));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Catalog query failed");
            _toasts.Show(ToastKind.Error, Strings.Common_Error, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    partial void OnSelectedLibraryChanged(Option<LibraryId?> value) => _ = RefreshAsync();

    partial void OnSelectedTierChanged(Option<QualityTier?> value) => _ = RefreshAsync();

    partial void OnSelectedSourceChanged(Option<SourceType?> value) => _ = RefreshAsync();

    partial void OnSelectedResolutionChanged(Option<ResolutionClass?> value) => _ = RefreshAsync();

    partial void OnSelectedHdrChanged(Option<HdrFormat?> value) => _ = RefreshAsync();

    partial void OnSelectedStateChanged(Option<AnalysisState?> value) => _ = RefreshAsync();

    partial void OnSelectedVerdictChanged(Option<UserVerdictKind?> value) => _ = RefreshAsync();

    partial void OnCamSuspectsOnlyChanged(bool value) => _ = RefreshAsync();

    partial void OnIncludeMissingChanged(bool value) => _ = RefreshAsync();

    [RelayCommand]
    private void OpenDetail(CatalogRow? row)
    {
        row ??= SelectedRows.FirstOrDefault();
        if (row is not null)
        {
            PlaceIds = [row.Id, .. SelectedRows.Select(selected => selected.Id).Where(id => id != row.Id)];
            var films = System.Windows.Data.CollectionViewSource.GetDefaultView(Rows).Cast<CatalogRow>().Select(film => film.Id).ToList();
            _navigator.ShowItemDetail(row.Id, films, shown =>
            {
                if (shown != row.Id)
                {
                    PlaceIds = [shown];
                }
            });
        }
    }

    [RelayCommand]
    private void OpenFolder(CatalogRow? row)
    {
        row ??= SelectedRows.FirstOrDefault();
        if (row is not null)
        {
            _dialogs.OpenInExplorer(row.AbsoluteFolder);
        }
    }

    [RelayCommand]
    private void CopyPath(CatalogRow? row)
    {
        row ??= SelectedRows.FirstOrDefault();
        if (row is not null)
        {
            DialogService.CopyToClipboard(row.AbsoluteFolder);
        }
    }

    [RelayCommand]
    private Task CaptureFramesAsync() => RunBatchAsync(capture: true, assess: false, reRoll: false);

    [RelayCommand]
    private async Task ReRollFramesAsync()
    {
        // New frames delete the earlier ones with their AI verdicts — asked when verdicts (usage spent) would go.
        var withVerdict = SelectedRows.Count(row => row.AiScore is not null);
        if (withVerdict > 0 && !await _dialogs.ConfirmAsync(Strings.ReRoll_Title,
                string.Format(CultureInfo.CurrentCulture, Strings.ReRoll_CatalogQuestion, SelectedRows.Count, withVerdict),
                Strings.ReRoll_Yes, Strings.Common_Cancel).ConfigureAwait(true))
        {
            return;
        }

        await RunBatchAsync(capture: true, assess: false, reRoll: true).ConfigureAwait(true);
    }

    [RelayCommand]
    private Task AssessAsync() => RunBatchAsync(capture: true, assess: true, reRoll: false);

    [RelayCommand]
    private void StopBatch() => _batchCancellation?.Cancel();

    /// <summary>Exports the rows of the current filter to CSV.</summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        IsBusy = true;
        try
        {
            var query = BuildQuery();
            var format = CsvFormat.ForCulture(CultureInfo.CurrentCulture); // opens in columns in the user's Excel
            var result = await _runner.RunAsync<ExportCatalogCsvHandler, ExportResult>(h =>
                Task.Run(() => h.HandleAsync(query, CancellationToken.None, format))).ConfigureAwait(true);
            _toasts.Show(ToastKind.Success, Strings.Export_Title, string.Format(CultureInfo.CurrentCulture, Strings.Export_Done, result.Rows, result.MainFile));
            _dialogs.OpenInExplorer(result.MainFile);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "CSV export failed");
            _toasts.Show(ToastKind.Error, Strings.Export_Title, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Hands the items to the Analysis page as the scope of a new job: <c>selection</c> (row context menu) takes
    /// the selected rows as chosen; <c>filter</c> (toolbar) takes every row of the current filter, with series sampling. The job
    /// page shows the pre-flight summary before anything runs.
    /// </summary>
    /// <param name="scope"><c>selection</c> or <c>filter</c>.</param>
    [RelayCommand]
    private void AnalyseAsJob(string? scope)
    {
        var isFilter = !string.Equals(scope, "selection", StringComparison.OrdinalIgnoreCase) || SelectedRows.Count == 0;
        var rows = isFilter ? Rows : SelectedRows;
        var ids = rows.Where(r => r.Presence == ItemPresence.Present).Select(r => r.Id).ToList();
        if (ids.Count > 0)
        {
            _navigator.ShowAnalysisFor(ids, isFilter);
        }
    }

    /// <summary>Hands the selected rows (or, without a selection, the rows of the filter) to the Encode page's queue.</summary>
    [RelayCommand]
    private void AddToEncodeQueue()
    {
        var rows = SelectedRows.Count > 0 ? SelectedRows : Rows;
        var ids = rows.Where(r => r.Presence == ItemPresence.Present).Select(r => r.Id).ToList();
        if (ids.Count > 0)
        {
            _navigator.ShowEncodeFor(ids);
        }
    }

    [RelayCommand]
    private async Task ApplyPresetAsync(string preset)
    {
        _suppressRefresh = true;
        try
        {
            ResetFilters();
            switch (preset)
            {
                case "Unanalysed":
                    SelectedState = StateOptions.First(o => o.Value == AnalysisState.NotAnalyzed);
                    break;
                case "ToReplace":
                    SelectedVerdict = VerdictOptions.First(o => o.Value == UserVerdictKind.ToReplace);
                    break;
                case "HdBelow1080":
                    SelectedResolution = ResolutionOptions.First(o => o.Value == ResolutionClass.Hd720);
                    break;
                case "UhdWithoutHdr":
                    SelectedResolution = ResolutionOptions.First(o => o.Value == ResolutionClass.Uhd2160);
                    SelectedHdr = HdrOptions.First(o => o.Value == HdrFormat.Sdr);
                    break;
            }
        }
        finally
        {
            _suppressRefresh = false;
        }

        await RefreshAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task ClearFiltersAsync()
    {
        _suppressRefresh = true;
        try
        {
            ResetFilters();
            SelectedLibrary = LibraryOptions[0];
        }
        finally
        {
            _suppressRefresh = false;
        }

        await RefreshAsync().ConfigureAwait(true);
    }

    private CatalogQuery BuildQuery() => new()
    {
        LibraryId = SelectedLibrary?.Value,
        Text = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText,
        Tier = SelectedTier?.Value,
        SourceType = SelectedSource?.Value,
        ResolutionClass = SelectedResolution?.Value,
        HdrFormat = SelectedHdr?.Value,
        AnalysisState = SelectedState?.Value,
        UserVerdict = SelectedVerdict?.Value,
        CamSuspectsOnly = CamSuspectsOnly,
        IncludeMissing = IncludeMissing,
    };

    private void ResetFilters()
    {
        SearchText = string.Empty;
        SelectedTier = TierOptions[0];
        SelectedSource = SourceOptions[0];
        SelectedResolution = ResolutionOptions[0];
        SelectedHdr = HdrOptions[0];
        SelectedState = StateOptions[0];
        SelectedVerdict = VerdictOptions[0];
        CamSuspectsOnly = false;
        IncludeMissing = false;
    }

    private async Task RunBatchAsync(bool capture, bool assess, bool reRoll)
    {
        var ids = SelectedRows.Select(r => r.Id).ToList();
        if (ids.Count == 0 || IsBatchRunning)
        {
            return;
        }

        IsBatchRunning = true;
        BatchProgress = 0;
        _batchCancellation = new CancellationTokenSource();
        var token = _batchCancellation.Token;
        using var activity = _activities.Begin(ActivityKind.CatalogAnalysis, usesClaude: assess);
        var progress = new Progress<BatchProgress>(p =>
        {
            BatchProgress = p.Total == 0 ? 0 : 100.0 * p.Processed / p.Total;
            BatchText = string.Format(CultureInfo.CurrentCulture, Strings.Catalog_BatchProgress, p.Processed, p.Total,
                p.LastResult is null ? p.CurrentItem : $"{p.CurrentItem}: {p.LastResult}");
            activity.Report(BatchText, BatchProgress / 100);
        });

        try
        {
            var report = await _runner.RunAsync<AnalyzeItemsHandler, BatchReport>(h =>
                Task.Run(() => h.HandleAsync(new AnalyzeItemsCommand(ids, capture, assess, reRoll, SkipAssessed: !reRoll, DeleteEarlier: reRoll), progress, token), token)).ConfigureAwait(true);
            var message = string.Format(CultureInfo.CurrentCulture, Strings.Catalog_BatchDone, report.Processed, report.Captured, report.Assessed, report.Failed);
            _toasts.Show(report.Failed > 0 ? ToastKind.Warning : ToastKind.Success, Strings.Nav_Catalog, message);
            if (report.ClaudeNotConnected)
            {
                _ai.MarkUnavailable("the batch's assessment");
                _toasts.Show(ToastKind.Warning, Strings.Claude_NotConnected, Strings.Claude_NotConnectedHint);
            }
            if (report.StoppedByQuota && report.ResumeAtUtc is { } resume)
            {
                _toasts.Show(ToastKind.Warning, Strings.Quota_Header, string.Format(CultureInfo.CurrentCulture, Strings.Quota_Paused, resume.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)));
            }
        }
        catch (OperationCanceledException)
        {
            _toasts.Show(ToastKind.Warning, Strings.Nav_Catalog, Strings.Catalog_StopBatch);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Batch failed");
            _toasts.Show(ToastKind.Error, Strings.Common_Error, ex.Message);
        }
        finally
        {
            IsBatchRunning = false;
            _batchCancellation.Dispose();
            _batchCancellation = null;
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    private async Task LoadLibraryOptionsAsync()
    {
        var summaries = await _runner.RunAsync<GetLibrarySummariesHandler, IReadOnlyList<LibrarySummary>>(h => h.HandleAsync(CancellationToken.None)).ConfigureAwait(true);
        var current = SelectedLibrary?.Value;
        var options = new List<Option<LibraryId?>> { new(null, Strings.Common_All) };
        options.AddRange(summaries.Select(s => new Option<LibraryId?>(s.Id, s.Name)));
        _suppressRefresh = true;
        try
        {
            LibraryOptions = options;
            SelectedLibrary = options.FirstOrDefault(o => o.Value == current) ?? options[0];
        }
        finally
        {
            _suppressRefresh = false;
        }
    }

    private static IReadOnlyList<Option<T?>> WithAny<T>(IEnumerable<Option<T?>> options)
        where T : struct =>
        [new Option<T?>(null, Strings.Common_Any), .. options];
}
