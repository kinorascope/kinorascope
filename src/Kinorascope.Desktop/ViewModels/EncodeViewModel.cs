using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Transcoding;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>Tabs of the left list of the Encode page.</summary>
public enum EncodeListTab
{
    /// <summary>Queue and history.</summary>
    Queue = 0,

    /// <summary>Candidates from the catalogue.</summary>
    Candidates = 1,

    /// <summary>Films left out of encoding.</summary>
    Excluded = 2,
}

/// <summary>
/// The <em>Encode</em> page: the queue with the running encode, the history, the candidates from
/// the catalogue, and the settings of the selected entry with the exact command and the estimate. Encodes run one at a time in the
/// background (<see cref="TranscodeQueueRunner"/>); the original files are only read, the output goes to the encode folder. Ticked
/// waiting entries are analysed one after another by the analysis line (<see cref="TranscodeSuggestRunner"/>); every row
/// shows its analysis and its stored suggestion, accepted per row or all at once.
/// </summary>
public sealed partial class EncodeViewModel : PageViewModel, IDisposable
{
    private readonly UseCaseRunner _runner;
    private readonly TranscodeQueueRunner _queue;
    private readonly TranscodeSuggestRunner _suggestions;
    private readonly TranscodeWorkCoordinator _coordinator;
    private readonly ISettingsStore _settings;
    private readonly DialogService _dialogs;
    private readonly ToastService _toasts;
    private readonly Navigator _navigator;
    private readonly ILogger<EncodeViewModel> _logger;
    private readonly System.Windows.Threading.DispatcherTimer _refresh;
    private const int MaxCandidateRows = 2000;
    private IReadOnlyList<TranscodeCandidate> _allCandidates = [];
    private bool _readingCandidateSettings;
    private bool _readingPageSettings;
    private bool _reloadPending;
    private bool _candidatesStale;
    private bool _tracksPlanned;
    private bool _candidatesLoading;

    // The selection goes back to a film whose unsaved changes the user chose to stay with (no second question, no new editor).
    private bool _selectionGoingBack;

    private readonly IServiceProvider _services;
    private readonly FfmpegForEncoding _ffmpeg;
    private bool _checkingFfmpeg;

    /// <summary>Initializes a new instance of the <see cref="EncodeViewModel"/> class.</summary>
    /// <param name="runner">Use-case runner.</param>
    /// <param name="queue">Encode queue runner.</param>
    /// <param name="suggestions">The analysis line of <em>Analyse &amp; suggest</em>.</param>
    /// <param name="coordinator">Turns of the encode and the analysis.</param>
    /// <param name="settings">Settings.</param>
    /// <param name="dialogs">Dialogs.</param>
    /// <param name="toasts">Toasts.</param>
    /// <param name="navigator">Navigator.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="services">Services (a graph panel per compare window).</param>
    /// <param name="ffmpeg">Checks the FFmpeg encodes need before the queue starts.</param>
    public EncodeViewModel(
        UseCaseRunner runner,
        TranscodeQueueRunner queue,
        TranscodeSuggestRunner suggestions,
        TranscodeWorkCoordinator coordinator,
        ISettingsStore settings,
        DialogService dialogs,
        ToastService toasts,
        Navigator navigator,
        ILogger<EncodeViewModel> logger,
        IServiceProvider services,
        FfmpegForEncoding ffmpeg)
    {
        _services = services;
        _ffmpeg = ffmpeg;
        _runner = runner;
        _queue = queue;
        _suggestions = suggestions;
        _coordinator = coordinator;
        _settings = settings;
        _dialogs = dialogs;
        _toasts = toasts;
        _navigator = navigator;
        _logger = logger;
        _queue.QueueChanged += OnQueueChanged;
        _suggestions.SuggestionRecorded += OnSuggestionRecorded;
        var page = _settings.Current.Encode?.Page ?? new EncodePageSettings();
        _readingPageSettings = true;
        IsCompactView = page.Compact;
        IsFinishedExpanded = page.FinishedExpanded;
        ListColumnWidth = new GridLength(Math.Clamp(page.ListWidth, 360, 1400));
        _readingPageSettings = false;

        // Progress arrives on worker threads about once a second; the UI shows the latest snapshot twice a second.
        _refresh = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _refresh.Tick += (_, _) => ApplySnapshot(_queue.Snapshot);
        _refresh.Start();
    }

    /// <summary>Gets the waiting, running and paused entries.</summary>
    public ObservableCollection<EncodeEntryRow> Queue { get; } = [];

    /// <summary>Gets the finished entries (newest first).</summary>
    public ObservableCollection<EncodeEntryRow> History { get; } = [];

    /// <summary>Gets the candidates from the catalogue.</summary>
    public ObservableCollection<EncodeCandidateRow> Candidates { get; } = [];

    /// <summary>Gets or sets the visible list tab.</summary>
    [ObservableProperty]
    public partial EncodeListTab Tab { get; set; }

    /// <summary>Gets or sets the selected queue or history entry.</summary>
    [ObservableProperty]
    public partial EncodeEntryRow? SelectedEntry { get; set; }

    /// <summary>Gets or sets the settings editor of the selected waiting entry.</summary>
    [ObservableProperty]
    public partial EncodeSettingsEditor? Editor { get; set; }

    /// <summary>Gets or sets a value indicating whether the lists show one line per film, the selected one in full.</summary>
    [ObservableProperty]
    public partial bool IsCompactView { get; set; }

    /// <summary>Gets or sets a value indicating whether the finished encodes are listed under the queue.</summary>
    [ObservableProperty]
    public partial bool IsFinishedExpanded { get; set; }

    /// <summary>Gets or sets the lists' width (the splitter next to them).</summary>
    [ObservableProperty]
    public partial GridLength ListColumnWidth { get; set; }

    /// <summary>Gets the finished list's row: it shares the height with the queue while open, only its header while closed.</summary>
    public GridLength FinishedRowHeight => IsFinishedExpanded ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;

    /// <summary>Gets or sets a value indicating whether SD (and lower) candidates are listed.</summary>
    [ObservableProperty]
    public partial bool ShowSd { get; set; }

    /// <summary>Gets or sets a value indicating whether 720p candidates are listed.</summary>
    [ObservableProperty]
    public partial bool Show720 { get; set; }

    /// <summary>Gets or sets a value indicating whether 1080p candidates are listed.</summary>
    [ObservableProperty]
    public partial bool Show1080 { get; set; }

    /// <summary>Gets or sets a value indicating whether 4K candidates are listed.</summary>
    [ObservableProperty]
    public partial bool Show4K { get; set; }

    /// <summary>Gets or sets a value indicating whether HDR10 / HDR10+ / Dolby Vision candidates are listed.</summary>
    [ObservableProperty]
    public partial bool ShowHdr { get; set; }

    /// <summary>Gets or sets a value indicating whether files already in HEVC / AV1 are listed.</summary>
    [ObservableProperty]
    public partial bool ShowEfficient { get; set; }

    /// <summary>Gets or sets a value indicating whether films expected to save less than Settings → Encode → <em>Required saving</em> are listed.</summary>
    [ObservableProperty]
    public partial bool ShowSmallSaving { get; set; }

    /// <summary>Gets the tick's text: the required saving of the settings.</summary>
    public string ShowSmallSavingText => string.Format(CultureInfo.CurrentCulture, Strings.Encode_ShowSmallSaving, RequiredSavingPercent);

    /// <summary>Gets the tick's tooltip.</summary>
    public string ShowSmallSavingHint => string.Format(CultureInfo.CurrentCulture, Strings.Encode_ShowSmallSavingHint, RequiredSavingPercent);

    private double RequiredSavingPercent => _settings.Current.Encode?.RequiredSavingPercent ?? SuggestionPolicy.DefaultRequiredSavingPercent;

    /// <summary>Gets the orders of the candidate list.</summary>
    public IReadOnlyList<Option<CandidateSort>> CandidateSorts { get; } =
    [
        new(CandidateSort.Size, Strings.Encode_SortSize),
        new(CandidateSort.Saving, Strings.Encode_SortSaving),
        new(CandidateSort.Title, Strings.Encode_SortTitle),
        new(CandidateSort.Year, Strings.Encode_SortYear),
    ];

    /// <summary>Gets or sets the order of the candidate list.</summary>
    [ObservableProperty]
    public partial Option<CandidateSort>? SelectedCandidateSort { get; set; }

    /// <summary>Gets or sets a value indicating whether the order is descending.</summary>
    [ObservableProperty]
    public partial bool SortDescending { get; set; }

