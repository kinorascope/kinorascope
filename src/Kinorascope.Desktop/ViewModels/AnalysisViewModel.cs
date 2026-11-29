using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Jobs;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Jobs;
using Kinorascope.Desktop.Converters;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>
/// The Analysis page: new job with a pre-flight summary, the live monitor of the current job
/// (stage progress, throughput, ETA, quota pause with countdown, live log), pause / resume / cancel / retry failed, job
/// history and toasts on job events.
/// </summary>
public sealed partial class AnalysisViewModel : PageViewModel
{
    private const int LogLines = 300;

    private readonly UseCaseRunner _runner;
    private readonly JobRunner _jobs;
    private readonly ToastService _toasts;
    private readonly DialogService _dialogs;
    private readonly AiCapability _ai;
    private readonly ILogger<AnalysisViewModel> _logger;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _overviewDebounce = new() { Interval = TimeSpan.FromSeconds(2) };
    private int _planGeneration;
    private (AnalysisJobId JobId, JobStatus Status)? _lastStatus;
    private int _lastFailedCount;

    /// <summary>Initializes a new instance of the <see cref="AnalysisViewModel"/> class.</summary>
    /// <param name="runner">Use-case runner.</param>
    /// <param name="jobs">The job runner.</param>
    /// <param name="toasts">Toasts.</param>
    /// <param name="dialogs">Dialogs.</param>
    /// <param name="ai">AI availability.</param>
    /// <param name="logger">Logger.</param>
    public AnalysisViewModel(UseCaseRunner runner, JobRunner jobs, ToastService toasts, DialogService dialogs, AiCapability ai, ILogger<AnalysisViewModel> logger)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        _runner = runner;
        _jobs = jobs;
        _toasts = toasts;
        _dialogs = dialogs;
        _ai = ai;
        _logger = logger;
        _dispatcher = Dispatcher.CurrentDispatcher;

