using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Reports;
using Kinorascope.Application.Settings;
using Kinorascope.Desktop.Converters;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>A selectable option with a display text.</summary>
/// <typeparam name="T">Value type.</typeparam>
/// <param name="Value">The value.</param>
/// <param name="Text">The display text.</param>
public sealed record Option<T>(T Value, string Text)
{
    /// <inheritdoc />
    public override string ToString() => Text;
}

/// <summary>The Libraries page: add, scan, sync all, edit policy, remove.</summary>
public sealed partial class LibrariesViewModel : PageViewModel
{
    private readonly UseCaseRunner _runner;
    private readonly DialogService _dialogs;
    private readonly ToastService _toasts;
    private readonly ActivityBoard _activities;
    private readonly AiCapability _ai;
    private readonly MissingItemsRemoval _removal;
    private readonly DataChangeHub _changes;
    private readonly SyncFollowUps _followUps;
    private readonly ISettingsStore _settings;
    private readonly ILogger<LibrariesViewModel> _logger;
    private CancellationTokenSource? _syncCancellation;
    private bool _lastSyncDriveWarning;

    /// <summary>Initializes a new instance of the <see cref="LibrariesViewModel"/> class.</summary>
    /// <param name="runner">Use-case runner.</param>
    /// <param name="dialogs">Dialogs.</param>
    /// <param name="toasts">Toasts.</param>
    /// <param name="activities">What runs now (the notification-area panel).</param>
    /// <param name="ai">Whether Claude assessments can run.</param>
    /// <param name="removal">The confirmed removal of missing items.</param>
    /// <param name="changes">Tells the other pages when a sync, scan or rescore changed the data.</param>
    /// <param name="followUps">The checks of the new and replaced titles after a sync.</param>
    /// <param name="settings">Settings (the default model a library may follow).</param>
    /// <param name="logger">Logger.</param>
    public LibrariesViewModel(UseCaseRunner runner, DialogService dialogs, ToastService toasts, ActivityBoard activities, AiCapability ai, MissingItemsRemoval removal,
        DataChangeHub changes, SyncFollowUps followUps, ISettingsStore settings, ILogger<LibrariesViewModel> logger)
    {
        _settings = settings;
        _changes = changes;
        _followUps = followUps;
        _runner = runner;
        _dialogs = dialogs;
        _toasts = toasts;
        _activities = activities;
        _ai = ai;
        _removal = removal;
        _logger = logger;
        Storage = new StorageHistoryViewModel(runner);
        NewKind = KindOptions[0];
        NewProfile = ProfileOptions[0];
    }

    /// <summary>Gets whether Claude is connected (a library's AI settings are off without it).</summary>
    public AiCapability Ai => _ai;

    /// <summary>Gets the default model of the settings (Settings → <em>Default model</em>) — the model of a library set to <em>Default</em>.</summary>
    internal string DefaultModel => _settings.Current.Claude.DefaultModel;

    /// <summary>Gets the library cards.</summary>
    public ObservableCollection<LibraryCardViewModel> Libraries { get; } = [];

    /// <summary>Tells the other pages that a library's data changed (a scan or a rescore of one card).</summary>
    /// <param name="reason">What changed.</param>
    internal void DataChanged(string reason) => _changes.Notify(reason);

    /// <summary>Gets the <em>Storage over time</em> card.</summary>
    public StorageHistoryViewModel Storage { get; }

    /// <summary>Gets the kind options.</summary>
    public IReadOnlyList<Option<LibraryKind>> KindOptions { get; } =
        Enum.GetValues<LibraryKind>().Select(k => new Option<LibraryKind>(k, DisplayFormat.Enum("Kind", k))).ToList();

    /// <summary>Gets the scoring profile options.</summary>
    public IReadOnlyList<Option<ScoringProfile>> ProfileOptions { get; } =
        Enum.GetValues<ScoringProfile>().Select(p => new Option<ScoringProfile>(p, DisplayFormat.Enum("Profile", p))).ToList();