    /// <summary>Gets or sets the count, size and expected saving of the listed candidates.</summary>
    [ObservableProperty]
    public partial string CandidatesSummary { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the queue runs.</summary>
    [ObservableProperty]
    public partial bool IsQueueRunning { get; set; }

    /// <summary>Gets or sets a value indicating whether the current encode is paused.</summary>
    [ObservableProperty]
    public partial bool IsPaused { get; set; }

    /// <summary>Gets or sets the status line of the runner.</summary>
    [ObservableProperty]
    public partial string RunnerText { get; set; } = Strings.Encode_Idle;

    /// <summary>Gets or sets the progress of the current encode (0–100).</summary>
    [ObservableProperty]
    public partial double ProgressPercent { get; set; }

    /// <summary>Gets or sets a value indicating whether the progress is known.</summary>
    [ObservableProperty]
    public partial bool HasProgress { get; set; }

    /// <summary>Gets or sets the summary line under the queue (count, estimated time, saving).</summary>
    [ObservableProperty]
    public partial string QueueSummary { get; set; } = string.Empty;

    /// <summary>Gets or sets the VMAF target of <em>Analyse ticked</em>.</summary>
    [ObservableProperty]
    public partial double? BatchVmafTarget { get; set; } = QualityPolicy.DefaultVmafTarget;

    /// <summary>Gets or sets a value indicating whether <em>Analyse ticked</em> runs the thorough search.</summary>
    [ObservableProperty]
    public partial bool BatchThorough { get; set; }

    /// <summary>Gets or sets the number of ticked waiting entries.</summary>
    [ObservableProperty]
    public partial int TickedCount { get; set; }

    /// <summary>Gets or sets the number of waiting entries with an open suggestion.</summary>
    [ObservableProperty]
    public partial int AcceptableCount { get; set; }

    /// <summary>Gets or sets a value indicating whether the analysis line works (a film is analysed or waits).</summary>
    [ObservableProperty]
    public partial bool IsAnalysing { get; set; }

    /// <summary>Gets or sets the status line of the analysis line (film, place, time left).</summary>
    [ObservableProperty]
    public partial string AnalysisStatus { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether an analysis and an encode run at the same time.</summary>
    [ObservableProperty]
    public partial bool IsAnalysingWhileEncoding { get; set; }

    /// <summary>Gets or sets a value indicating whether any entry waits (the box of <em>Analyse ticked</em> is shown).</summary>
    [ObservableProperty]
    public partial bool HasWaiting { get; set; }

    /// <summary>Gets a value indicating whether any waiting entry is ticked.</summary>
    public bool HasTicked => TickedCount > 0;

    /// <summary>Gets a value indicating whether any waiting entry has an open suggestion.</summary>
    public bool HasAcceptable => AcceptableCount > 0;

    /// <summary>Gets the text of <em>Analyse ticked</em> with the count.</summary>
    public string AnalyseTickedText => string.Format(CultureInfo.CurrentCulture, Strings.Encode_AnalyseTicked, TickedCount);

    /// <summary>Gets the text of <em>Accept all suggestions</em> with the count.</summary>
    public string AcceptAllText => string.Format(CultureInfo.CurrentCulture, Strings.Encode_AcceptAll, AcceptableCount);

    /// <summary>Gets the ticked count as text.</summary>
    public string TickedText => string.Format(CultureInfo.CurrentCulture, Strings.Encode_TickedCount, TickedCount);

    /// <summary>Gets a value indicating whether some waiting entries have no suggestion and are not in the analysis line.</summary>
    public bool HasNotAnalysed => Queue.Any(row => row.IsNotAnalysed);

    /// <summary>Gets the text of <em>Not analysed</em> with the count.</summary>
    public string NotAnalysedText => string.Format(CultureInfo.CurrentCulture, Strings.Encode_TickNotAnalysed, Queue.Count(row => row.IsNotAnalysed));

    /// <summary>
    /// Gets or sets whether every waiting entry without a suggestion (not in the analysis line) is ticked — <see langword="null"/> when only
    /// some are.
    /// </summary>
    public bool? NotAnalysedTicked
    {
        get
        {
            var rows = Queue.Where(row => row.IsNotAnalysed).ToList();
            return rows.Count == 0 || rows.All(row => !row.IsTicked) ? false : rows.All(row => row.IsTicked) ? true : null;
        }

        set
        {
            foreach (var row in Queue.Where(row => row.IsNotAnalysed))
            {
                row.IsTicked = value == true;
            }

            UpdateTicks();
        }
    }

    /// <summary>Gets or sets whether every waiting entry is ticked (<see langword="null"/> when only some are).</summary>
    public bool? AllTicked
    {
        get
        {
            var tickable = Queue.Where(row => row.CanTick).ToList();
            return tickable.Count == 0 || tickable.All(row => !row.IsTicked) ? false : tickable.All(row => row.IsTicked) ? true : null;
        }

        set
        {
            foreach (var row in Queue.Where(row => row.CanTick))
            {
                row.IsTicked = value == true;
            }

            UpdateTicks();
        }
    }

    /// <summary>Gets the encode folder chosen by the user, or a hint to choose one.</summary>
    public string EncodeFolderText => _settings.Current.Encode?.Folder ?? Strings.Encode_NoFolder;

    /// <summary>Gets a value indicating whether an encode folder is set.</summary>
    public bool HasEncodeFolder => !string.IsNullOrWhiteSpace(_settings.Current.Encode?.Folder);

    /// <inheritdoc />
    public override async Task ActivateAsync()
    {
        OnPropertyChanged(nameof(EncodeFolderText));
        OnPropertyChanged(nameof(HasEncodeFolder));
        if (IsStale)
        {
            // The catalogue changed (a sync, a removal …): the candidates are read again when shown.
            _candidatesStale = true;
            IsStale = false;
        }

        await ReloadAsync().ConfigureAwait(true);
        if (Tab == EncodeListTab.Candidates && _candidatesStale)
        {
            await LoadCandidatesAsync().ConfigureAwait(true);
        }

        // The third list's count is in its tab; a sync may have replaced an excluded film's file.
        await LoadExcludedAsync().ConfigureAwait(true);

        // Films queued before their rows kept the plan's tracks: planned once in the background, then the rows tell what happens to the sound.
        if (!_tracksPlanned && Queue.Any(row => row.State == TranscodeState.Queued && row.Entry.PlannedTracks is null))
        {
            _tracksPlanned = true;
            _ = PlanWaitingTracksAsync();
        }
    }

    private async Task PlanWaitingTracksAsync()
    {
        try
        {
            var planned = await _runner.RunAsync<PlanWaitingTracksHandler, int>(handler => Task.Run(() => handler.HandleAsync(CancellationToken.None))).ConfigureAwait(true);
            if (planned > 0)
            {
                await ReloadAsync().ConfigureAwait(true);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The rows keep the rule's words; the next start tries again.
            _logger.LogWarning(ex, "Planning the tracks of the waiting films for their rows failed");
        }
    }

    /// <summary>Queues catalogue items (from the catalogue's <em>Add to encode queue</em>).</summary>
    /// <param name="items">The items.</param>
    /// <returns>A task.</returns>
    public Task AddItemsAsync(IReadOnlyList<MediaItemId> items) => AddAsync(items, []);

    /// <summary>Queues files dropped from Explorer (files and folders; folders are searched for video files).</summary>
    /// <param name="paths">The dropped paths.</param>
    /// <returns>A task.</returns>
    public Task AddDroppedAsync(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var files = new List<string>();
        foreach (var path in paths)
        {
            if (File.Exists(path))
            {
                files.Add(path);
            }
            else if (Directory.Exists(path))
            {
                files.AddRange(Directory.EnumerateFiles(path, "*.*", SearchOption.AllDirectories).Where(IsVideoFile));
            }
        }

        return AddAsync([], files);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _refresh.Stop();
        _queue.QueueChanged -= OnQueueChanged;
        _suggestions.SuggestionRecorded -= OnSuggestionRecorded;
        Editor?.Dispose();
    }

    private static bool IsVideoFile(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".mkv" or ".mp4" or ".m4v" or ".avi" or ".ts" or ".m2ts" or ".mov" or ".wmv" or ".mpg" or ".mpeg" or ".webm";

    private async Task AddAsync(IReadOnlyList<MediaItemId> items, IReadOnlyList<string> files)
    {
        if (!await EnsureEncodeFolderAsync().ConfigureAwait(true))
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _runner.RunAsync<AddToTranscodeQueueHandler, Result<AddToTranscodeQueueResult>>(
                handler => handler.HandleAsync(new AddToTranscodeQueueCommand(items, files), CancellationToken.None)).ConfigureAwait(true);
            if (result.IsFailure)
            {
                _toasts.Show(ToastKind.Error, Strings.Encode_AddFailed, result.Error!.Message);
                return;
            }

            var added = result.Value.Added.Count;
            var problems = result.Value.Problems;
            _toasts.Show(problems.Count == 0 ? ToastKind.Success : ToastKind.Warning, Strings.Encode_Added,
                string.Format(CultureInfo.CurrentCulture, Strings.Encode_AddedText, added, problems.Count) +
                (problems.Count == 0 ? string.Empty : Environment.NewLine + string.Join(Environment.NewLine, problems.Take(4))));
            _candidatesStale = true;
            Tab = EncodeListTab.Queue;
            await ReloadAsync().ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<bool> EnsureEncodeFolderAsync()
    {
        if (HasEncodeFolder)
        {
            return true;
        }

        // The user chooses the folder on first use; the proposal is pre-selected when it exists.
        await ChooseEncodeFolderAsync().ConfigureAwait(true);
        return HasEncodeFolder;
    }

    [RelayCommand]
    private async Task ChooseEncodeFolderAsync()
    {
        var current = _settings.Current.Encode?.Folder ?? EncodeSettings.ProposedFolder;
        var folder = DialogService.PickFolder(Strings.Encode_ChooseFolder, Directory.Exists(current) ? current : Path.GetPathRoot(current));
        if (folder is null)
        {
            return;
        }

        var updated = _settings.Current;
        updated.Encode ??= new EncodeSettings();
        updated.Encode.Folder = folder;
        try
        {
            await _settings.SaveAsync(updated).ConfigureAwait(true);
        }
        catch (ArgumentException ex)
        {
            _toasts.Show(ToastKind.Error, Strings.Encode_ChooseFolder, ex.Message);
            return;
        }

        OnPropertyChanged(nameof(EncodeFolderText));
        OnPropertyChanged(nameof(HasEncodeFolder));
        _logger.LogInformation("Encode folder set to {Folder}", folder);
    }

    [RelayCommand]
    private Task AddFilesAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = Strings.Encode_AddFiles,
            Multiselect = true,
            Filter = Strings.Encode_VideoFilter + "|*.mkv;*.mp4;*.m4v;*.avi;*.ts;*.m2ts;*.mov;*.wmv;*.mpg;*.webm",
        };
        return dialog.ShowDialog() == true ? AddAsync([], dialog.FileNames) : Task.CompletedTask;
    }

    /// <summary>Queues every GoPro clip of a folder the user picks: other files are only counted, encoded clips skipped.</summary>
    [RelayCommand]
    private async Task AddGoProFolderAsync()
    {
        var folder = DialogService.PickFolder(Strings.Encode_ChooseGoProFolder, null);
        if (folder is null || !await EnsureEncodeFolderAsync().ConfigureAwait(true))
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _runner.RunAsync<AddGoProFolderHandler, Result<AddToTranscodeQueueResult>>(
                handler => handler.HandleAsync(new AddGoProFolderCommand(folder), CancellationToken.None)).ConfigureAwait(true);
            if (result.IsFailure)
            {
                _toasts.Show(ToastKind.Error, Strings.Encode_AddFailed, result.Error!.Message);
                return;
            }

            var value = result.Value;
            _toasts.Show(value.Problems.Count == 0 ? ToastKind.Success : ToastKind.Warning, Strings.Encode_AddedGoPro,
                string.Format(CultureInfo.CurrentCulture, Strings.Encode_AddedGoProText, value.Added.Count, value.NotGoPro, value.AlreadyDone, value.Problems.Count) +
                (value.Problems.Count == 0 ? string.Empty : Environment.NewLine + string.Join(Environment.NewLine, value.Problems.Take(4))));
            Tab = EncodeListTab.Queue;
            await ReloadAsync().ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task StartQueueAsync()
    {
        if (Queue.All(row => row.State != TranscodeState.Queued))
        {
            _toasts.Show(ToastKind.Info, Strings.Encode_Title, Strings.Encode_NothingQueued);
            return;
        }

        // The queue encodes what is stored: changes still in the editor are saved first, left out, or the start waits.
        if (Editor is { HasUnsavedChanges: true } editor)
        {
            switch (await AskUnsavedAsync(editor, Strings.Encode_UnsavedStart).ConfigureAwait(true))
            {
                case null:
                    return;
                case true when !await editor.SaveChangesAsync().ConfigureAwait(true):
                    return;
            }
        }

        // What the run does with the waiting entries without an accepted suggestion — asked every time some wait, the last choice
        // pre-selected; while Analyse & suggest runs, after the analysis (by itself) or now (both slower) — in the same dialog.
        var analysis = _suggestions.Snapshot;
        var inLine = analysis.States.Where(state => state.Stage is SuggestRunStage.Waiting or SuggestRunStage.Running).Select(state => state.Id).ToHashSet();
        var waiting = Queue.Where(row => row.CanTick).Select(row => row.Entry).ToList();
        var counts = StartQueueCounts.Of(waiting, inLine.Contains);
        var unaccepted = _settings.Current.Encode?.UnacceptedEntries ?? UnacceptedEntries.AcceptWhenReady;
        var askTurn = analysis.IsRunning && !_queue.IsRunning;
        if (counts.HasUnaccepted || askTurn)
        {
            var model = new StartQueueChoiceModel(counts.HasUnaccepted ? counts : null, unaccepted, askTurn ? AnalysisLine(analysis) : null);
            if (!await _dialogs.ConfirmAsync(Strings.Encode_StartTitle, model, Strings.Encode_StartYes, Strings.Common_Cancel).ConfigureAwait(true))
            {
                return;
            }

            if (counts.HasUnaccepted && model.Unaccepted != unaccepted)
            {
                unaccepted = model.Unaccepted;
                var updated = _settings.Current;
                updated.Encode ??= new EncodeSettings();
                updated.Encode.UnacceptedEntries = unaccepted;
                await _settings.SaveAsync(updated).ConfigureAwait(true);
            }

            if (counts.HasUnaccepted && !waiting.Any(entry => QueueTakePolicy.IsTaken(QueueTakePolicy.Decide(entry, inLine.Contains(entry.Id), unaccepted))))
            {
                _toasts.Show(ToastKind.Info, Strings.Encode_Title, Strings.Encode_NothingToTake);
                return;
            }

            if (askTurn)
            {
                _coordinator.Mode = model.AfterAnalysis ? HeavyWorkMode.OneAfterTheOther : HeavyWorkMode.Together;
                _logger.LogInformation("Encode queue started while Analyse & suggest runs: {Mode}", _coordinator.Mode);
            }
        }

        // Encodes need FFmpeg 9 or newer: an older one is named and a newer one downloaded on one click first.
        if (!_queue.IsRunning)
        {
            if (_checkingFfmpeg)
            {
                return;
            }

            _checkingFfmpeg = true;
            try
            {
                if (!await _ffmpeg.EnsureAsync().ConfigureAwait(true))
                {
                    return;
                }
            }
            finally
            {
                _checkingFfmpeg = false;
            }
        }

        _logger.LogInformation("Encode queue started by the user: {Counts}; without an accepted suggestion: {Unaccepted}", counts, unaccepted);
        _queue.Start(unaccepted);
        IsQueueRunning = true;
    }

    /// <summary>The running analysis in one line for the question at <em>Start queue</em>.</summary>
    private static string AnalysisLine(SuggestRunnerSnapshot analysis)
    {
        var current = analysis.Current ?? analysis.States.First(state => state.Stage == SuggestRunStage.Waiting);
        var more = analysis.Waiting - (analysis.Current is null ? 1 : 0);
        var left = analysis.RemainingAll is { } all ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_AskAnalysisLeft, Format.Duration(all)) : string.Empty;
        return string.Format(CultureInfo.CurrentCulture, Strings.Encode_StartAnalysisHeader, current.Title, more, left);
    }

    /// <summary>
    /// Asks how an analysis shares the processor with the encode in progress: one after the other, or both at the same time.
    /// Nothing is asked when no encode runs.
    /// </summary>
    /// <returns><see langword="false"/> when the user cancelled.</returns>
    private async Task<bool> ConfirmAnalysisAsync()
    {
        if (!_queue.IsRunning || _suggestions.Snapshot.IsRunning)
        {
            // No encode, or the line already runs with the mode chosen when it started.
            return true;
        }

        var encode = _queue.Snapshot;
        var progress = encode.Percent is { } percent && encode.Remaining is { } remaining
            ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_AskEncodeProgress, percent, Format.Duration(remaining))
            : string.Empty;
        var choice = await _dialogs.ChooseAsync(Strings.Encode_AskAnalyseTitle,
            string.Format(CultureInfo.CurrentCulture, Strings.Encode_AskAnalyseText, encode.CurrentTitle ?? Strings.Encode_CurrentFilm, progress),
            Strings.Encode_AskOneAfterTheOther, Strings.Encode_AskTogether, Strings.Common_Cancel).ConfigureAwait(true);
        if (choice is null)
        {
            return false;
        }

        _coordinator.Mode = choice == 1 ? HeavyWorkMode.OneAfterTheOther : HeavyWorkMode.Together;
        _logger.LogInformation("Analyse & suggest started while the encode queue runs: {Mode}", _coordinator.Mode);
        return true;
    }

    [RelayCommand]
    private void Pause() => _queue.Pause();

    [RelayCommand]
    private void Resume() => _queue.Resume();

    [RelayCommand]
    private async Task CancelCurrentAsync()
    {
        if (await _dialogs.ConfirmAsync(Strings.Encode_CancelTitle, Strings.Encode_CancelText, Strings.Encode_CancelYes, Strings.Common_No).ConfigureAwait(true))
        {
            _queue.CancelCurrent();
        }
    }

    [RelayCommand]
    private void StopAfterCurrent() => _queue.StopAfterCurrent();

    [RelayCommand]
    private void StopForLater() => _queue.StopForLater();

    [RelayCommand]
    private void OpenMonitor()
    {
        var row = SelectedEntry;
        DialogService.ShowMonitor(new EncodeMonitorViewModel(_queue, _dialogs, row?.LogPath, row?.Title));
    }

    [RelayCommand]
    private async Task RemoveAsync(EncodeEntryRow? row)
    {
        if (row is not { State: TranscodeState.Queued })
        {
            return;
        }

        // Kept parts of an interrupted encode are the user's work of hours: removing them is confirmed.
        if (row.Kept is { } kept && !await _dialogs.ConfirmAsync(Strings.Encode_RemoveKeptTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.Encode_RemoveKeptText, row.Title, kept.Percent, kept.PartsDone, kept.Bytes / 1e9),
                Strings.Encode_RemoveKeptYes, Strings.Common_Cancel).ConfigureAwait(true))
        {
            return;
        }

        await _runner.RunAsync<RemoveTranscodeEntriesHandler, int>(handler => handler.HandleAsync(new RemoveTranscodeEntriesCommand([row.Id]), CancellationToken.None)).ConfigureAwait(true);
        await ReloadAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task RetryAsync(EncodeEntryRow? row)
    {
        if (row is null)
        {
            return;
        }

        var result = await _runner.RunAsync<RequeueTranscodeEntryHandler, Result>(handler => handler.HandleAsync(new RequeueTranscodeEntryCommand(row.Id), CancellationToken.None)).ConfigureAwait(true);
        if (result.IsFailure)
        {
            _toasts.Show(ToastKind.Warning, Strings.Encode_Title, result.Error!.Message);
        }

        await ReloadAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Keeps an output that did not pass the check, after the user compared it (asked first): its file gets its plain name back; why it
    /// did not pass stays in its record.
    /// </summary>
    [RelayCommand]
    private async Task KeepFileAsync(EncodeEntryRow? row)
    {
        if (row is not { IsNotVerified: true } || !await _dialogs.ConfirmAsync(Strings.Encode_KeepFileTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.Encode_KeepFileText, row.Title, string.Join("; ", row.Entry.Result!.NotVerified)),
                Strings.Encode_KeepFileYes, Strings.Common_Cancel).ConfigureAwait(true))
        {
            return;
        }

        var result = await _runner.RunAsync<KeepNotVerifiedHandler, Result>(handler => handler.HandleAsync(new KeepNotVerifiedCommand(row.Id), CancellationToken.None)).ConfigureAwait(true);
        if (result.IsFailure)
        {
            _toasts.Show(ToastKind.Warning, Strings.Encode_Title, result.Error!.Message);
        }

        await ReloadAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Queues an output that did not pass the check again with its video in one piece (asked first): the marked file stays — the user
    /// removes the one he does not want once the new one is done.
    /// </summary>
    [RelayCommand]
    private async Task EncodeAgainInOnePieceAsync(EncodeEntryRow? row)
    {
        if (row is not { IsNotVerified: true } || !await _dialogs.ConfirmAsync(Strings.Encode_AgainInOnePieceTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.Encode_AgainInOnePieceText, row.Title, Path.GetFileName(row.Entry.OutputPath)),
                Strings.Encode_AgainInOnePiece, Strings.Common_Cancel).ConfigureAwait(true))
        {
            return;
        }

        var result = await _runner.RunAsync<RequeueTranscodeEntryHandler, Result>(handler =>
            handler.HandleAsync(new RequeueTranscodeEntryCommand(row.Id, InOnePiece: true), CancellationToken.None)).ConfigureAwait(true);
        if (result.IsFailure)
        {
            _toasts.Show(ToastKind.Warning, Strings.Encode_Title, result.Error!.Message);
        }

        await ReloadAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task MoveAsync(string? direction)
    {
        if (SelectedEntry is not { State: TranscodeState.Queued } row)
        {
            return;
        }

        var index = Queue.IndexOf(row) + (direction == "up" ? -1 : 1);
        await _runner.RunAsync<MoveTranscodeEntryHandler, bool>(async handler =>
        {
            await handler.HandleAsync(new MoveTranscodeEntryCommand(row.Id, Math.Max(0, index)), CancellationToken.None).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(true);
        await ReloadAsync().ConfigureAwait(true);
        SelectedEntry = Queue.FirstOrDefault(r => r.Id == row.Id);
    }

    [RelayCommand]
    private void OpenOutput(EncodeEntryRow? row)
    {
        if (row is not null)
        {
            _dialogs.OpenInExplorer(File.Exists(row.OutputPath) ? row.OutputPath : Path.GetDirectoryName(row.OutputPath) ?? row.OutputPath);
        }
    }

    [RelayCommand]
    private async Task CompareFilmAsync(EncodeEntryRow? row)
    {
        if (row is null)
        {
            return;
        }

        // Both files are probed first (frame rate, start times, HDR) so that the same frame is taken from each.
        var id = row.Id;
        var film = await _runner.RunAsync<OpenFilmCompareHandler, Result<FilmCompare>>(handler => handler.HandleAsync(id, CancellationToken.None)).ConfigureAwait(true);
        if (film.IsFailure)
        {
            _toasts.Show(ToastKind.Warning, Strings.Encode_CompareFilm, film.Error!.Message);
            return;
        }

        DialogService.ShowCompare(new CompareViewModel(film.Value, _runner, _toasts));
    }

    /// <summary>Opens the bitrate &amp; sound of a finished encode and its original.</summary>
    /// <param name="row">The encode.</param>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task CompareBitrateAsync(EncodeEntryRow? row)
    {
        if (row is null)
        {
            return;
        }

        var model = (BitrateViewModel)_services.GetService(typeof(BitrateViewModel))!;
        model.SetActive(true);
        if (!await model.LoadCompareAsync(row.Id).ConfigureAwait(true))
        {
            model.SetActive(false);
            _toasts.Show(ToastKind.Warning, Strings.Encode_CompareBitrate, Strings.Common_Error);
            return;
        }

        var window = new Views.BitrateCompareWindow(model, string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Bitrate_CompareTitle, row.Title))
        {
            Owner = System.Windows.Application.Current?.MainWindow,
        };
        window.Show();
    }

    [RelayCommand]
    private void OpenSource(EncodeEntryRow? row)
    {
        if (row is not null)
        {
            _dialogs.OpenInExplorer(row.SourcePath);
        }
    }

    [RelayCommand]
    private void OpenLog(EncodeEntryRow? row)
    {
        if (row?.LogPath is { } log)
        {
            _dialogs.OpenLogFile(log);
        }
    }

    [RelayCommand]
    private void OpenItem(EncodeEntryRow? row)
    {
        if (row?.MediaItemId is { } itemId)
        {
            _navigator.ShowItemDetail(itemId);
        }
    }

    /// <summary>Puts the ticked waiting entries into the analysis line.</summary>
    [RelayCommand]
    private async Task AnalyseTickedAsync()
    {
        var ticked = Queue.Where(row => row.IsTicked && row.CanTick).ToList();
        if (ticked.Count == 0)
        {
            _toasts.Show(ToastKind.Info, Strings.Encode_AnalysesQueued, Strings.Encode_NothingTicked);
            return;
        }

        if (!await ConfirmAnalysisAsync().ConfigureAwait(true))
        {
            return;
        }

        var target = BatchVmafTarget is > 50 and <= 100 ? BatchVmafTarget.Value : QualityPolicy.DefaultVmafTarget;
        _suggestions.Enqueue([.. ticked.Select(row => new SuggestRequest(row.Id, row.Title, null, target, BatchThorough))]);
        foreach (var row in ticked)
        {
            row.IsTicked = false;
        }

        UpdateTicks();
        _toasts.Show(ToastKind.Info, Strings.Encode_AnalysesQueued, string.Format(CultureInfo.CurrentCulture, Strings.Encode_AnalysesQueuedText, ticked.Count));
        ApplySuggestSnapshot(_suggestions.Snapshot, _queue.Snapshot);
    }

    /// <summary>Stops the analysis line; the film in progress keeps the probes it measured (asked first when it has an earlier analysis).</summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task StopAnalysesAsync()
    {
        if (_suggestions.Snapshot.Current is not { } current)
        {
            _suggestions.CancelAll();
            return;
        }

        if (await KeepMeasuredAsync(current.Id).ConfigureAwait(true) is not { } keep)
        {
            return; // the user goes on measuring
        }

        _suggestions.CancelAll(keep ? current.Id : null);
    }

    /// <summary>
    /// Decides whether stopping an entry's analysis keeps what it measured: nothing measured yet — it just stops; no
    /// earlier analysis — the probes make the suggestion; an earlier analysis — the user chooses which one stays.
    /// </summary>
    /// <param name="id">The entry.</param>
    /// <returns>Whether to keep what was measured, or <see langword="null"/> when the user goes on measuring.</returns>
    private async Task<bool?> KeepMeasuredAsync(TranscodeEntryId id)
    {
        var state = _suggestions.Snapshot.Of(id);
        var earlier = Queue.FirstOrDefault(row => row.Id == id)?.Entry.Suggestion;
        switch (SuggestStopPolicy.Decide(state, earlier is not null))
        {
            case SuggestStopChoice.Discard:
                return false;
            case SuggestStopChoice.Keep:
                return true;
        }

        var text = string.Format(CultureInfo.CurrentCulture, Strings.Encode_StopKeepText, state!.Title, SuggestionTexts.Measured(state.Probes),
            string.Format(CultureInfo.CurrentCulture, Strings.Encode_StopKeepEarlier, SuggestionTexts.Crf(earlier!), earlier!.Best.Vmaf, earlier.Estimate.ExpectedBytes / 1e9));
        var choice = await _dialogs.ChooseAsync(Strings.Encode_StopKeepTitle, text, Strings.Encode_StopKeepNew, Strings.Encode_StopKeepOld, Strings.Encode_StopKeepGoOn)
            .ConfigureAwait(true);
        _logger.LogInformation("Analyse & suggest of {Title}: asked on stop with {Probes} probe(s) and an earlier analysis — {Choice}", state.Title, state.Probes.Count,
            choice switch { 1 => "keep the new", 2 => "keep the earlier", _ => "go on measuring" });
        return choice switch { 1 => true, 2 => false, _ => null };
    }

    [RelayCommand]
    private Task AcceptAllAsync() => AcceptAsync([.. Queue.Where(row => row.IsRecommended).Select(row => row.Id)], "Accept all suggestions");

    [RelayCommand]
    private Task AcceptSuggestionAsync(EncodeEntryRow? row) => row is { CanAccept: true } ? AcceptAsync([row.Id], "Accept in the row") : Task.CompletedTask;

    private async Task AcceptAsync(IReadOnlyList<TranscodeEntryId> ids, string origin)
    {
        if (ids.Count == 0)
        {
            _toasts.Show(ToastKind.Info, Strings.Encode_Title, Strings.Encode_NothingToAccept);
            return;
        }

        // The film open in the editor with changes not saved: saved first (the suggestion then goes over them) or dropped — kept in the editor
        // they would later be saved over the accepted CRF.
        if (Editor is { HasUnsavedChanges: true } editor && ids.Contains(editor.EntryId))
        {
            var answer = await AskUnsavedAsync(editor, Strings.Encode_UnsavedAccept).ConfigureAwait(true);
            if (answer is null || (answer == true && !await editor.SaveChangesAsync().ConfigureAwait(true)))
            {
                return;
            }
        }

        IsBusy = true;
        try
        {
            var result = await _runner.RunAsync<AcceptSuggestionsHandler, AcceptSuggestionsResult>(handler => handler.HandleAsync(new AcceptSuggestionsCommand(ids, origin), CancellationToken.None))
                .ConfigureAwait(true);
            var problems = result.Problems;
            _toasts.Show(problems.Count == 0 ? ToastKind.Success : ToastKind.Warning, Strings.Encode_Accepted,
                string.Format(CultureInfo.CurrentCulture, Strings.Encode_AcceptedText, result.Accepted.Count) +
                (problems.Count == 0 ? string.Empty : Environment.NewLine + string.Join(Environment.NewLine, problems.Take(4))));
            await ReloadAsync().ConfigureAwait(true);

            // The editor of an accepted entry opens again on the stored settings (the accepted CRF and goal). The row stays the same
            // object, so the selection does not change; calling the one-value change handler here did nothing once the handler took the
            // old and the new value (2026-11-22) — the editor kept the goal and CRF from before the accept.
            if (SelectedEntry is { } selected && result.Accepted.Contains(selected.Id))
            {
                OpenEditor(selected);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void UpdateTicks()
    {
        TickedCount = Queue.Count(row => row.IsTicked && row.CanTick);
        AcceptableCount = Queue.Count(row => row.IsRecommended);
        HasWaiting = Queue.Any(row => row.CanTick);
        OnPropertyChanged(nameof(AllTicked));
        OnPropertyChanged(nameof(NotAnalysedTicked));
        OnPropertyChanged(nameof(HasNotAnalysed));
        OnPropertyChanged(nameof(NotAnalysedText));
        OnPropertyChanged(nameof(HasTicked));
        OnPropertyChanged(nameof(HasAcceptable));
        OnPropertyChanged(nameof(TickedText));
        OnPropertyChanged(nameof(AnalyseTickedText));
        OnPropertyChanged(nameof(AcceptAllText));
        OnPropertyChanged(nameof(HasNotPayingOff));
        OnPropertyChanged(nameof(ExcludeNotPayingOffText));
    }

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EncodeEntryRow.IsTicked) or nameof(EncodeEntryRow.IsNotAnalysed))
        {
            UpdateTicks();
        }
    }

    private void OnSuggestionRecorded(object? sender, TranscodeEntryId e) => OnQueueChanged(sender, EventArgs.Empty);

    [RelayCommand]
    private async Task LoadCandidatesAsync()
    {
        if (_candidatesLoading)
        {
            _candidatesStale = true;
            return;
        }

        _candidatesLoading = true;
        _candidatesStale = false;
        IsBusy = true;
        try
        {
            _allCandidates = await _runner.RunAsync<GetTranscodeCandidatesHandler, IReadOnlyList<TranscodeCandidate>>(
                handler => handler.HandleAsync(true, CancellationToken.None)).ConfigureAwait(true);
            ReadCandidateSettings();
            FillCandidates();
        }
        finally
        {
            IsBusy = false;
            _candidatesLoading = false;
        }

        if (_candidatesStale && Tab == EncodeListTab.Candidates)
        {
            // Something changed while the list was being read.
            await LoadCandidatesAsync().ConfigureAwait(true);
        }
    }

    /// <summary>
    /// The candidates depend on the catalogue, the queue and the finished encodes:
    /// read again now when the list is shown, otherwise the next time it is.
    /// </summary>
    private void CandidatesChanged()
    {
        _candidatesStale = true;
        if (Tab == EncodeListTab.Candidates)
        {
            _ = LoadCandidatesAsync();
        }
    }

    [RelayCommand]
    private void ToggleSortDirection() => SortDescending = !SortDescending;

    partial void OnIsCompactViewChanged(bool value) => PageViewChanged();

    partial void OnIsFinishedExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(FinishedRowHeight));
        PageViewChanged();
    }

    partial void OnListColumnWidthChanged(GridLength value) => PageViewChanged();

    [RelayCommand]
    private void ToggleFinished() => IsFinishedExpanded = !IsFinishedExpanded;

    /// <summary>Remembers how the lists look.</summary>
    private void PageViewChanged()
    {
        if (_readingPageSettings)
        {
            return;
        }

        var settings = _settings.Current;
        settings.Encode ??= new EncodeSettings();
        settings.Encode.Page = new EncodePageSettings
        {
            Compact = IsCompactView,
            FinishedExpanded = IsFinishedExpanded,
            ListWidth = ListColumnWidth.IsAbsolute ? Math.Round(ListColumnWidth.Value) : EncodePageSettings.DefaultListWidth,
        };
        _ = SaveViewChoiceAsync(settings);
    }

    partial void OnShowSdChanged(bool value) => CandidateChoiceChanged();

    partial void OnShow720Changed(bool value) => CandidateChoiceChanged();

    partial void OnShow1080Changed(bool value) => CandidateChoiceChanged();

    partial void OnShow4KChanged(bool value) => CandidateChoiceChanged();

    partial void OnShowHdrChanged(bool value) => CandidateChoiceChanged();

    partial void OnShowEfficientChanged(bool value) => CandidateChoiceChanged();

    partial void OnShowSmallSavingChanged(bool value) => CandidateChoiceChanged();

    partial void OnSelectedCandidateSortChanged(Option<CandidateSort>? value) => CandidateChoiceChanged();

    partial void OnSortDescendingChanged(bool value)
    {
        OnPropertyChanged(nameof(SortDirectionText));
        CandidateChoiceChanged();
    }

    /// <summary>Gets the arrow of the sort direction.</summary>
    public string SortDirectionText => SortDescending ? "↓" : "↑";

    /// <summary>The user's choice from the settings — 4K is left out by default.</summary>
    private void ReadCandidateSettings()
    {
        var choice = _settings.Current.Encode?.Candidates ?? new CandidateListSettings();
        _readingCandidateSettings = true;
        try
        {
            var groups = choice.Resolutions.Select(CandidateList.Group).ToHashSet();
            ShowSd = groups.Contains(ResolutionClass.Sd);
            Show720 = groups.Contains(ResolutionClass.Hd720);
            Show1080 = groups.Contains(ResolutionClass.Fhd1080);
            Show4K = groups.Contains(ResolutionClass.Uhd2160);
            ShowHdr = choice.IncludeHdr;
            ShowEfficient = choice.IncludeEfficient;
            ShowSmallSaving = choice.IncludeSmallSaving;
            SelectedCandidateSort = CandidateSorts.FirstOrDefault(option => option.Value == choice.Sort) ?? CandidateSorts[0];
            SortDescending = choice.Descending;
        }
        finally
        {
            _readingCandidateSettings = false;
        }
    }

    private CandidateListSettings CandidateChoice() => new()
    {
        Resolutions = [.. new[] { (ShowSd, ResolutionClass.Sd), (Show720, ResolutionClass.Hd720), (Show1080, ResolutionClass.Fhd1080), (Show4K, ResolutionClass.Uhd2160) }
            .Where(pair => pair.Item1).Select(pair => pair.Item2)],
        IncludeHdr = ShowHdr,
        IncludeEfficient = ShowEfficient,
        IncludeSmallSaving = ShowSmallSaving,
        Sort = SelectedCandidateSort?.Value ?? CandidateSort.Size,
        Descending = SortDescending,
    };

    /// <summary>Lists the candidates again and remembers the choice (the ticks of films still listed stay).</summary>
    private void CandidateChoiceChanged()
    {
        if (_readingCandidateSettings)
        {
            return;
        }

        FillCandidates();
        var settings = _settings.Current;
        settings.Encode ??= new EncodeSettings();
        settings.Encode.Candidates = CandidateChoice();
        _ = SaveViewChoiceAsync(settings);
    }

    private async Task SaveViewChoiceAsync(AppSettings settings)
    {
        try
        {
            await _settings.SaveAsync(settings).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "The Encode page's list choice could not be saved");
        }
    }

    private void FillCandidates()
    {
        var ticked = Candidates.Where(row => row.IsSelected).Select(row => row.Group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var choice = CandidateChoice();
        var required = RequiredSavingPercent;
        var listed = CandidateList.Apply(_allCandidates, choice, required);
        var hidden = ShowSmallSaving ? 0 : CandidateList.Apply(_allCandidates, new CandidateListSettings
        {
            Resolutions = choice.Resolutions,
            IncludeHdr = choice.IncludeHdr,
            IncludeEfficient = choice.IncludeEfficient,
            IncludeSmallSaving = true,
        }).Count - listed.Count;
        OnPropertyChanged(nameof(ShowSmallSavingText));
        OnPropertyChanged(nameof(ShowSmallSavingHint));
        var rows = CandidateList.Group(listed, choice);
        Candidates.Clear();
        foreach (var row in rows.Take(MaxCandidateRows))
        {
            Candidates.Add(new EncodeCandidateRow(row) { IsSelected = ticked.Contains(row.Key) });
        }

        CandidatesSummary = string.Format(CultureInfo.CurrentCulture, Strings.Encode_CandidatesSummary,
                listed.Count, rows.Count, listed.Sum(candidate => candidate.SizeBytes) / 1e9, listed.Sum(candidate => candidate.Estimate.ExpectedSavingBytes) / 1e9) +
            (rows.Count > MaxCandidateRows ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_CandidatesFirst, MaxCandidateRows) : string.Empty) +
            (hidden > 0 ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_CandidatesSmallSavingHidden, hidden, required) : string.Empty);
    }