        ModelOptions =
        [
            new Option<string?>(null, Strings.Analysis_ModelLibrary),
            new Option<string?>("sonnet", "sonnet"),
            new Option<string?>("opus", "opus"),
        ];
        SamplingOptions =
        [
            new Option<SeriesSamplingMode?>(null, Strings.Analysis_SamplingLibrary),
            .. Enum.GetValues<SeriesSamplingMode>().Select(m => new Option<SeriesSamplingMode?>(m, DisplayFormat.Enum("SeriesSampling", m))),
        ];
        SelectedModel = ModelOptions[0];
        SelectedSampling = SamplingOptions[0];
        StageAi = ai.IsAvailable;
        ai.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AiCapability.IsAvailable))
            {
                StageAi = ai.IsAvailable;
                PreciseMode = PreciseMode && ai.IsAvailable;
            }
        };

        foreach (var line in jobs.RecentLog.Reverse())
        {
            Log.Add(new JobLogLine(line));
        }

        _clock.Tick += (_, _) => UpdateCountdown();
        _overviewDebounce.Tick += async (_, _) =>
        {
            _overviewDebounce.Stop();
            await LoadOverviewAsync().ConfigureAwait(true);
        };
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(IsBusy) or nameof(HasPlan))
            {
                OnPropertyChanged(nameof(CanCreate));
            }
        };
        jobs.Changed += (_, snapshot) => _dispatcher.InvokeAsync(() => OnSnapshot(snapshot));
        jobs.Logged += (_, entry) => _dispatcher.InvokeAsync(() => OnLogged(entry));
        if (jobs.Snapshot is { } current)
        {
            OnSnapshot(current);
        }
    }

    /// <summary>Gets whether Claude is connected (its actions are off without it).</summary>
    public AiCapability Ai => _ai;

    /// <summary>Gets the live log, newest first.</summary>
    public ObservableCollection<JobLogLine> Log { get; } = [];

    /// <summary>Gets the job history.</summary>
    public ObservableCollection<JobHistoryRow> History { get; } = [];

    /// <summary>Gets the failed items of the current job.</summary>
    public ObservableCollection<JobEntryRow> Failures { get; } = [];

    /// <summary>Gets the libraries offered as scope of a new job.</summary>
    public ObservableCollection<LibraryChoice> Libraries { get; } = [];

    /// <summary>Gets the model options of a new job.</summary>
    public IReadOnlyList<Option<string?>> ModelOptions { get; }

    /// <summary>Gets the series sampling options of a new job.</summary>
    public IReadOnlyList<Option<SeriesSamplingMode?>> SamplingOptions { get; }

    // ── Current job ────────────────────────────────────────────────────────────────────────

    /// <summary>Gets or sets the current job snapshot.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrent), nameof(HasNoCurrent))]
    public partial JobSnapshot? Current { get; set; }

    /// <summary>Gets a value indicating whether a current job exists.</summary>
    public bool HasCurrent => Current is not null;

    /// <summary>Gets a value indicating whether no current job exists.</summary>
    public bool HasNoCurrent => Current is null;

    /// <summary>Gets or sets the status text of the current job.</summary>
    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    /// <summary>Gets or sets the status badge brush.</summary>
    [ObservableProperty]
    public partial Brush StatusBrush { get; set; } = DisplayFormat.TierBrush(QualityTier.Standard);

    /// <summary>Gets or sets a value indicating whether the capture stage is shown.</summary>
    [ObservableProperty]
    public partial bool ShowCaptureStage { get; set; }

    /// <summary>Gets or sets a value indicating whether the AI stage is shown.</summary>
    [ObservableProperty]
    public partial bool ShowAiStage { get; set; }

    /// <summary>Gets or sets the capture progress (0–100).</summary>
    [ObservableProperty]
    public partial double CaptureProgress { get; set; }

    /// <summary>Gets or sets the capture progress text.</summary>
    [ObservableProperty]
    public partial string CaptureText { get; set; } = string.Empty;

    /// <summary>Gets or sets the AI progress (0–100; share of finished entries that went through the AI).</summary>
    [ObservableProperty]
    public partial double AiProgress { get; set; }

    /// <summary>Gets or sets the AI progress text.</summary>
    [ObservableProperty]
    public partial string AiText { get; set; } = string.Empty;

    /// <summary>Gets or sets the overall progress (0–100).</summary>
    [ObservableProperty]
    public partial double FinishedProgress { get; set; }

    /// <summary>Gets or sets the overall progress text.</summary>
    [ObservableProperty]
    public partial string FinishedText { get; set; } = string.Empty;

    /// <summary>Gets or sets the throughput text.</summary>
    [ObservableProperty]
    public partial string ThroughputText { get; set; } = string.Empty;

    /// <summary>Gets or sets the ETA text.</summary>
    [ObservableProperty]
    public partial string EtaText { get; set; } = string.Empty;

    /// <summary>Gets or sets the item the AI stage works on.</summary>
    [ObservableProperty]
    public partial string? CurrentItemText { get; set; }

    /// <summary>Gets or sets a value indicating whether the job waits for the quota.</summary>
    [ObservableProperty]
    public partial bool IsQuotaPaused { get; set; }

    /// <summary>Gets or sets the quota pause text with the countdown.</summary>
    [ObservableProperty]
    public partial string QuotaText { get; set; } = string.Empty;

    /// <summary>Gets or sets the reason of a user pause, error stop or cancellation.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReason))]
    public partial string? ReasonText { get; set; }

    /// <summary>Gets a value indicating whether a reason is shown.</summary>
    public bool HasReason => !string.IsNullOrEmpty(ReasonText);

    /// <summary>Gets or sets a value indicating whether the current job can be paused.</summary>
    [ObservableProperty]
    public partial bool CanPause { get; set; }

    /// <summary>Gets or sets a value indicating whether the current job can be resumed.</summary>
    [ObservableProperty]
    public partial bool CanResume { get; set; }

    /// <summary>Gets or sets a value indicating whether the current job can be cancelled.</summary>
    [ObservableProperty]
    public partial bool CanCancel { get; set; }

    /// <summary>Gets or sets a value indicating whether failed items can be retried.</summary>
    [ObservableProperty]
    public partial bool CanRetry { get; set; }

    /// <summary>Gets or sets a value indicating whether the current job has failed items.</summary>
    [ObservableProperty]
    public partial bool HasFailures { get; set; }

    // ── New job ────────────────────────────────────────────────────────────────────────────

    /// <summary>Gets or sets a value indicating whether the new-job panel is open.</summary>
    [ObservableProperty]
    public partial bool IsNewJobOpen { get; set; }

    /// <summary>Gets or sets the name of the new job.</summary>
    [ObservableProperty]
    public partial string JobName { get; set; } = string.Empty;

    /// <summary>Gets or sets the explicit items of the new job (catalogue selection), or <see langword="null"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(HasNoSelection), nameof(SelectionText), nameof(ShowSampling))]
    public partial IReadOnlyList<MediaItemId>? SelectionItems { get; set; }

    /// <summary>Gets or sets a value indicating whether the chosen items are a catalogue filter (series sampling applies) rather than a hand-picked selection.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSampling))]
    public partial bool SelectionIsFilter { get; set; }

    /// <summary>Gets a value indicating whether the series sampling option applies to the scope.</summary>
    public bool ShowSampling => SelectionItems is null || SelectionIsFilter;

    /// <summary>Gets a value indicating whether a job can be created now (a fresh plan and nothing running on the page).</summary>
    public bool CanCreate => HasPlan && !IsBusy;

    /// <summary>Gets a value indicating whether the new job uses a catalogue selection.</summary>
    public bool HasSelection => SelectionItems is not null;

    /// <summary>Gets a value indicating whether the new job uses libraries.</summary>
    public bool HasNoSelection => SelectionItems is null;

    /// <summary>Gets the scope text of a catalogue selection.</summary>
    public string SelectionText => string.Format(CultureInfo.CurrentCulture, Strings.Analysis_ScopeSelection, SelectionItems?.Count ?? 0);

    /// <summary>Gets or sets a value indicating whether the capture stage runs.</summary>
    [ObservableProperty]
    public partial bool StageCapture { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the AI stage runs.</summary>
    [ObservableProperty]
    public partial bool StageAi { get; set; }

    /// <summary>Gets or sets a value indicating whether already assessed items are skipped by the AI.</summary>
    [ObservableProperty]
    public partial bool SkipAssessed { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether frames are captured again.</summary>
    [ObservableProperty]
    public partial bool ForceReanalysis { get; set; }

    /// <summary>Gets or sets a value indicating whether Precise mode is on.</summary>
    [ObservableProperty]
    public partial bool PreciseMode { get; set; }

    /// <summary>Gets or sets the model override.</summary>
    [ObservableProperty]
    public partial Option<string?> SelectedModel { get; set; }

    /// <summary>Gets or sets the series sampling override.</summary>
    [ObservableProperty]
    public partial Option<SeriesSamplingMode?> SelectedSampling { get; set; }

    /// <summary>Gets or sets the validation or creation error of the new job.</summary>
    [ObservableProperty]
    public partial string? NewJobError { get; set; }

    /// <summary>Gets or sets a value indicating whether a pre-flight plan is shown.</summary>
    [ObservableProperty]
    public partial bool HasPlan { get; set; }

    /// <summary>Gets or sets the plan line: items.</summary>
    [ObservableProperty]
    public partial string PlanItemsText { get; set; } = string.Empty;

    /// <summary>Gets or sets the plan line: capture.</summary>
    [ObservableProperty]
    public partial string PlanCaptureText { get; set; } = string.Empty;

    /// <summary>Gets or sets the plan line: AI.</summary>
    [ObservableProperty]
    public partial string PlanAiText { get; set; } = string.Empty;

    /// <summary>Gets or sets the plan line: quota.</summary>
    [ObservableProperty]
    public partial string PlanQuotaText { get; set; } = string.Empty;

    /// <summary>Gets or sets the plan line: duration.</summary>
    [ObservableProperty]
    public partial string PlanDurationText { get; set; } = string.Empty;

    /// <inheritdoc />
    public override async Task ActivateAsync()
    {
        await LoadOverviewAsync().ConfigureAwait(true);
        if (Libraries.Count == 0)
        {
            await LoadLibrariesAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Opens the new-job panel for items chosen in the catalogue (called by the navigator).</summary>
    /// <param name="items">The items.</param>
    /// <param name="isFilter"><see langword="true"/> when the items are the rows of a catalogue filter (series sampling applies).</param>
    public void PrepareSelection(IReadOnlyList<MediaItemId> items, bool isFilter)
    {
        ArgumentNullException.ThrowIfNull(items);
        ResetPlan();
        SelectionIsFilter = isFilter;
        SelectionItems = items.Distinct().ToList();
        JobName = string.Format(CultureInfo.CurrentCulture, Strings.Analysis_SelectionJobName, SelectionItems.Count);
        NewJobError = null;
        HasPlan = false;
        IsNewJobOpen = true;
    }

    /// <summary>Formats a time span compactly (e.g. "2 d 3 h", "3 h 12 min", "45 s").</summary>
    /// <param name="span">The span.</param>
    /// <returns>The text.</returns>
    public static string FormatSpan(TimeSpan span)
    {
        var culture = CultureInfo.CurrentCulture;
        if (span < TimeSpan.Zero)
        {
            span = TimeSpan.Zero;
        }

        return span.TotalDays >= 1 ? string.Create(culture, $"{(int)span.TotalDays} d {span.Hours} h")
            : span.TotalHours >= 1 ? string.Create(culture, $"{(int)span.TotalHours} h {span.Minutes} min")
            : span.TotalMinutes >= 1 ? string.Create(culture, $"{(int)span.TotalMinutes} min")
            : string.Create(culture, $"{span.Seconds} s");
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        await LoadOverviewAsync().ConfigureAwait(true);
        await LoadLibrariesAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task NewJobAsync()
    {
        ResetPlan();
        SelectionItems = null;
        NewJobError = null;
        await LoadLibrariesAsync().ConfigureAwait(true);
        JobName = DefaultJobName();
        IsNewJobOpen = true;
    }

    [RelayCommand]
    private void CloseNewJob()
    {
        IsNewJobOpen = false;
        SelectionItems = null;
        HasPlan = false;
        NewJobError = null;
    }

    [RelayCommand]
    private void ClearSelection()
    {
        ResetPlan();
        SelectionItems = null;
        JobName = DefaultJobName();
    }

    [RelayCommand]
    private async Task PlanAsync()
    {
        var request = BuildRequest();
        if (request is null)
        {
            return;
        }

        IsBusy = true;
        var generation = ++_planGeneration;
        try
        {
            var plan = await _runner.RunAsync<PlanJobHandler, JobPlan>(h => Task.Run(() => h.HandleAsync(request, CancellationToken.None))).ConfigureAwait(true);

            // An option changed while the plan was computed: the summary would describe a different job.
            if (generation == _planGeneration)
            {
                ShowPlan(plan);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Planning the job failed");
            NewJobError = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private Task CreateAndStartAsync() => CreateAsync(start: true);

    [RelayCommand]
    private Task CreateOnlyAsync() => CreateAsync(start: false);

    [RelayCommand]
    private async Task PauseAsync()
    {
        if (Current is not { } job)
        {
            return;
        }

        await RunJobActionAsync(() => _jobs.PauseJobAsync(job.JobId, CancellationToken.None)).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task ResumeAsync()
    {
        if (Current is not { } job)
        {
            return;
        }

        await RunJobActionAsync(() => _jobs.StartAsync(job.JobId, CancellationToken.None)).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task CancelJobAsync()
    {
        if (Current is not { } job)
        {
            return;
        }

        var confirmed = await _dialogs.ConfirmAsync(Strings.Analysis_ConfirmCancelTitle,
            string.Format(CultureInfo.CurrentCulture, Strings.Analysis_ConfirmCancel, job.Name),
            Strings.Analysis_ConfirmCancelYes, Strings.Analysis_ConfirmCancelNo).ConfigureAwait(true);

        // The job may have finished while the dialog was open; a finished job is never turned into a cancelled one.
        if (confirmed && Current?.JobId == job.JobId && CanCancel)
        {
            await RunJobActionAsync(() => _jobs.CancelAsync(job.JobId, CancellationToken.None)).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task RetryFailedAsync()
    {
        if (Current is not { } job)
        {
            return;
        }

        var count = 0;
        await RunJobActionAsync(async () => count = await _jobs.RetryFailedAsync(job.JobId, CancellationToken.None).ConfigureAwait(true)).ConfigureAwait(true);
        if (count > 0)
        {
            _toasts.Show(ToastKind.Info, job.Name, string.Format(CultureInfo.CurrentCulture, Strings.Analysis_ToastRetry, count));
        }
    }

    partial void OnStageCaptureChanged(bool value) => ResetPlan();

    partial void OnStageAiChanged(bool value) => ResetPlan();

    partial void OnSkipAssessedChanged(bool value) => ResetPlan();

    partial void OnForceReanalysisChanged(bool value) => ResetPlan();

    partial void OnSelectedSamplingChanged(Option<SeriesSamplingMode?> value) => ResetPlan();

    private void ResetPlan()
    {
        _planGeneration++;
        HasPlan = false;
    }

    private async Task CreateAsync(bool start)
    {
        var request = BuildRequest();
        if (request is null)
        {
            return;
        }

        if (!HasPlan)
        {
            NewJobError = Strings.Analysis_PlanNeeded;
            return;
        }

        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _runner.RunAsync<CreateJobHandler, Result<(AnalysisJobId JobId, JobPlan Plan)>>(h =>
                Task.Run(() => h.HandleAsync(request, CancellationToken.None))).ConfigureAwait(true);
            if (result.IsFailure)
            {
                NewJobError = result.Error!.Code switch
                {
                    CreateJobHandler.AnotherJobOpenCode => string.Format(CultureInfo.CurrentCulture, Strings.Analysis_AnotherJobOpen, result.Error.Message),
                    CreateJobHandler.EmptyScopeCode => Strings.Analysis_PlanEmpty,
                    _ => result.Error.Message,
                };
                return;
            }

            IsNewJobOpen = false;
            SelectionItems = null;
            HasPlan = false;
            if (start)
            {
                await _jobs.StartAsync(result.Value.JobId, CancellationToken.None).ConfigureAwait(true);
            }

            await LoadOverviewAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Creating the job failed");
            NewJobError = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private JobRequest? BuildRequest()
    {
        NewJobError = null;
        var stages = (StageCapture ? JobStages.Capture | JobStages.Probe : JobStages.None) | (StageAi && _ai.IsAvailable ? JobStages.Ai : JobStages.None);
        if (stages == JobStages.None)
        {
            NewJobError = Strings.Analysis_NoStage;
            return null;
        }

        var libraryIds = Libraries.Where(l => l.IsSelected).Select(l => l.Id).ToList();
        if (SelectionItems is null && libraryIds.Count == 0)
        {
            NewJobError = Strings.Analysis_NoScope;
            return null;
        }

        var name = string.IsNullOrWhiteSpace(JobName) ? DefaultJobName() : JobName.Trim();
        return new JobRequest(
            name, libraryIds, SelectionItems, stages | JobStages.Score,
            new JobOptions(SkipAssessed, ForceReanalysis, PreciseMode, SelectedModel?.Value),
            SelectedSampling?.Value,
            ApplySampling: SelectionItems is not null && SelectionIsFilter);
    }

    private void ShowPlan(JobPlan plan)
    {
        var culture = CultureInfo.CurrentCulture;
        PlanItemsText = string.Format(culture, Strings.Analysis_PlanItemsLine, plan.Items.Count, plan.NotSampled);
        PlanCaptureText = string.Format(culture, Strings.Analysis_PlanCaptureLine, plan.NeedCapture, DisplayFormat.Size(plan.EstimatedFrameBytes));
        PlanAiText = string.Format(culture, Strings.Analysis_PlanAiLine, plan.AiCandidates, plan.AlreadyAssessed)
                     + (plan.WithoutFrames > 0 ? " " + string.Format(culture, Strings.Analysis_PlanWithoutFrames, plan.WithoutFrames) : string.Empty);
        var quota = string.Format(culture, Strings.Analysis_PlanQuotaLine, plan.FiveHourWindowsNeeded, plan.WeeklyPointsNeeded * 100,
            plan.WeeklyHeadroom * 100, plan.CostIsMeasured ? Strings.Analysis_PlanMeasured : Strings.Analysis_PlanDefault);
        var api = string.Format(culture, Strings.Analysis_PlanApiLine, SettingsViewModel.FormatSpending(plan.ApiCostEstimateUsd, dollars: true));
        PlanQuotaText = (_ai.HasPlanLimits, _ai.IsApiReady) switch
        {
            (true, true) => quota + Environment.NewLine + api,
            (false, true) => api,
            _ => quota,
        };
        PlanDurationText = FormatSpan(plan.EstimatedDuration);
        HasPlan = plan.Items.Count > 0;
        if (plan.Items.Count == 0)
        {
            NewJobError = Strings.Analysis_PlanEmpty;
        }
    }

    private string DefaultJobName()
    {
        var selected = Libraries.Where(l => l.IsSelected).Select(l => l.Name).ToList();
        var scope = selected.Count == 0 ? Strings.Common_All : string.Join(" + ", selected);
        return string.Format(CultureInfo.CurrentCulture, Strings.Analysis_LibraryJobName, scope);
    }

    private async Task RunJobActionAsync(Func<Task> action)
    {
        IsBusy = true;
        try
        {
            await Task.Run(action).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Job action failed");
            _toasts.Show(ToastKind.Error, Strings.Common_Error, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }

        await LoadOverviewAsync().ConfigureAwait(true);
    }

    private async Task LoadOverviewAsync()
    {
        try
        {
            var overview = await _runner.RunAsync<GetJobOverviewHandler, JobOverview>(h => Task.Run(() => h.HandleAsync(CancellationToken.None))).ConfigureAwait(true);
            if (overview.Current is { } current)
            {
                OnSnapshot(current, toast: false);
            }
            else
            {
                Current = null;
            }

            History.Clear();
            foreach (var line in overview.History)
            {
                History.Add(new JobHistoryRow(line));
            }

            Failures.Clear();
            foreach (var entry in overview.Failures)
            {
                Failures.Add(new JobEntryRow(entry));
            }

            _lastFailedCount = overview.Current?.Failed ?? 0;
            HasFailures = Failures.Count > 0;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Loading the job overview failed");
            _toasts.Show(ToastKind.Error, Strings.Analysis_Title, ex.Message);
        }
    }

    private async Task LoadLibrariesAsync()
    {
        try
        {
            var summaries = await _runner.RunAsync<GetLibrarySummariesHandler, IReadOnlyList<LibrarySummary>>(h => h.HandleAsync(CancellationToken.None)).ConfigureAwait(true);
            var selected = Libraries.Where(l => l.IsSelected).Select(l => l.Id).ToHashSet();
            var first = Libraries.Count == 0;
            Libraries.Clear();
            foreach (var summary in summaries.Where(s => s.IsEnabled))
            {
                var choice = new LibraryChoice(summary)
                {
                    // First time: pre-select the DivX-like (SD) libraries — the main hunting ground for CAM/TS rips.
                    IsSelected = first ? summary.ScoringProfile == ScoringProfile.StandardDefinition : selected.Contains(summary.Id),
                };
                choice.PropertyChanged += (_, _) => ResetPlan();
                Libraries.Add(choice);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Loading the libraries failed");
        }
    }

    private void OnSnapshot(JobSnapshot snapshot) => OnSnapshot(snapshot, toast: true);

    private void OnSnapshot(JobSnapshot snapshot, bool toast)
    {
        var culture = CultureInfo.CurrentCulture;
        Current = snapshot;
        StatusText = DisplayFormat.Enum("JobStatus", snapshot.Status);
        StatusBrush = StatusBrushOf(snapshot.Status);

        ShowCaptureStage = snapshot.Stages.HasFlag(JobStages.Capture);
        ShowAiStage = snapshot.Stages.HasFlag(JobStages.Ai);
        var total = Math.Max(1, snapshot.Total);
        CaptureProgress = 100.0 * snapshot.Captured / total;
        CaptureText = string.Format(culture, Strings.Analysis_StageLine, snapshot.Captured, snapshot.Total);
        AiProgress = 100.0 * snapshot.Assessed / total;
        AiText = string.Format(culture, Strings.Analysis_StageLine, snapshot.Assessed, snapshot.Total);
        FinishedProgress = 100.0 * snapshot.Finished / total;
        FinishedText = string.Format(culture, Strings.Analysis_FinishedLine, snapshot.Finished, snapshot.Total, snapshot.Done, snapshot.Failed, snapshot.Skipped);
        ThroughputText = string.Format(culture, Strings.Analysis_ThroughputLine, Rate(snapshot.CaptureItemsPerMinute), Rate(snapshot.AiItemsPerMinute),
            Rate(snapshot.FinishedItemsPerMinute));
        EtaText = snapshot.IsRunning
            ? snapshot.EstimatedRemaining is { } eta ? string.Format(culture, Strings.Analysis_EtaLine, FormatSpan(eta)) : Strings.Analysis_EtaUnknown
            : Strings.Common_None;
        CurrentItemText = snapshot.IsRunning ? snapshot.CurrentItem : null;

        IsQuotaPaused = snapshot.Status == JobStatus.PausedByQuota;
        ReasonText = snapshot.Status is JobStatus.Paused or JobStatus.Failed or JobStatus.Cancelled ? snapshot.StatusReason
            : snapshot is { Status: JobStatus.Running, IsRunning: false } && _jobs.IsLockedByAnotherProcess ? Strings.Analysis_RunningElsewhere
            : null;
        UpdateCountdown();
        if (IsQuotaPaused)
        {
            _clock.Start();
        }
        else
        {
            _clock.Stop();
        }

        // A job that another process runs is controlled there (the actions would be refused); its progress arrives with the tick.
        var elsewhere = !snapshot.IsRunning && _jobs.IsLockedByAnotherProcess;
        var open = snapshot.IsOpen && !elsewhere;
        CanPause = open && (snapshot.IsRunning || snapshot.Status is JobStatus.PausedByQuota or JobStatus.Pending);
        CanResume = open && !snapshot.IsRunning && !_jobs.IsRunning && snapshot.Status is JobStatus.Paused or JobStatus.PausedByQuota or JobStatus.Pending;
        CanCancel = open;
        CanRetry = !elsewhere && !_jobs.IsRunning && snapshot.Failed > 0 && snapshot.Status is not (JobStatus.Cancelled or JobStatus.Failed);

        var previous = _lastStatus;
        _lastStatus = (snapshot.JobId, snapshot.Status);
        var statusChanged = previous is null || previous.Value.JobId != snapshot.JobId || previous.Value.Status != snapshot.Status;
        if ((statusChanged || snapshot.Failed != _lastFailedCount) && toast)
        {
            // Throttle (not debounce): a steady stream of snapshots must not postpone the refresh forever.
            _lastFailedCount = snapshot.Failed;
            if (!_overviewDebounce.IsEnabled)
            {
                _overviewDebounce.Start();
            }
        }

        if (toast && statusChanged && previous is { } before && before.JobId == snapshot.JobId)
        {
            ToastFor(snapshot);
        }
    }

    private void ToastFor(JobSnapshot snapshot)
    {
        var culture = CultureInfo.CurrentCulture;
        switch (snapshot.Status)
        {
            case JobStatus.Running:
                _toasts.Show(ToastKind.Info, Strings.Analysis_ToastStarted, snapshot.Name);
                break;
            case JobStatus.Completed:
                _toasts.Show(snapshot.Failed > 0 ? ToastKind.Warning : ToastKind.Success, Strings.Analysis_ToastCompleted,
                    string.Format(culture, Strings.Analysis_ToastCompletedLine, snapshot.Name, snapshot.Done, snapshot.Failed));
                break;
            case JobStatus.PausedByQuota:
                _toasts.Show(ToastKind.Warning, Strings.Analysis_ToastQuota, QuotaText);
                break;
            case JobStatus.Paused when snapshot.StatusReason == AnalysisJob.UserPauseReason:
                _toasts.Show(ToastKind.Info, Strings.Analysis_ToastPaused, snapshot.Name);
                break;
            case JobStatus.Paused:
                _toasts.Show(ToastKind.Error, Strings.Analysis_ToastStopped, snapshot.StatusReason ?? snapshot.Name);
                break;
            case JobStatus.Cancelled:
                _toasts.Show(ToastKind.Info, Strings.Analysis_ToastCancelled, snapshot.Name);
                break;
        }
    }

    private void OnLogged(JobLogEntry entry)
    {
        Log.Insert(0, new JobLogLine(entry));
        while (Log.Count > LogLines)
        {
            Log.RemoveAt(Log.Count - 1);
        }
    }

    private void UpdateCountdown()
    {
        if (Current is not { Status: JobStatus.PausedByQuota } job)
        {
            QuotaText = string.Empty;
            return;
        }

        var reason = job.StatusReason ?? Strings.Analysis_QuotaPause;
        if (job.ResumeAtUtc is { } resumeAt && resumeAt > DateTime.UtcNow)
        {
            QuotaText = string.Format(CultureInfo.CurrentCulture, Strings.Analysis_QuotaPauseLine, reason, resumeAt.ToLocalTime(), FormatSpan(resumeAt - DateTime.UtcNow));
        }
        else
        {
            QuotaText = string.Format(CultureInfo.CurrentCulture, Strings.Analysis_QuotaPauseDue, reason);
        }

        if (job.IsRunning)
        {
            QuotaText += " " + Strings.Analysis_CaptureAheadNote;
        }
    }

    private static string Rate(double? perMinute) =>
        perMinute is { } rate ? rate.ToString("0.0", CultureInfo.CurrentCulture) : Strings.Common_None;

    private static Brush StatusBrushOf(JobStatus status) => status switch
    {
        JobStatus.Running => DisplayFormat.TierBrush(QualityTier.Excellent),
        JobStatus.Completed => DisplayFormat.TierBrush(QualityTier.Good),
        JobStatus.PausedByQuota => DisplayFormat.TierBrush(QualityTier.Poor),
        JobStatus.Failed => DisplayFormat.TierBrush(QualityTier.Bad),
        _ => DisplayFormat.TierBrush(QualityTier.Standard),
    };
}

/// <summary>A library offered as scope of a new job.</summary>
public sealed partial class LibraryChoice : ObservableObject
{
    /// <summary>Initializes a new instance of the <see cref="LibraryChoice"/> class.</summary>
    /// <param name="summary">The library summary.</param>
    public LibraryChoice(LibrarySummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        Id = summary.Id;
        Name = summary.Name;
        Text = string.Format(CultureInfo.CurrentCulture, Strings.Analysis_LibraryLine, summary.Name, summary.ItemCount, summary.AnalyzedCount, summary.AssessedCount);
    }

    /// <summary>Gets the library id.</summary>
    public LibraryId Id { get; }

    /// <summary>Gets the library name.</summary>
    public string Name { get; }

    /// <summary>Gets the display text with counts.</summary>
    public string Text { get; }

    /// <summary>Gets or sets a value indicating whether the library is in scope.</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>One live-log line.</summary>
/// <param name="Entry">The entry.</param>
public sealed record JobLogLine(JobLogEntry Entry)
{
    /// <summary>Gets the local time.</summary>
    public string Time => Entry.AtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);

    /// <summary>Gets the glyph (Segoe Fluent Icons).</summary>
    public string Glyph => Entry.Kind switch
    {
        JobLogKind.Flagged => "",
        JobLogKind.Failed => "",
        JobLogKind.Job => "",
        _ => "",
    };

    /// <summary>Gets the glyph brush.</summary>
    public Brush Brush => Entry.Kind switch
    {
        JobLogKind.Flagged => DisplayFormat.TierBrush(QualityTier.Poor),
        JobLogKind.Failed => DisplayFormat.TierBrush(QualityTier.Bad),
        JobLogKind.Job => DisplayFormat.TierBrush(QualityTier.Excellent),
        _ => DisplayFormat.TierBrush(QualityTier.Good),
    };
}

/// <summary>One job of the history list.</summary>
/// <param name="Line">The history line.</param>
public sealed record JobHistoryRow(JobHistoryLine Line)
{
    /// <summary>Gets the local creation time.</summary>
    public string Created => Line.CreatedAtUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    /// <summary>Gets the status text.</summary>
    public string Status => DisplayFormat.Enum("JobStatus", Line.Status);

    /// <summary>Gets the progress text.</summary>
    public string Progress => string.Format(CultureInfo.CurrentCulture, Strings.Analysis_HistoryProgress, Line.Done + Line.Failed + Line.Skipped, Line.Total, Line.Failed);
}

/// <summary>One failed (or otherwise listed) queue entry.</summary>
/// <param name="Line">The entry line.</param>
public sealed record JobEntryRow(JobEntryLine Line)
{
    /// <summary>Gets the local time of the last change.</summary>
    public string When => Line.UpdatedAtUtc?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) ?? Strings.Common_None;
}