    /// <summary>Gets or sets a value indicating whether the add form is open.</summary>
    [ObservableProperty]
    public partial bool IsAddFormOpen { get; set; }

    /// <summary>Gets or sets the new library name.</summary>
    [ObservableProperty]
    public partial string NewName { get; set; } = string.Empty;

    /// <summary>Gets or sets the new library folder.</summary>
    [ObservableProperty]
    public partial string NewFolder { get; set; } = string.Empty;

    /// <summary>Gets or sets the new library kind.</summary>
    [ObservableProperty]
    public partial Option<LibraryKind> NewKind { get; set; }

    /// <summary>Gets or sets the new library profile.</summary>
    [ObservableProperty]
    public partial Option<ScoringProfile> NewProfile { get; set; }

    /// <summary>Gets or sets the validation error of the add form.</summary>
    [ObservableProperty]
    public partial string? AddError { get; set; }

    /// <summary>Gets or sets a value indicating whether a library sync runs.</summary>
    [ObservableProperty]
    public partial bool IsSyncing { get; set; }

    /// <summary>Gets what runs now (a library card reports its scan there).</summary>
    internal ActivityBoard Activities => _activities;

    /// <summary>Gets or sets the sync status line.</summary>
    [ObservableProperty]
    public partial string SyncStatus { get; set; } = string.Empty;

    /// <summary>Gets or sets the sync progress (0–100) of the current library phase.</summary>
    [ObservableProperty]
    public partial double SyncProgressValue { get; set; }

    /// <summary>Gets or sets a value indicating whether the sync progress is indeterminate.</summary>
    [ObservableProperty]
    public partial bool IsSyncProgressIndeterminate { get; set; } = true;

    /// <summary>Gets or sets the result of the last sync (several lines), or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? SyncResultText { get; set; }

    /// <summary>Gets or sets a value indicating whether the last sync needs the user's attention (errors, drive warning).</summary>
    [ObservableProperty]
    public partial bool SyncNeedsAttention { get; set; }

    /// <summary>Gets or sets the number of items hidden as missing that the user may remove.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoveMissingText))]
    public partial int MissingToRemove { get; set; }

    /// <summary>Gets the text of the "remove missing items" button.</summary>
    public string RemoveMissingText => string.Format(CultureInfo.CurrentCulture, Strings.Libraries_RemoveMissing, MissingToRemove);

    /// <inheritdoc />
    public override Task ActivateAsync() => RefreshAsync();

    /// <summary>Reloads the library cards (keeps running scans).</summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    public async Task RefreshAsync()
    {
        var summaries = await _runner.RunAsync<GetLibrarySummariesHandler, IReadOnlyList<LibrarySummary>>(h => h.HandleAsync(CancellationToken.None)).ConfigureAwait(true);
        foreach (var summary in summaries)
        {
            var card = Libraries.FirstOrDefault(c => c.Id == summary.Id);
            if (card is null)
            {
                Libraries.Add(new LibraryCardViewModel(summary, this, _runner, _toasts, _dialogs, _logger));
            }
            else
            {
                card.Update(summary);
            }
        }

        foreach (var stale in Libraries.Where(c => summaries.All(s => s.Id != c.Id)).ToList())
        {
            Libraries.Remove(stale);
        }

        await Storage.LoadAsync().ConfigureAwait(true);
    }