    [RelayCommand]
    private Task AddSelectedCandidatesAsync()
    {
        var items = Candidates.Where(row => row.IsSelected).SelectMany(row => row.Candidates).Select(candidate => candidate.ItemId).Distinct().ToList();
        return items.Count == 0 ? Task.CompletedTask : AddAsync(items, []);
    }

    partial void OnTabChanged(EncodeListTab value)
    {
        if (value == EncodeListTab.Candidates && (Candidates.Count == 0 || _candidatesStale))
        {
            _ = LoadCandidatesAsync();
        }
        else if (value == EncodeListTab.Excluded)
        {
            _ = LoadExcludedAsync();
        }
    }

    partial void OnSelectedEntryChanged(EncodeEntryRow? oldValue, EncodeEntryRow? newValue)
    {
        if (_selectionGoingBack)
        {
            return;
        }

        // Changes not saved for the film left: asked first (save / don't save / stay on it) — they were lost without a word before.
        if (Editor is { HasUnsavedChanges: true } editor && oldValue is { State: TranscodeState.Queued } && Queue.Contains(oldValue) && !ReferenceEquals(oldValue, newValue))
        {
            _ = AskUnsavedThenOpenAsync(editor, oldValue);
            return;
        }

        OpenEditor(newValue);
    }

    private void OpenEditor(EncodeEntryRow? row)
    {
        Editor?.Dispose();
        Editor = row is { State: TranscodeState.Queued } ? new EncodeSettingsEditor(row, _runner, _suggestions, _settings, _toasts, ReloadAsync, ConfirmAnalysisAsync, KeepMeasuredAsync) : null;
        _ = Editor?.InitializeAsync();
    }

    /// <summary>
    /// Asks what happens to the changes of the film left: saved for it, dropped, or the user stays on it (the selection goes back).
    /// </summary>
    /// <param name="editor">The editor with the changes.</param>
    /// <param name="left">The film left.</param>
    /// <returns>A task.</returns>
    private async Task AskUnsavedThenOpenAsync(EncodeSettingsEditor editor, EncodeEntryRow left)
    {
        var answer = await AskUnsavedAsync(editor, Strings.Encode_UnsavedSwitch).ConfigureAwait(true);

        // Cancel — or a save that failed (its error shows in that film's editor): the user stays on the film.
        if (answer is null || (answer == true && !await editor.SaveChangesAsync().ConfigureAwait(true)))
        {
            await GoBackToAsync(left).ConfigureAwait(true);
            return;
        }

        if (ReferenceEquals(Editor, editor))
        {
            OpenEditor(SelectedEntry);
        }
    }

    /// <summary>Selects the film left again (its editor stays) once the list's own selection change has finished.</summary>
    /// <param name="left">The film left.</param>
    /// <returns>A task.</returns>
    private async Task GoBackToAsync(EncodeEntryRow left)
    {
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        _selectionGoingBack = true;
        try
        {
            SelectedEntry = Queue.Contains(left) ? left : SelectedEntry;
        }
        finally
        {
            _selectionGoingBack = false;
        }

        if (!ReferenceEquals(SelectedEntry, left))
        {
            OpenEditor(SelectedEntry);
        }
    }