    /// <summary>Removes a library after confirmation.</summary>
    /// <param name="card">The card.</param>
    /// <returns>A task.</returns>
    public async Task RemoveAsync(LibraryCardViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var confirmed = await _dialogs.ConfirmAsync(
            Strings.Libraries_RemoveConfirmTitle,
            string.Format(CultureInfo.CurrentCulture, Strings.Libraries_RemoveConfirm, card.Name),
            Strings.Common_Remove,
            Strings.Common_Cancel).ConfigureAwait(true);
        if (!confirmed)
        {
            return;
        }

        var result = await _runner.RunAsync<RemoveLibraryHandler, Result>(h => h.HandleAsync(new RemoveLibraryCommand(card.Id), CancellationToken.None)).ConfigureAwait(true);
        if (result.IsFailure)
        {
            _toasts.Show(ToastKind.Error, Strings.Common_Error, result.Error!.Message);
        }
        else
        {
            _changes.Notify("library removed");
        }

        await RefreshAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task SyncAsync()
    {
        if (IsSyncing)
        {
            return;
        }

        if (Libraries.Any(c => c.IsScanning))
        {
            _toasts.Show(ToastKind.Warning, Strings.Libraries_Sync, Strings.Libraries_SyncBusy);
            return;
        }

        IsSyncing = true;
        SyncResultText = null;
        MissingToRemove = 0;
        IsSyncProgressIndeterminate = true;
        SyncStatus = Strings.Libraries_Syncing;
        _syncCancellation = new CancellationTokenSource();
        using var activity = _activities.Begin(ActivityKind.LibrarySync);
        var progress = new Progress<SyncProgress>(p =>
        {
            var scan = p.Scan;
            IsSyncProgressIndeterminate = scan.Total == 0;
            SyncProgressValue = scan.Total == 0 ? 0 : 100.0 * scan.Processed / scan.Total;
            SyncStatus = string.Format(CultureInfo.CurrentCulture, Strings.Libraries_SyncProgress, p.LibraryName, ScanProgressText.Describe(scan));
            activity.Report(ScanProgressText.Describe(scan), scan.Total == 0 ? null : (double)scan.Processed / scan.Total, p.LibraryName);
        });

        try
        {
            var token = _syncCancellation.Token;
            var command = new SyncLibrariesCommand(AnalyseChanges: true, WithAi: await _ai.EnsureCheckedAsync().ConfigureAwait(true));
            var result = await _runner.RunAsync<SyncLibrariesHandler, Result<SyncReport>>(
                h => Task.Run(() => h.HandleAsync(command, progress, token), token)).ConfigureAwait(true);
            if (result.IsFailure)
            {
                _toasts.Show(ToastKind.Error, Strings.Libraries_Sync, result.Error!.Message);
                return;
            }

            ShowSyncResult(result.Value);
            _changes.Notify("library sync");

            // The new and replaced titles are checked at once, one check after the other in the background.
            var titles = result.Value.Libraries.SelectMany(line => line.Scan is { } scan ? scan.NewItemIds.Concat(scan.ChangedItemIds) : []).Distinct().ToList();
            if (titles.Count > 0)
            {
                _ = _followUps.RunAsync(titles);
            }
        }
        catch (OperationCanceledException)
        {
            _toasts.Show(ToastKind.Warning, Strings.Libraries_Sync, Strings.Libraries_SyncCancelled);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Library sync failed");
            _toasts.Show(ToastKind.Error, Strings.Libraries_Sync, ex.Message);
        }
        finally
        {
            IsSyncing = false;
            _syncCancellation.Dispose();
            _syncCancellation = null;
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private void CancelSync() => _syncCancellation?.Cancel();

    private void ShowSyncResult(SyncReport report)
    {
        var culture = CultureInfo.CurrentCulture;
        var lines = new List<string>
        {
            report.NoChanges
                ? Strings.Libraries_SyncNoChanges
                : string.Format(culture, Strings.Libraries_SyncSummary, report.NewItems, report.ChangedItems, report.NewlyMissing),
        };
        foreach (var line in report.Libraries)
        {
            lines.Add(line.Scan is { } scan
                ? string.Format(culture, Strings.Libraries_SyncLibraryLine, line.Name, scan.ItemsFound, scan.NewItems, scan.ChangedItems, scan.MissingItems)
                : string.Format(culture, Strings.Libraries_SyncLibraryError, line.Name, line.Error));
        }

        lines.Add(report.JobAction switch
        {
            SyncJobAction.Created => string.Format(culture, Strings.Libraries_SyncJobCreated, report.QueuedItems, report.JobName),
            SyncJobAction.AddedToOpenJob when report.JobMessage is not null =>
                string.Format(culture, Strings.Libraries_SyncJobAddedPaused, report.QueuedItems, report.JobName),
            SyncJobAction.AddedToOpenJob => string.Format(culture, Strings.Libraries_SyncJobAdded, report.QueuedItems, report.JobName),
            SyncJobAction.NotQueued => string.Format(culture, Strings.Libraries_SyncJobNotQueued, report.JobMessage),
            _ => Strings.Libraries_SyncJobNone,
        });
        if (report.Replacements > 0)
        {
            lines.Add(string.Format(culture, Strings.Libraries_SyncReplaced, report.Replacements, report.SavedBytes / 1e9));
        }

        if (report.Unanalysed > 0)
        {
            lines.Add(string.Format(culture, Strings.Libraries_SyncUnanalysed, report.Unanalysed));
        }

        if (report.ClearedDecisions > 0)
        {
            lines.Add(string.Format(culture, Strings.Libraries_SyncDecisions, report.ClearedDecisions));
        }

        if (report.UnreadableItems > 0)
        {
            lines.Add(string.Format(culture, Strings.Libraries_SyncUnreadable, report.UnreadableItems));
        }

        if (report.MissingTotal > 0)
        {
            lines.Add(string.Format(culture, Strings.Libraries_SyncMissing, report.MissingTotal));
        }

        if (report.HasDriveWarning)
        {
            lines.Add(Strings.Libraries_SyncDriveWarning);
        }

        if (report.NotProbed > 0)
        {
            lines.Add(string.Format(culture, Strings.Libraries_NotProbed, report.NotProbed));
        }

        var checkedAfter = report.Libraries.Sum(line => (line.Scan?.NewItemIds.Count ?? 0) + (line.Scan?.ChangedItemIds.Count ?? 0));
        if (checkedAfter > 0)
        {
            lines.Add(string.Format(culture, Strings.Libraries_SyncFollowUps, checkedAfter, _followUps.PagesText()));
        }

        _lastSyncDriveWarning = report.HasDriveWarning;
        SyncNeedsAttention = report.HasDriveWarning || report.JobAction == SyncJobAction.NotQueued || report.Libraries.Any(l => l.Error is not null);
        SyncResultText = string.Join(Environment.NewLine, lines);
        MissingToRemove = report.MissingTotal;
    }

    [RelayCommand]
    private async Task RemoveMissingAsync()
    {
        if (MissingToRemove == 0)
        {
            return;
        }

        // Removal from the catalogue is always the user's explicit decision on a visible list; the media folders are never touched.
        if (await _removal.ConfirmAndRemoveAsync(_lastSyncDriveWarning).ConfigureAwait(true) is not null)
        {
            MissingToRemove = 0;
        }

        await RefreshAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private void ToggleAddForm()
    {
        IsAddFormOpen = !IsAddFormOpen;
        AddError = null;
    }

    [RelayCommand]
    private void BrowseFolder()
    {
        var folder = DialogService.PickFolder(Strings.Libraries_Folder, NewFolder);
        if (folder is null)
        {
            return;
        }

        NewFolder = folder;
        if (string.IsNullOrWhiteSpace(NewName))
        {
            NewName = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        }
    }

    [RelayCommand]
    private async Task AddAsync()
    {
        AddError = null;
        var command = new AddLibraryCommand(NewName, NewFolder, NewKind.Value, NewProfile.Value);
        var result = await _runner.RunAsync<AddLibraryHandler, Result<LibraryId>>(h => h.HandleAsync(command, CancellationToken.None)).ConfigureAwait(true);
        if (result.IsFailure)
        {
            AddError = result.Error!.Message;
            return;
        }

        NewName = string.Empty;
        NewFolder = string.Empty;
        IsAddFormOpen = false;
        _changes.Notify("library added");
        await RefreshAsync().ConfigureAwait(true);
    }
}

/// <summary>One library card: statistics, scan with progress, policy editing.</summary>
public sealed partial class LibraryCardViewModel : ObservableObject
{
    private readonly LibrariesViewModel _owner;
    private readonly UseCaseRunner _runner;
    private readonly ToastService _toasts;
    private readonly DialogService _dialogs;
    private readonly ILogger _logger;
    private CancellationTokenSource? _scanCancellation;

    /// <summary>Initializes a new instance of the <see cref="LibraryCardViewModel"/> class.</summary>
    /// <param name="summary">Library statistics.</param>
    /// <param name="owner">The page.</param>
    /// <param name="runner">Use-case runner.</param>
    /// <param name="toasts">Toasts.</param>
    /// <param name="dialogs">Dialogs (rescore confirmation).</param>
    /// <param name="logger">Logger.</param>
    public LibraryCardViewModel(LibrarySummary summary, LibrariesViewModel owner, UseCaseRunner runner, ToastService toasts, DialogService dialogs, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(summary);
        Id = summary.Id;
        _owner = owner;
        _runner = runner;
        _toasts = toasts;
        _dialogs = dialogs;
        _logger = logger;
        Summary = summary;
        Update(summary);
    }

    /// <summary>Gets the library id.</summary>
    public LibraryId Id { get; }

    /// <summary>Gets the AI mode options.</summary>
    public IReadOnlyList<Option<AiMode>> AiModeOptions { get; } =
        Enum.GetValues<AiMode>().Select(m => new Option<AiMode>(m, DisplayFormat.Enum("AiMode", m))).ToList();

    /// <summary>Gets the model options: <em>Default (model)</em> — the settings' default model — and each model by name.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<Option<string?>> ModelOptions { get; set; } = [];

    /// <summary>Gets the frames-per-item options.</summary>
    public IReadOnlyList<int> FrameOptions { get; } = [1, 2, 3, 4, 5];

    /// <summary>Gets the priority options.</summary>
    public IReadOnlyList<Option<LibraryPriority>> PriorityOptions { get; } =
        Enum.GetValues<LibraryPriority>().Select(p => new Option<LibraryPriority>(p, DisplayFormat.Enum("LibraryPriority", p))).ToList();

    /// <summary>Gets the series sampling options.</summary>
    public IReadOnlyList<Option<SeriesSamplingMode>> SamplingOptions { get; } =
        Enum.GetValues<SeriesSamplingMode>().Select(m => new Option<SeriesSamplingMode>(m, DisplayFormat.Enum("SeriesSampling", m))).ToList();

    /// <summary>Gets a value indicating whether the library holds series (sampling applies).</summary>
    public bool IsSeries => Summary.Kind == LibraryKind.Series;

    /// <summary>Gets or sets the edited priority.</summary>
    [ObservableProperty]
    public partial Option<LibraryPriority>? EditPriority { get; set; }

    /// <summary>Gets or sets the edited series sampling.</summary>
    [ObservableProperty]
    public partial Option<SeriesSamplingMode>? EditSampling { get; set; }

    /// <summary>Gets or sets the AI weight (assessed items).</summary>
    [ObservableProperty]
    public partial string EditWeightAi { get; set; } = string.Empty;

    /// <summary>Gets or sets the technical weight (assessed items).</summary>
    [ObservableProperty]
    public partial string EditWeightTechnical { get; set; } = string.Empty;

    /// <summary>Gets or sets the metrics weight (assessed items).</summary>
    [ObservableProperty]
    public partial string EditWeightMetrics { get; set; } = string.Empty;

    /// <summary>Gets or sets the technical weight without an AI verdict.</summary>
    [ObservableProperty]
    public partial string EditProvisionalTechnical { get; set; } = string.Empty;

    /// <summary>Gets or sets the metrics weight without an AI verdict.</summary>
    [ObservableProperty]
    public partial string EditProvisionalMetrics { get; set; } = string.Empty;

    /// <summary>Gets or sets the weights line.</summary>
    [ObservableProperty]
    public partial string WeightsText { get; set; } = string.Empty;

    /// <summary>Gets or sets the latest statistics.</summary>
    [ObservableProperty]
    public partial LibrarySummary Summary { get; set; }

    /// <summary>Gets or sets the name.</summary>
    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the statistics line.</summary>
    [ObservableProperty]
    public partial string StatisticsText { get; set; } = string.Empty;

    /// <summary>Gets or sets the last scan line.</summary>
    [ObservableProperty]
    public partial string LastScanText { get; set; } = string.Empty;

    /// <summary>Gets or sets the policy line.</summary>
    [ObservableProperty]
    public partial string PolicyText { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether a scan is running.</summary>
    [ObservableProperty]
    public partial bool IsScanning { get; set; }

    /// <summary>Gets or sets the scan status text.</summary>
    [ObservableProperty]
    public partial string ScanStatus { get; set; } = string.Empty;

    /// <summary>Gets or sets the scan progress (0–100, or indeterminate).</summary>
    [ObservableProperty]
    public partial double ScanProgressValue { get; set; }

    /// <summary>Gets or sets a value indicating whether the progress is indeterminate.</summary>
    [ObservableProperty]
    public partial bool IsProgressIndeterminate { get; set; }

    /// <summary>Gets or sets a value indicating whether the settings editor is open.</summary>
    [ObservableProperty]
    public partial bool IsEditing { get; set; }

    /// <summary>Gets or sets the edited enabled flag.</summary>
    [ObservableProperty]
    public partial bool EditEnabled { get; set; }

    /// <summary>Gets or sets the edited AI mode.</summary>
    [ObservableProperty]
    public partial Option<AiMode>? EditAiMode { get; set; }

    /// <summary>Gets or sets the edited frames per item.</summary>
    [ObservableProperty]
    public partial int EditFramesPerItem { get; set; }

    /// <summary>Gets or sets the edited model (a <see langword="null"/> value follows the settings' default model).</summary>
    [ObservableProperty]
    public partial Option<string?>? EditModel { get; set; }

    /// <summary>Applies new statistics.</summary>
    /// <param name="summary">The statistics.</param>
    public void Update(LibrarySummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var culture = CultureInfo.CurrentCulture;
        Summary = summary;
        if (!IsEditing)
        {
            Name = summary.Name; // a refresh must not undo a name being typed
        }

        StatisticsText = string.Format(culture, Strings.Libraries_Stats, summary.ItemCount.ToString("N0", culture), summary.MissingCount,
            summary.AnalyzedCount.ToString("N0", culture), summary.AssessedCount.ToString("N0", culture), summary.CamSuspectCount);
        LastScanText = summary.LastScannedAtUtc is { } scanned
            ? string.Format(culture, Strings.Libraries_LastScan, scanned.ToLocalTime().ToString("g", culture))
            : Strings.Libraries_NeverScanned;
        PolicyText = string.Format(culture, Strings.Libraries_Policy, DisplayFormat.Enum("AiMode", summary.AiMode), summary.FramesPerItem,
            summary.ModelAlias ?? string.Format(culture, Strings.Libraries_ModelDefault, _owner.DefaultModel));
        var weights = summary.Weights ?? ScoringWeights.ForProfile(summary.ScoringProfile);
        WeightsText = string.Format(culture, Strings.Libraries_WeightsLine, weights.Ai, weights.Technical, weights.Metrics, weights.ProvisionalTechnical,
            weights.ProvisionalMetrics, DisplayFormat.Enum("LibraryPriority", summary.Priority));
        if (!IsEditing)
        {
            ResetEdits(summary);
        }
    }

    private void ResetEdits(LibrarySummary summary)
    {
        var weights = summary.Weights ?? ScoringWeights.ForProfile(summary.ScoringProfile);
        Name = summary.Name;
        EditEnabled = summary.IsEnabled;
        EditAiMode = AiModeOptions.FirstOrDefault(o => o.Value == summary.AiMode);
        EditFramesPerItem = summary.FramesPerItem;
        ModelOptions =
        [
            new Option<string?>(null, string.Format(CultureInfo.CurrentCulture, Strings.Libraries_ModelDefault, _owner.DefaultModel)),
            .. new[] { "sonnet", "opus", "haiku" }.Select(model => new Option<string?>(model, model)),
        ];
        EditModel = ModelOptions.FirstOrDefault(option => option.Value == summary.ModelAlias)
                    ?? new Option<string?>(summary.ModelAlias, summary.ModelAlias ?? string.Empty);
        EditPriority = PriorityOptions.FirstOrDefault(o => o.Value == summary.Priority);
        EditSampling = SamplingOptions.FirstOrDefault(o => o.Value == summary.SeriesSampling);
        EditWeightAi = FormatWeight(weights.Ai);
        EditWeightTechnical = FormatWeight(weights.Technical);
        EditWeightMetrics = FormatWeight(weights.Metrics);
        EditProvisionalTechnical = FormatWeight(weights.ProvisionalTechnical);
        EditProvisionalMetrics = FormatWeight(weights.ProvisionalMetrics);
    }

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (IsScanning || _owner.IsSyncing)
        {
            return;
        }

        IsScanning = true;
        IsProgressIndeterminate = true;
        ScanStatus = Strings.Libraries_Scanning;
        _scanCancellation = new CancellationTokenSource();
        using var activity = _owner.Activities.Begin(ActivityKind.LibraryScan, Summary.Name);
        var progress = new Progress<ScanProgress>(p =>
        {
            IsProgressIndeterminate = p.Total == 0;
            ScanProgressValue = p.Total == 0 ? 0 : 100.0 * p.Processed / p.Total;
            ScanStatus = ScanProgressText.Describe(p);
            activity.Report(ScanStatus, p.Total == 0 ? null : (double)p.Processed / p.Total);
        });

        try
        {
            var token = _scanCancellation.Token;
            var result = await _runner.RunAsync<ScanLibraryHandler, Result<ScanReport>>(
                h => Task.Run(() => h.HandleAsync(new ScanLibraryCommand(Id), progress, token), token)).ConfigureAwait(true);
            if (result.IsSuccess)
            {
                var r = result.Value;
                _toasts.Show(ToastKind.Success, Name, string.Format(CultureInfo.CurrentCulture, Strings.Libraries_ScanDone,
                    Name, r.ItemsFound, r.NewItems, r.ChangedItems, r.MissingItems, r.ProbedFiles, r.ProbeFailures, r.SkippedExtrasVideos));
                if (r.NotProbed > 0)
                {
                    _toasts.Show(ToastKind.Warning, Name, string.Format(CultureInfo.CurrentCulture, Strings.Libraries_NotProbed, r.NotProbed));
                }
                _owner.DataChanged("library scan");
            }
            else
            {
                _toasts.Show(ToastKind.Error, Name, result.Error!.Message);
            }
        }
        catch (OperationCanceledException)
        {
            _toasts.Show(ToastKind.Warning, Name, Strings.Libraries_CancelScan);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Scan of {LibraryName} failed", Name);
            _toasts.Show(ToastKind.Error, Name, ex.Message);
        }
        finally
        {
            IsScanning = false;
            _scanCancellation.Dispose();
            _scanCancellation = null;
            await _owner.RefreshAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private void CancelScan() => _scanCancellation?.Cancel();

    [RelayCommand]
    private Task RemoveAsync() => _owner.RemoveAsync(this);

    [RelayCommand]
    private void ToggleEdit()
    {
        // Closing the editor discards unsaved changes, so they cannot be saved by accident with a later edit.
        IsEditing = !IsEditing;
        if (!IsEditing)
        {
            ResetEdits(Summary);
        }
    }

    private static string FormatWeight(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Parses a weight typed with a decimal point or comma (the user's Windows culture uses a comma).</summary>
    private static bool TryParseWeight(string? text, out double value) =>
        double.TryParse((text ?? string.Empty).Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        var old = Summary.Weights ?? ScoringWeights.ForProfile(Summary.ScoringProfile);
        var texts = new[] { EditWeightAi, EditWeightTechnical, EditWeightMetrics, EditProvisionalTechnical, EditProvisionalMetrics };
        var weights = new double[texts.Length];
        for (var i = 0; i < texts.Length; i++)
        {
            if (!TryParseWeight(texts[i], out weights[i]))
            {
                _toasts.Show(ToastKind.Error, Name, string.Format(CultureInfo.CurrentCulture, Strings.Libraries_WeightInvalid, texts[i]));
                return;
            }
        }

        var weightsChanged = !weights.SequenceEqual([old.Ai, old.Technical, old.Metrics, old.ProvisionalTechnical, old.ProvisionalMetrics]);
        var command = new UpdateLibraryCommand(
            Id,
            Name,
            EditEnabled,
            EditAiMode?.Value ?? Summary.AiMode,
            EditFramesPerItem,
            EditModel is null ? Summary.ModelAlias : EditModel.Value,
            EditPriority?.Value ?? Summary.Priority,
            EditSampling?.Value ?? Summary.SeriesSampling,
            weightsChanged ? weights : null,
            null,
            null);
        var result = await _runner.RunAsync<UpdateLibraryHandler, Result>(h => h.HandleAsync(command, CancellationToken.None)).ConfigureAwait(true);
        if (result.IsFailure)
        {
            _toasts.Show(ToastKind.Error, Name, result.Error!.Message);
            return;
        }

        IsEditing = false;
        _toasts.Show(ToastKind.Success, Name, Strings.Libraries_Saved);
        if (weightsChanged && await _dialogs.ConfirmAsync(Strings.Libraries_RescoreTitle, string.Format(CultureInfo.CurrentCulture, Strings.Libraries_RescoreQuestion, Name),
                Strings.Libraries_RescoreYes, Strings.Libraries_RescoreNo).ConfigureAwait(true))
        {
            await RescoreAsync().ConfigureAwait(true);
        }

        await _owner.RefreshAsync().ConfigureAwait(true);
    }

    /// <summary>Recomputes the final scores of this library from the stored signals, without AI calls.</summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task RescoreAsync()
    {
        try
        {
            ScanStatus = Strings.Libraries_Rescoring;
            IsScanning = true;
            IsProgressIndeterminate = true;
            var report = await _runner.RunAsync<RescoreHandler, RescoreReport>(h =>
                Task.Run(() => h.HandleAsync(new RescoreCommand(Id), null, CancellationToken.None))).ConfigureAwait(true);
            _toasts.Show(ToastKind.Success, Name, string.Format(CultureInfo.CurrentCulture, Strings.Libraries_Rescored, report.Rescored, report.Changed, report.MeanAbsoluteChange));
            _owner.DataChanged("library rescored");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Rescoring {LibraryName} failed", Name);
            _toasts.Show(ToastKind.Error, Name, ex.Message);
        }
        finally
        {
            IsScanning = false;
            IsProgressIndeterminate = false;
        }
    }
}

/// <summary>The progress line of a scan in words (the phase, how far, the title being read).</summary>
internal static class ScanProgressText
{
    /// <summary>Describes a scan's progress.</summary>
    /// <param name="progress">The progress.</param>
    /// <returns>The line, e.g. <c>Reading the files: 120 / 800 — Sintel</c>.</returns>
    public static string Describe(ScanProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var phase = progress.Phase switch
        {
            ScanPhase.Enumerating => Strings.Libraries_PhaseEnumerating,
            ScanPhase.Matching => Strings.Libraries_PhaseMatching,
            ScanPhase.Probing => Strings.Libraries_PhaseProbing,
            _ => Strings.Libraries_PhaseCompleted,
        };
        return progress.Total == 0
            ? string.Create(CultureInfo.CurrentCulture, $"{phase}: {progress.Processed:N0}")
            : string.Create(CultureInfo.CurrentCulture, $"{phase}: {progress.Processed:N0} / {progress.Total:N0} — {progress.CurrentItem}");
    }
}