    /// <summary>Asks whether the editor's unsaved changes are saved for its film first.</summary>
    /// <param name="editor">The editor.</param>
    /// <param name="when">What is about to happen (<em>before you open another film</em>, <em>before the queue starts</em>).</param>
    /// <returns><see langword="true"/> = save, <see langword="false"/> = don't save, <see langword="null"/> = cancel.</returns>
    private async Task<bool?> AskUnsavedAsync(EncodeSettingsEditor editor, string when)
    {
        var choice = await _dialogs.ChooseAsync(Strings.Encode_UnsavedTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.Encode_UnsavedText, editor.Title, when),
                Strings.Encode_UnsavedSave, Strings.Encode_UnsavedDiscard, Strings.Common_Cancel)
            .ConfigureAwait(true);
        _logger.LogInformation("Unsaved encode settings of {Title} {When}: {Choice}", editor.Title, when, choice switch { 1 => "saved", 2 => "not saved", _ => "cancelled" });
        return choice switch { 1 => true, 2 => false, _ => null };
    }

    private async Task ReloadAsync()
    {
        var view = await _runner.RunAsync<GetTranscodeQueueHandler, TranscodeQueueView>(handler => handler.HandleAsync(CancellationToken.None)).ConfigureAwait(true);
        var selected = SelectedEntry?.Id;
        Sync(Queue, view.Open, view.Kept, OnRowChanged);
        Sync(History, view.Recent, view.Kept, null);
        if (selected is { } id && SelectedEntry?.Id != id)
        {
            SelectedEntry = Queue.Concat(History).FirstOrDefault(row => row.Id == id);
        }

        var waiting = view.Open.Where(entry => entry.State == TranscodeState.Queued).ToList();
        QueueSummary = string.Format(CultureInfo.CurrentCulture, Strings.Encode_QueueSummary, view.Open.Count, waiting.Sum(entry => entry.SourceSizeBytes) / 1e9);
        if (_queue.IsRunning)
        {
            // The user may have added, removed or moved films: "film n of m" and the queue's time left follow.
            await _queue.RefreshWaitingAsync(CancellationToken.None).ConfigureAwait(true);
        }

        ApplySnapshot(_queue.Snapshot);
        UpdateTicks();
        Editor?.ShowStoredSuggestion();
    }

    private static void Sync(
        ObservableCollection<EncodeEntryRow> rows,
        IReadOnlyList<TranscodeEntry> entries,
        IReadOnlyDictionary<TranscodeEntryId, TranscodeResumeState> kept,
        System.ComponentModel.PropertyChangedEventHandler? onRowChanged)
    {
        // Keep the row objects (selection, editor) and update them in place.
        var byId = rows.ToDictionary(row => row.Id);
        for (var i = 0; i < entries.Count; i++)
        {
            if (byId.Remove(entries[i].Id, out var existing))
            {
                existing.Kept = kept.GetValueOrDefault(entries[i].Id);
                existing.Update(entries[i]);
                var current = rows.IndexOf(existing);
                if (current != i)
                {
                    rows.Move(current, i);
                }
            }
            else
            {
                var row = new EncodeEntryRow(entries[i]) { Kept = kept.GetValueOrDefault(entries[i].Id) };
                if (onRowChanged is not null)
                {
                    row.PropertyChanged += onRowChanged;
                }

                rows.Insert(i, row);
            }
        }

        foreach (var stale in byId.Values)
        {
            if (onRowChanged is not null)
            {
                stale.PropertyChanged -= onRowChanged;
            }

            rows.Remove(stale);
        }
    }

    private void OnQueueChanged(object? sender, EventArgs e)
    {
        // A film added, removed or finished: "in the queue" and "encoded before" change.
        System.Windows.Application.Current?.Dispatcher.InvokeAsync(CandidatesChanged);
        if (_reloadPending)
        {
            return;
        }

        _reloadPending = System.Windows.Application.Current?.Dispatcher is not null;
        System.Windows.Application.Current?.Dispatcher.InvokeAsync(async () =>
        {
            _reloadPending = false;
            try
            {
                await ReloadAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Reloading the encode queue failed");
            }
        });
    }

    private void ApplySnapshot(TranscodeRunnerSnapshot snapshot)
    {
        IsQueueRunning = snapshot.IsRunning || _queue.IsRunning;
        IsPaused = snapshot.IsPaused;
        HasProgress = snapshot.Percent is not null;
        ProgressPercent = snapshot.Percent ?? 0;
        if (!IsQueueRunning)
        {
            RunnerText = Strings.Encode_Idle;
        }
        else if (snapshot.CurrentTitle is null)
        {
            var analysis = _suggestions.Snapshot;
            RunnerText = snapshot.Stage == TranscodeQueueRunner.WaitingForAnalysisStage
                ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_RunnerWaitsForAnalysis, analysis.States.Count(state => state.Stage != SuggestRunStage.Failed),
                    analysis.RemainingAll is { } all ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_AskAnalysisLeft, Format.Duration(all)) : string.Empty)
                : snapshot.Stage;
            RunnerText += LeftText(snapshot);
        }
        else
        {
            var stage = snapshot.Diagnostics is { Parts: > 0 } d && snapshot.Stage.StartsWith("Encoding", StringComparison.Ordinal)
                ? snapshot.Stage + " · " + EncodeProgressText.Parts(d)
                : snapshot.Stage;
            RunnerText = string.Format(CultureInfo.CurrentCulture, Strings.Encode_RunningTitle, snapshot.CurrentTitle, EncodeProgressText.Of(snapshot, stage, withBytes: true))
                + (snapshot.IsPaused ? " · " + Strings.Encode_PausedLabel : string.Empty)
                + (snapshot.Place is { } place && place.Films > 1 ? " · " + string.Format(CultureInfo.CurrentCulture, Strings.Encode_RunnerPlace, place.Film, place.Films) : string.Empty)
                + LeftText(snapshot);
        }

        foreach (var row in Queue)
        {
            row.ApplyLive(row.Id == snapshot.CurrentId ? snapshot : null);
        }

        ApplySuggestSnapshot(_suggestions.Snapshot, snapshot);
    }

    private static string LeftText(TranscodeRunnerSnapshot snapshot) =>
        snapshot.Run is { Left: > 0 } run ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_RunnerLeft, run.Left) : string.Empty;

    private void ApplySuggestSnapshot(SuggestRunnerSnapshot analysis, TranscodeRunnerSnapshot encode)
    {
        var encoding = encode.CurrentTitle ?? Strings.Encode_CurrentFilm;
        foreach (var row in Queue)
        {
            row.ApplyAnalysis(analysis.Of(row.Id), analysis.WaitsForEncode);
        }

        if (Editor is { } editor)
        {
            editor.ApplyAnalysis(analysis.Of(editor.EntryId), analysis.WaitsForEncode ? encoding : null);
        }

        IsAnalysing = analysis.IsRunning;
        IsAnalysingWhileEncoding = analysis.IsRunning && encode.IsEncoding && !encode.IsPaused && _coordinator.Mode == HeavyWorkMode.Together;
        if (analysis.WaitsForEncode && analysis.Current is null)
        {
            if (AcceptableCount != Queue.Count(row => row.IsRecommended))
            {
                UpdateTicks();
            }

            AnalysisStatus = string.Format(CultureInfo.CurrentCulture, Strings.Encode_BatchWaitsForEncode, encoding);
            return;
        }

        if (AcceptableCount != Queue.Count(row => row.IsRecommended))
        {
            UpdateTicks();
        }

        var current = analysis.Current ?? analysis.States.FirstOrDefault(state => state.Stage == SuggestRunStage.Waiting);
        if (current is null)
        {
            AnalysisStatus = string.Empty;
            return;
        }

        var place = analysis.Done + 1;
        var text = string.Format(CultureInfo.CurrentCulture, Strings.Encode_BatchStatus, current.Title, place, analysis.Done + analysis.States.Count(state => state.Stage != SuggestRunStage.Failed));
        if (analysis.Elapsed is { } elapsed)
        {
            text += string.Format(CultureInfo.CurrentCulture, Strings.Encode_BatchElapsed, Format.Duration(elapsed));
        }

        if (analysis.RemainingCurrent is { } left)
        {
            text += string.Format(CultureInfo.CurrentCulture, Strings.Encode_BatchLeft, Format.Duration(left));
        }

        if (analysis.Waiting > 0 && analysis.RemainingAll is { } all)
        {
            text += string.Format(CultureInfo.CurrentCulture, Strings.Encode_BatchLeftAll, Format.Duration(all));
        }

        AnalysisStatus = text;
    }
}

/// <summary>One queue or history entry.</summary>
public sealed partial class EncodeEntryRow : ObservableObject
{
    private bool _inLine;

    /// <summary>Initializes a new instance of the <see cref="EncodeEntryRow"/> class.</summary>
    /// <param name="entry">The entry.</param>
    public EncodeEntryRow(TranscodeEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Id = entry.Id;
        Update(entry);
    }

    /// <summary>Gets the entry id.</summary>
    public TranscodeEntryId Id { get; }

    /// <summary>
    /// Gets the entry. A plain property on purpose: entities are equal by id, so a generated observable property would keep the old
    /// instance when the queue reloads the same entry with new settings, state or suggestion (<see cref="Update"/> refreshes all).
    /// </summary>
    public TranscodeEntry Entry { get; private set; } = null!;

    /// <summary>Gets the state.</summary>
    public TranscodeState State => Entry.State;

    /// <summary>Gets the title.</summary>
    public string Title => Entry.Title;

    /// <summary>Gets the source path.</summary>
    public string SourcePath => Entry.SourcePath;

    /// <summary>Gets the output path.</summary>
    public string OutputPath => Entry.OutputPath;

    /// <summary>Gets the log path.</summary>
    public string? LogPath => Entry.LogPath;

    /// <summary>Gets the catalogue item, if any.</summary>
    public MediaItemId? MediaItemId => Entry.MediaItemId;

    /// <summary>Gets the source description.</summary>
    public string SourceSummary => Entry.SourceSummary;

    /// <summary>Gets or sets what is kept of an interrupted encode in parts (it continues from there).</summary>
    public TranscodeResumeState? Kept { get; set; }

    /// <summary>Gets the kept progress as text (e.g. <c>Continues at 43 % — 13 of 30 parts kept</c>), or an empty text.</summary>
    public string KeptText => Kept is { } kept && !IsLive
        ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_KeptText, kept.Percent, kept.PartsDone, kept.Parts, kept.Bytes / 1e9)
        : string.Empty;

    /// <summary>Gets or sets a value indicating whether the entry is ticked for <em>Analyse ticked</em>.</summary>
    [ObservableProperty]
    public partial bool IsTicked { get; set; }

    /// <summary>Gets a value indicating whether the entry can be ticked (waiting, not being encoded).</summary>
    public bool CanTick => Entry.State == TranscodeState.Queued && !IsLive;

    /// <summary>
    /// Gets a value indicating whether the film can be left out of encoding: a waiting catalogue film (a file outside the catalogue is never
    /// a candidate), not being encoded and not in the analysis line.
    /// </summary>
    public bool CanExclude => CanTick && !_inLine && Entry.MediaItemId is not null;

    /// <summary>Gets a value indicating whether its analysis found that it does not pay off (and it can be excluded).</summary>
    public bool DoesNotPayOff => CanExclude && SuggestionStatus is SuggestionStatus.Open or SuggestionStatus.Accepted &&
        Entry.Suggestion is { CopyVideo: false, FitsSizeLimit: false };

    /// <summary>Gets a value indicating whether the waiting entry has no suggestion and is not in the analysis line (<em>Not analysed</em>).</summary>
    public bool IsNotAnalysed => CanTick && Entry.Suggestion is null && !_inLine;

    /// <summary>Gets or sets the analysis line's state of this entry (waits / progress), or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? AnalysisText { get; set; }

    /// <summary>Gets or sets why the last analysis failed, or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? AnalysisError { get; set; }

    /// <summary>Gets or sets the progress of the running analysis (0–100).</summary>
    [ObservableProperty]
    public partial double AnalysisPercent { get; set; }

    /// <summary>Gets or sets a value indicating whether this entry is being analysed.</summary>
    [ObservableProperty]
    public partial bool IsAnalysisRunning { get; set; }

    /// <summary>Gets how the stored suggestion relates to the entry's settings (waiting entries only).</summary>
    public SuggestionStatus SuggestionStatus => Entry.State == TranscodeState.Queued ? Entry.SuggestionStatus : SuggestionStatus.None;

    /// <summary>Gets a value indicating whether the suggestion can be accepted on the row (it makes the film small enough, or copies a clip's video).</summary>
    public bool CanAccept => SuggestionStatus == SuggestionStatus.Open && !_inLine && Entry.Suggestion is { CanAccept: true };

    /// <summary>Gets a value indicating whether <em>Accept all</em> takes the suggestion (target reached within the size limit).</summary>
    public bool IsRecommended => CanAccept && Entry.Suggestion is { IsRecommended: true };

    /// <summary>Gets the open suggestion (CRF → VMAF, size, time), or an empty text.</summary>
    public string SuggestionOpenText
    {
        get
        {
            if (_inLine || SuggestionStatus != SuggestionStatus.Open || Entry.Suggestion is not { CanAccept: true } suggestion)
            {
                return string.Empty;
            }

            var best = suggestion.Best;
            var crf = SuggestionTexts.Crf(suggestion);
            if (suggestion.CopyVideo)
            {
                return SuggestionTexts.Copy(suggestion, Strings.Encode_RowSuggestionCopy);
            }

            var time = Format.Duration(suggestion.Estimate.ExpectedTime);
            var gb = suggestion.Estimate.ExpectedBytes / 1e9;
            var text = SuggestionTexts.WithEncoders(suggestion, suggestion.ReachedTarget
                ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_RowSuggestion, crf, best.Vmaf, best.LowestSample, gb, suggestion.SizeChangePercent, time)
                : suggestion.MissedBecauseOfSize
                    ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_RowSuggestionSmaller, suggestion.VmafTarget, suggestion.MinimumSavingPercent, crf, best.Vmaf,
                        best.LowestSample, gb, suggestion.SizeChangePercent, time)
                    : string.Format(CultureInfo.CurrentCulture, Strings.Encode_RowSuggestionMissed, suggestion.VmafTarget, crf, best.Vmaf, best.LowestSample, gb,
                        suggestion.SizeChangePercent, time), compact: true);

            // The other point of the analysis: the smallest at the target next to the balanced suggestion, or the other way round.
            if (suggestion.Alternative is not { } alternative)
            {
                return text;
            }

            var balancedSuggested = suggestion.Balanced is { } balanced && Math.Abs(balanced.Crf - best.Crf) < 0.01;
            return text + " · " + string.Format(CultureInfo.CurrentCulture, balancedSuggested ? Strings.Encode_RowAltSmallest : Strings.Encode_RowAltBalanced,
                SuggestionTexts.Crf(suggestion, alternative.Encoder, alternative.Probe.Crf), alternative.Probe.Vmaf, alternative.ExpectedBytes / 1e9);
        }
    }

    /// <summary>Gets the accepted suggestion (or the other measured point the user chose), or an empty text.</summary>
    public string SuggestionAcceptedText
    {
        get
        {
            if (_inLine || SuggestionStatus != SuggestionStatus.Accepted || Entry.Suggestion is not { CanAccept: true } suggestion)
            {
                return string.Empty;
            }

            if (suggestion.CopyVideo)
            {
                return SuggestionTexts.Copy(suggestion, Strings.Encode_RowAcceptedCopy);
            }

            if (suggestion.Point(Entry.Settings.Encoder, Entry.Settings.Quality) is { } point && !suggestion.IsBest(point))
            {
                var change = suggestion.SourceBytes > 0 ? 100.0 * (point.ExpectedBytes - suggestion.SourceBytes) / suggestion.SourceBytes : 0;
                return string.Format(CultureInfo.CurrentCulture, Strings.Encode_RowAccepted, SuggestionTexts.Crf(suggestion, point.Encoder, point.Probe.Crf), point.Probe.Vmaf,
                    point.ExpectedBytes / 1e9, change, Format.Duration(point.ExpectedTime));
            }

            return SuggestionTexts.WithEncoders(suggestion, string.Format(CultureInfo.CurrentCulture, Strings.Encode_RowAccepted, SuggestionTexts.Crf(suggestion), suggestion.Best.Vmaf,
                suggestion.Estimate.ExpectedBytes / 1e9, suggestion.SizeChangePercent, Format.Duration(suggestion.Estimate.ExpectedTime)), compact: true);
        }
    }

    /// <summary>Gets the note of a suggestion measured with other video settings, or an empty text.</summary>
    public string SuggestionOutdatedText =>
        !_inLine && SuggestionStatus == SuggestionStatus.Outdated && Entry.Suggestion is { } suggestion
            ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_RowOutdated, suggestion.Best.Crf, SuggestionTexts.Video(suggestion.Settings))
            : string.Empty;

    /// <summary>Gets the note that the film does not pay off (or, once accepted, would hardly get smaller), or an empty text.</summary>
    public string NoSavingText =>
        _inLine || Entry.Suggestion is not { CopyVideo: false } suggestion
            ? string.Empty
            : SuggestionStatus is SuggestionStatus.Open or SuggestionStatus.Accepted && !suggestion.FitsSizeLimit
                ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_RowSuggestionNotWorth, SuggestionTexts.Crf(suggestion), suggestion.Estimate.ExpectedBytes / 1e9,
                    suggestion.SizeChangePercent)
                : SuggestionStatus == SuggestionStatus.Accepted && suggestion.SavesHardlyAnything ? Strings.Encode_RowNoSaving : string.Empty;

    /// <summary>Gets the state label.</summary>
    public string StateText => IsNotVerified
        ? Strings.Encode_StateNotVerified
        : Strings.ResourceManager.GetString("TranscodeState_" + Entry.State, CultureInfo.CurrentCulture) ?? Entry.State.ToString();

    /// <summary>Gets a value indicating whether the output did not pass the check against the original and must not replace it.</summary>
    public bool IsNotVerified => Entry.IsNotVerified;

    /// <summary>Gets why the original must stay, or an empty text.</summary>
    public string NotVerifiedText => IsNotVerified
        ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_NotVerifiedRow, string.Join("; ", Entry.Result!.NotVerified))
        : string.Empty;

    /// <summary>Gets the hint about replacing the original; for an output that must not replace it, what the user can do instead.</summary>
    public string ReplaceHintText => IsNotVerified ? Strings.Encode_NotVerifiedChoice : Strings.Encode_ReplaceHint;

    /// <summary>
    /// Gets the one line of the compact list: what matters now — the encode's or the analysis's progress, a failed
    /// analysis, the result, the suggestion, otherwise the settings.
    /// </summary>
    public string CompactText
    {
        get
        {
            if (IsLive && LiveText is { Length: > 0 } live)
            {
                return live;
            }

            var analysis = AnalysisError ?? AnalysisText;
            if (!string.IsNullOrEmpty(analysis))
            {
                return analysis;
            }

            if (IsNotVerified)
            {
                return Strings.Encode_NotVerifiedShort;
            }

            if (Entry.Result is not null || Entry.Error is not null)
            {
                return ResultText;
            }

            if (!_inLine && Entry.Suggestion is { CopyVideo: true } && SuggestionStatus is SuggestionStatus.Open or SuggestionStatus.Accepted)
            {
                return SuggestionStatus == SuggestionStatus.Open ? Strings.Encode_RowSuggestionCopyShort : Strings.Encode_RowAcceptedCopyShort;
            }

            if (!_inLine && Entry.Suggestion is { FitsSizeLimit: true } suggestion && SuggestionStatus is SuggestionStatus.Open or SuggestionStatus.Accepted)
            {
                return string.Format(CultureInfo.CurrentCulture, SuggestionStatus == SuggestionStatus.Open ? Strings.Encode_RowSuggestionShort : Strings.Encode_RowAcceptedShort,
                    SuggestionTexts.Crf(suggestion), suggestion.Best.Vmaf, suggestion.Estimate.ExpectedBytes / 1e9, suggestion.SizeChangePercent) +
                    SuggestionTexts.StoppedNote(suggestion, compact: true);
            }

            return NoSavingText is { Length: > 0 } noSaving ? noSaving : SettingsText;
        }
    }

    /// <summary>Gets the settings in one line (e.g. <c>x265 slow · CRF 21 · AC-3 640k</c>).</summary>
    public string SettingsText
    {
        get
        {
            var s = Entry.Settings;
            var encoder = $"{QualityPolicy.EncoderName(s.Encoder)} {QualityPolicy.SpeedName(s.Encoder, s.Preset)}";
            var passes = Passes(s.Encoder);
            var video = s.CopyVideo
                ? Strings.Encode_VideoCopiedShort
                : s.Encoder == VideoEncoder.QuickSync
                ? QuickSyncText(s.Quality)
                : s.RateControl switch
                {
                    RateControlMode.TargetSize => $"{encoder} · {(s.TargetSizeBytes ?? 0) / 1e9:0.00} GB ({passes})",
                    RateControlMode.Bitrate => $"{encoder} · {s.VideoBitrateKbps} kbit/s ({passes})",
                    _ => $"{encoder} · CRF {s.Quality.ToString("0.#", CultureInfo.CurrentCulture)}",
                };
            // What really happens to the tracks (AC-3 5.1 copied, TrueHD 7.1 → AC-3 5.1 640k, …); an entry planned before they were kept
            // shows the rule (its conversion target).
            var audio = Entry.PlannedTracks is { } planned ? TrackTexts.Row(planned)
                : s.Audio == AudioHandling.KeepAll ? Strings.Encode_AudioKeepShort : $"{CodecNames.Audio(s.AudioCodec)} {s.SurroundKbps}k";
            return audio.Length == 0 ? video : $"{video} · {audio}";
        }
    }

    /// <summary>Names the passes of a target size or bitrate (SVT-AV1 reaches them in one pass, x265 in two).</summary>
    /// <param name="encoder">The encoder.</param>
    /// <returns>The text.</returns>
    internal static string Passes(VideoEncoder encoder) => encoder == VideoEncoder.SvtAv1 ? Strings.Encode_OnePass : Strings.Encode_TwoPass;

    /// <summary>Names a Quick Sync encode by its constant quality value.</summary>
    /// <param name="quality">The ICQ value.</param>
    /// <returns>The text.</returns>
    internal static string QuickSyncText(double quality) =>
        string.Format(CultureInfo.CurrentCulture, Strings.Encode_QuickSyncQuality, quality.ToString("0.#", CultureInfo.CurrentCulture));

    /// <summary>Gets the result line of a finished entry (sizes, saving, time, VMAF with how visible the difference is).</summary>
    public string ResultText
    {
        get
        {
            if (Entry.Result is not { } result)
            {
                return Entry.Error ?? string.Empty;
            }

            var saving = Entry.SourceSizeBytes > 0 ? 100.0 * (Entry.SourceSizeBytes - result.OutputBytes) / Entry.SourceSizeBytes : 0;
            var vmaf = result.VmafMean is { } mean
                ? $" · VMAF {mean.ToString("0.0", CultureInfo.CurrentCulture)}" + string.Format(CultureInfo.CurrentCulture, Strings.Encode_ResultQuality,
                    Strings.ResourceManager.GetString("VisibleDifference_" + QualityScale.Describe(mean), CultureInfo.CurrentCulture))
                : string.Empty;
            return string.Format(CultureInfo.CurrentCulture, Strings.Encode_ResultText, Entry.SourceSizeBytes / 1e9, result.OutputBytes / 1e9, saving,
                Format.Duration(result.Elapsed), result.AverageFps) + vmaf;
        }
    }

    /// <summary>Gets the warnings and notes (verification warnings, planning notes).</summary>
    public string NotesText => string.Join(Environment.NewLine, (Entry.Result?.Warnings ?? []).Except(Entry.Result?.NotVerified ?? []).Concat(Entry.Notes));

    /// <summary>Gets the verification lines of a finished entry.</summary>
    public string ChecksText => Entry.Result is { } result ? string.Join(Environment.NewLine, result.Checks.Select(check => "✔ " + check).Concat(result.Warnings.Select(w => "⚠ " + w))) : string.Empty;

    /// <summary>Gets a value indicating whether the entry has notes or warnings.</summary>
    public bool HasNotes => NotesText.Length > 0;

    /// <summary>Gets a value indicating whether the entry can be retried.</summary>
    public bool CanRetry => Entry.State is TranscodeState.Failed or TranscodeState.Cancelled;

    /// <summary>Gets a value indicating whether the entry can be removed.</summary>
    public bool CanRemove => Entry.State == TranscodeState.Queued;

    /// <summary>Gets a value indicating whether the output exists.</summary>
    public bool HasOutput => Entry.State is TranscodeState.Completed or TranscodeState.CompletedWithWarnings;

    /// <summary>Gets or sets the live progress text of the running entry.</summary>
    [ObservableProperty]
    public partial string? LiveText { get; set; }

    /// <summary>Gets or sets the live progress of the running entry.</summary>
    [ObservableProperty]
    public partial double LivePercent { get; set; }

    /// <summary>Gets or sets a value indicating whether this entry is being encoded.</summary>
    [ObservableProperty]
    public partial bool IsLive { get; set; }

    partial void OnLiveTextChanged(string? value) => OnPropertyChanged(nameof(CompactText));

    partial void OnAnalysisTextChanged(string? value) => OnPropertyChanged(nameof(CompactText));

    partial void OnAnalysisErrorChanged(string? value) => OnPropertyChanged(nameof(CompactText));

    /// <summary>Updates the row from a newer state of the entry.</summary>
    /// <param name="entry">The entry.</param>
    public void Update(TranscodeEntry entry)
    {
        Entry = entry;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>Applies the live snapshot (or clears it).</summary>
    /// <param name="snapshot">The snapshot of this entry, or <see langword="null"/>.</param>
    public void ApplyLive(TranscodeRunnerSnapshot? snapshot)
    {
        var wasLive = IsLive;
        IsLive = snapshot is not null;
        if (wasLive != IsLive)
        {
            OnPropertyChanged(nameof(KeptText));
            OnPropertyChanged(nameof(CanTick));
            OnPropertyChanged(nameof(CanExclude));
            OnPropertyChanged(nameof(DoesNotPayOff));
            OnPropertyChanged(nameof(IsNotAnalysed));
        }

        LivePercent = snapshot?.Percent ?? 0;
        LiveText = snapshot is null ? null : EncodeProgressText.Of(snapshot, snapshot.Stage, withBytes: false);
    }

    /// <summary>Applies the analysis line's state of this entry (or clears it).</summary>
    /// <param name="state">The state, or <see langword="null"/> when the entry is not in the line.</param>
    /// <param name="waitsForEncode">Whether the line waits until the film being encoded is finished.</param>
    public void ApplyAnalysis(SuggestRunState? state, bool waitsForEncode = false)
    {
        var inLine = state is { Stage: SuggestRunStage.Waiting or SuggestRunStage.Running };
        IsAnalysisRunning = state is { Stage: SuggestRunStage.Running };
        AnalysisError = state is { Stage: SuggestRunStage.Failed, Error: { } error } ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_RowFailed, error) : null;
        AnalysisText = state?.Stage switch
        {
            SuggestRunStage.Waiting => string.Format(CultureInfo.CurrentCulture, waitsForEncode ? Strings.Encode_RowWaitingForEncode : Strings.Encode_RowWaiting, state.Place),
            SuggestRunStage.Running => RunningText(state.Progress),
            _ => null,
        };
        AnalysisPercent = state?.Progress is { Remaining: { } remaining } progress && progress.Elapsed + remaining > TimeSpan.Zero
            ? 100 * progress.Elapsed.TotalSeconds / (progress.Elapsed + remaining).TotalSeconds
            : 0;
        if (inLine != _inLine)
        {
            _inLine = inLine;
            OnPropertyChanged(nameof(CanExclude));
            OnPropertyChanged(nameof(DoesNotPayOff));
            OnPropertyChanged(nameof(IsNotAnalysed));
            OnPropertyChanged(nameof(CanAccept));
            OnPropertyChanged(nameof(IsRecommended));
            OnPropertyChanged(nameof(SuggestionOpenText));
            OnPropertyChanged(nameof(SuggestionAcceptedText));
            OnPropertyChanged(nameof(SuggestionOutdatedText));
            OnPropertyChanged(nameof(NoSavingText));
            OnPropertyChanged(nameof(CompactText));
        }
    }

    internal static string RunningText(SuggestProgress? progress)
    {
        if (progress is null)
        {
            return Strings.Encode_RowAnalysingStart;
        }

        var text = progress.IsSpeedComparison
            ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_RowAnalysingCompare, progress.Crf,
                $"{QualityPolicy.EncoderName(progress.Encoder)} {QualityPolicy.SpeedName(progress.Encoder, progress.Preset)}", SuggestionTexts.Samples(progress), progress.Samples)
            : string.Format(CultureInfo.CurrentCulture, Strings.Encode_RowAnalysing, progress.Probe, Math.Max(progress.Probe, progress.ProbesLikely), progress.Crf,
                SuggestionTexts.Samples(progress), progress.Samples, QualityPolicy.EncoderName(progress.Encoder));
        return text + (progress.Remaining is { } left
            ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_RowAnalysingLeft, Format.Clock(progress.Elapsed), Format.Duration(left))
            : string.Format(CultureInfo.CurrentCulture, Strings.Encode_RowAnalysingTime, Format.Clock(progress.Elapsed)));
    }
}

/// <summary>
/// The progress line of the running encode: the step and only the values that are known — percent, speed, time left and the size
/// written (the verification after the encode has no size of its own, a check of the streams has no percent).
/// </summary>
internal static class EncodeProgressText
{
    /// <summary>Builds the line, e.g. <c>Verifying (decode test) 45% · 884.8 fps · 2:10 left · 2.84 GB written</c>.</summary>
    /// <param name="snapshot">The runner snapshot.</param>
    /// <param name="stage">The step text (with the part, when encoding in parts).</param>
    /// <param name="withBytes">Whether the size written is shown.</param>
    /// <returns>The line.</returns>
    public static string Of(TranscodeRunnerSnapshot snapshot, string stage, bool withBytes)
    {
        var values = new List<string>();
        if (snapshot.Percent is { } percent)
        {
            values.Add(string.Format(CultureInfo.CurrentCulture, Strings.Encode_ProgressPercent, percent));
        }

        if (snapshot.Fps > 0)
        {
            values.Add(string.Format(CultureInfo.CurrentCulture, Strings.Encode_ProgressFps, snapshot.Fps));
        }

        if (snapshot.Run?.FilmStartedUtc is { } started)
        {
            values.Add(string.Format(CultureInfo.CurrentCulture, Strings.Encode_ProgressRunning, Format.Duration(DateTime.UtcNow - started)));
        }

        if (snapshot.Remaining is { } remaining)
        {
            values.Add(string.Format(CultureInfo.CurrentCulture, Strings.Encode_ProgressLeft, Format.Duration(remaining)));
        }

        if (withBytes && snapshot.OutputBytes > 0)
        {
            values.Add(string.Format(CultureInfo.CurrentCulture, Strings.Monitor_OutputBytes, snapshot.OutputBytes / 1e9));
        }

        return values.Count == 0 ? stage : stage + " " + string.Join(" · ", values);
    }

    /// <summary>Names the part being encoded, or the parts running at once: <c>part 7 of 25</c>, <c>parts 7, 8 of 25</c>.</summary>
    /// <param name="diagnostics">The encode's diagnostics.</param>
    /// <returns>The text.</returns>
    public static string Parts(TranscodeDiagnostics diagnostics) =>
        diagnostics.RunningParts is { Count: > 1 } running
            ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_PartsLabel, string.Join(", ", running), diagnostics.Parts)
            : string.Format(CultureInfo.CurrentCulture, Strings.Encode_PartLabel, diagnostics.Part, diagnostics.Parts);
}

/// <summary>One candidate row: a film (or a lone episode), or the listed episodes of one season together — ticked, queued and left out as one.</summary>
/// <param name="group">The row.</param>
public sealed partial class EncodeCandidateRow(CandidateGroup group) : ObservableObject
{
    /// <summary>Gets the row.</summary>
    public CandidateGroup Group { get; } = group;

    /// <summary>Gets the row's files (a season's episodes).</summary>
    public IReadOnlyList<TranscodeCandidate> Candidates => Group.Files;

    /// <summary>Gets the first file (the film of a single row).</summary>
    public TranscodeCandidate Candidate => Group.Files[0];

    /// <summary>Gets or sets a value indicating whether the row is ticked for queuing.</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>Gets the title: the film or episode, or <em>Show · season N · M episodes</em>.</summary>
    public string Title => Group.IsSeason
        ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_CandidateSeason, Group.Show, Group.Season, Group.Files.Count)
        : Candidate.Title;

    /// <summary>Gets the video badge and codec (each kind once for a season: <c>720p h264 / 1080p h264</c>).</summary>
    public string FormatText => string.Join(" / ", Group.Files.Select(file => $"{file.FormatLabel} {file.VideoCodec}").Distinct(StringComparer.OrdinalIgnoreCase));

    /// <summary>Gets the sound (the first two kinds of a season, then …).</summary>
    public string AudioText
    {
        get
        {
            var kinds = Group.Files.Select(file => file.AudioSummary).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return string.Join(" / ", kinds.Take(2)) + (kinds.Count > 2 ? " / …" : string.Empty);
        }
    }

    /// <summary>Gets the size text (MB under a gigabyte).</summary>
    public string SizeText => Format.CandidateSize(Group.SizeBytes);

    /// <summary>Gets the expected saving text with its share of the size.</summary>
    public string SavingText => string.Format(CultureInfo.CurrentCulture, Strings.Encode_CandidateSaving,
        Format.CandidateSize(Group.SavingBytes), Format.CandidateSize(Group.ExpectedBytes), Group.SavingPercent);

    /// <summary>Gets the "in the queue" or "encoded before" note (counted for a season), or the warning of a hidden kind.</summary>
    public string? Note
    {
        get
        {
            if (!Group.IsSeason)
            {
                return Candidate.InQueue ? Strings.Encode_InQueue : Candidate.EncodedBefore ? Strings.Encode_EncodedBefore : Candidate.Estimate.Warning;
            }

            var queued = Group.Files.Count(file => file.InQueue);
            var encoded = Group.Files.Count(file => file.EncodedBefore);
            var notes = new List<string>();
            if (queued > 0)
            {
                notes.Add(string.Format(CultureInfo.CurrentCulture, Strings.Encode_SeasonInQueue, queued));
            }

            if (encoded > 0)
            {
                notes.Add(string.Format(CultureInfo.CurrentCulture, Strings.Encode_SeasonEncodedBefore, encoded));
            }

            if (Group.Files.Select(file => file.Estimate.Warning).FirstOrDefault(warning => warning is not null) is { } warning)
            {
                notes.Add(warning);
            }

            return notes.Count == 0 ? null : string.Join(" ", notes);
        }
    }

    /// <summary>Gets the one line of the compact list: size, format and the expected saving with its share; a note shows as ⚠.</summary>
    public string CompactText => string.Format(CultureInfo.CurrentCulture, Strings.Encode_CandidateCompact, SizeText, FormatText,
        Format.CandidateSize(Group.SavingBytes), Group.SavingPercent) + (Group.Files.Any(file => file.InQueue) ? Strings.Encode_CandidateInQueue : Note is null ? string.Empty : " · ⚠");

    /// <summary>The compact line of one file (the list shown before files are left out).</summary>
    /// <param name="file">The file.</param>
    /// <returns>The text.</returns>
    internal static string FileText(TranscodeCandidate file) => string.Format(CultureInfo.CurrentCulture, Strings.Encode_CandidateCompact,
        Format.CandidateSize(file.SizeBytes), $"{file.FormatLabel} {file.VideoCodec}", Format.CandidateSize(file.Estimate.ExpectedSavingBytes),
        file.Estimate.SavingPercent(file.SizeBytes));
}

/// <summary>Formatting helpers of the Encode page.</summary>
internal static class Format
{
    /// <summary>Formats a duration as <c>1 h 52 min</c> or <c>12 min</c>.</summary>
    /// <param name="value">The duration.</param>
    /// <returns>The text.</returns>
    public static string Duration(TimeSpan value) =>
        value.TotalHours >= 1
            ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_HoursMinutes, (int)value.TotalHours, value.Minutes)
            : string.Format(CultureInfo.CurrentCulture, Strings.Encode_Minutes, Math.Max(1, (int)Math.Round(value.TotalMinutes)));

    /// <summary>Formats an elapsed time as a clock (<c>13:05</c> or <c>1:02:44</c>).</summary>
    /// <param name="value">The duration.</param>
    /// <returns>The text.</returns>
    public static string Clock(TimeSpan value) =>
        value.TotalHours >= 1 ? value.ToString(@"h\:mm\:ss", CultureInfo.CurrentCulture) : value.ToString(@"m\:ss", CultureInfo.CurrentCulture);

    /// <summary>Formats a candidate's size or saving: <c>1.51 GB</c> from a gigabyte, <c>106 MB</c> below (0.04 GB read as <c>0.0 GB</c>).</summary>
    /// <param name="bytes">The bytes.</param>
    /// <returns>The text.</returns>
    public static string CandidateSize(long bytes) =>
        bytes >= 1_000_000_000 ? string.Format(CultureInfo.CurrentCulture, "{0:0.00} GB", bytes / 1e9)
        : bytes >= 1_000_000 ? string.Format(CultureInfo.CurrentCulture, "{0:0} MB", bytes / 1e6)
        : string.Format(CultureInfo.CurrentCulture, "{0:0} kB", Math.Max(bytes, 0) / 1e3);

    /// <summary>Formats a size as <c>7.00 GB</c>, a small one as <c>6.5 MB</c> or <c>90 kB</c> (a subtitle track).</summary>
    /// <param name="bytes">The bytes.</param>
    /// <returns>The text.</returns>
    public static string Size(long bytes) =>
        bytes >= 100_000_000 ? string.Format(CultureInfo.CurrentCulture, "{0:0.00} GB", bytes / 1e9)
        : bytes >= 1_000_000 ? string.Format(CultureInfo.CurrentCulture, "{0:0.0} MB", bytes / 1e6)
        : string.Format(CultureInfo.CurrentCulture, "{0:0} kB", Math.Max(bytes, 0) / 1e3);
}
