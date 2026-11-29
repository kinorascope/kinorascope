using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Collection;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Application.Reports;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Transcoding;
using Kinorascope.Application.Usage;
using Kinorascope.Infrastructure.Configuration;
using Kinorascope.Infrastructure.FileSystem;
using Kinorascope.Infrastructure.Logging;
using Kinorascope.Infrastructure.Media;
using Kinorascope.Desktop.Resources;
using Kinorascope.Domain.Common;
using Kinorascope.Desktop.Services;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>Settings page: edits a copy of <see cref="AppSettings"/>; Save validates and persists it.</summary>
public sealed partial class SettingsViewModel : PageViewModel
{
    private readonly ThemeService _theme;
    private readonly ISettingsStore _store;
    private readonly IDataFolder _dataFolder;
    private readonly IReadOnlyLibraryGuard _guard;
    private readonly GuardedFileSystem _fileSystem;
    private readonly FfmpegToolLocator _ffmpeg;
    private readonly DialogService _dialogs;
    private readonly ToastService _toasts;
    private readonly ActivityBoard _activities;
    private readonly UseCaseRunner _runner;
    private readonly AiCapability _ai;
    private readonly MissingItemsRemoval _removal;
    private readonly ISecretProtector _secrets;
    private readonly IHelperToolCatalog _tools;
    private readonly DataChangeHub _changes;
    private readonly ILogger<SettingsViewModel> _logger;

    private readonly BitrateRemoval _bitrateRemoval;

    /// <summary>Gets how fine a new bitrate graph is kept.</summary>
    public IReadOnlyList<Kinorascope.Domain.Bitrate.BitrateDetail> BitrateDetailChoices { get; } =
        [Kinorascope.Domain.Bitrate.BitrateDetail.PerSecond, Kinorascope.Domain.Bitrate.BitrateDetail.PerFrame];

    /// <summary>Gets the bitrate graphs' storage.</summary>
    [ObservableProperty]
    public partial string BitrateStoredText { get; set; } = string.Empty;

    /// <summary>Initializes a new instance of the <see cref="SettingsViewModel"/> class.</summary>
    /// <param name="store">Settings store.</param>
    /// <param name="dataFolder">Data folder.</param>
    /// <param name="guard">Read-only guard (the data folder must not be inside a library).</param>
    /// <param name="fileSystem">Guarded file system (writes bootstrap.json).</param>
    /// <param name="ffmpeg">FFmpeg locator.</param>
    /// <param name="dialogs">Dialogs.</param>
    /// <param name="toasts">Toasts.</param>
    /// <param name="activities">What runs now (the notification-area panel).</param>
    /// <param name="runner">Use-case runner.</param>
    /// <param name="ai">AI availability.</param>
    /// <param name="removal">The confirmed removal of missing items.</param>
    /// <param name="secrets">Secret protector (TMDB key).</param>
    /// <param name="tools">Helper tools of the encoder.</param>
    /// <param name="changes">Tells the other pages when a rescore changed the scores.</param>
    /// <param name="theme">The theme (changes at once).</param>
    /// <param name="logger">Logger.</param>
    /// <param name="bitrateRemoval">The confirmed removal of outdated bitrate graphs.</param>
    /// <param name="edition">The edition: settings of services it did not build in are hidden.</param>
    /// <param name="registry">The online services: their switches, order and what works.</param>
    public SettingsViewModel(
        ISettingsStore store,
        IDataFolder dataFolder,
        IReadOnlyLibraryGuard guard,
        GuardedFileSystem fileSystem,
        FfmpegToolLocator ffmpeg,
        DialogService dialogs,
        ToastService toasts, ActivityBoard activities,
        UseCaseRunner runner,
        AiCapability ai,
        MissingItemsRemoval removal,
        ISecretProtector secrets,
        IHelperToolCatalog tools,
        DataChangeHub changes,
        ThemeService theme,
        ILogger<SettingsViewModel> logger,
        BitrateRemoval bitrateRemoval,
        EditionInfo edition,
        OnlineServiceRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(edition);
        ShowsClaudeSettings = edition.Offers(AppFeature.AiVerdicts);
        ShowsTmdbSettings = edition.Has(ServiceId.Tmdb);
        ShowsClaudeCodeSettings = edition.Has(ServiceId.ClaudeCode);
        _bitrateRemoval = bitrateRemoval;
        _changes = changes;
        _theme = theme;
        // The rail's switch changes the theme too: the choice shown here follows it.
        theme.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ThemeService.Choice))
            {
                Settings.General.Theme = theme.Choice;
                OnPropertyChanged(nameof(Theme));
            }
        };
        _store = store;
        _dataFolder = dataFolder;
        _guard = guard;
        _fileSystem = fileSystem;
        _ffmpeg = ffmpeg;
        _dialogs = dialogs;
        _toasts = toasts;
        _activities = activities;
        _runner = runner;
        _ai = ai;
        _removal = removal;
        _secrets = secrets;
        _tools = tools;
        _logger = logger;
        Settings = Clone(store.Current);
        DataFolder = dataFolder.Root;
        UpdateTmdbKeyStatus();
        ResetApi();
        InitializeServices(registry);
    }

    /// <summary>Gets a value indicating whether the edition can judge pictures with an AI (the Claude &amp; quota tab).</summary>
    public bool ShowsClaudeSettings { get; }

    /// <summary>Gets a value indicating whether TMDB is built in (its key, language and notice on the Online services tab).</summary>
    public bool ShowsTmdbSettings { get; }

    /// <summary>Gets the theme choices.</summary>
    public IReadOnlyList<ThemeChoice> Themes { get; } = Enum.GetValues<ThemeChoice>();

    /// <summary>Gets or sets the theme: shown and stored at once, not with <em>Save</em> (the rail's switch changes it too).</summary>
    public ThemeChoice Theme
    {
        get => _theme.Choice;
        set
        {
            if (value != _theme.Choice)
            {
                _ = ChooseThemeAsync(value);
            }
        }
    }

    /// <summary>Gets the log level options.</summary>
    public IReadOnlyList<string> LogLevels { get; } = ["Trace", "Debug", "Info", "Warn", "Error", "Fatal"];

    /// <summary>Gets the model options.</summary>
    public IReadOnlyList<string> Models { get; } = ["sonnet", "opus", "haiku"];

    /// <summary>Gets the effort options.</summary>
    public IReadOnlyList<string> Efforts { get; } = ["low", "medium", "high"];

    /// <summary>Gets the image transport options.</summary>
    public IReadOnlyList<string> Transports { get; } = ["Base64StreamJson", "FilePathReadTool"];

    /// <summary>Gets whether Claude is connected (its actions are off without it).</summary>
    public AiCapability Ai => _ai;

    /// <summary>Gets or sets the edited copy of the settings.</summary>
    [ObservableProperty]
    public partial AppSettings Settings { get; set; }

    /// <summary>Gets or sets the data folder.</summary>
    [ObservableProperty]
    public partial string DataFolder { get; set; }

    /// <summary>Gets or sets the FFmpeg status text.</summary>
    [ObservableProperty]
    public partial string FfmpegStatus { get; set; } = string.Empty;

    /// <summary>Gets or sets the FFprobe status text.</summary>
    [ObservableProperty]
    public partial string FfprobeStatus { get; set; } = string.Empty;

    /// <summary>Gets or sets the tier bounds as text (5 comma-separated tenths).</summary>
    [ObservableProperty]
    public partial string TierBoundsText { get; set; } = string.Empty;

    /// <summary>Gets or sets the Claude health report text.</summary>
    [ObservableProperty]
    public partial string HealthText { get; set; } = string.Empty;

    /// <summary>Gets or sets a newly typed TMDB key, or the stored one while it is shown (encrypted on Save).</summary>
    [ObservableProperty]
    public partial string TmdbKeyInput { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the TMDB key is shown in plain text (the eye button).</summary>
    [ObservableProperty]
    public partial bool IsTmdbKeyShown { get; set; }

    /// <summary>Gets or sets the TMDB key status line.</summary>
    [ObservableProperty]
    public partial string TmdbKeyStatus { get; set; } = string.Empty;

    /// <summary>Gets or sets the result of the TMDB key test.</summary>
    [ObservableProperty]
    public partial string TmdbTestText { get; set; } = string.Empty;

    /// <summary>Gets the storage lines (Storage tab).</summary>
    public ObservableCollection<StorageRow> Storage { get; } = [];

    /// <summary>Gets or sets the storage total line.</summary>
    [ObservableProperty]
    public partial string StorageTotalText { get; set; } = string.Empty;

    /// <summary>Gets or sets the temporary files line: their size and how much of it can be removed.</summary>
    [ObservableProperty]
    public partial string TempFilesText { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether a storage or rescore operation runs.</summary>
    [ObservableProperty]
    public partial bool IsMaintenanceRunning { get; set; }

    /// <inheritdoc />
    public override async Task ActivateAsync()
    {
        Reload();
        await RefreshStorageAsync().ConfigureAwait(true);
        await RefreshToolsAsync().ConfigureAwait(true);
        await RefreshTuningAsync().ConfigureAwait(true);
        await RefreshApiSpendingAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private void Reload()
    {
        Settings = Clone(_store.Current);
        TierBoundsText = string.Join(", ", Settings.Scoring.TierBoundsTenths);
        TmdbKeyInput = string.Empty;
        IsTmdbKeyShown = false;
        TmdbTestText = string.Empty;
        UpdateTmdbKeyStatus();
        ResetApi();
        FillServices();
        DetectTools();
    }

    partial void OnTmdbKeyInputChanged(string value) => UpdateTmdbKeyStatus();

    /// <summary>
    /// Shows or hides the TMDB key (the password box's own button shows nothing, because a stored key is not in the box): shown, the box holds what was typed or, when nothing was, the stored key decrypted for this Windows user.
    /// </summary>
    [RelayCommand]
    private void ShowTmdbKey()
    {
        IsTmdbKeyShown = !IsTmdbKeyShown;
        if (IsTmdbKeyShown && string.IsNullOrWhiteSpace(TmdbKeyInput) && _secrets.Unprotect(Settings.Metadata.TmdbKeyProtected) is { Length: > 0 } stored)
        {
            TmdbKeyInput = stored;
        }
    }

    private void UpdateTmdbKeyStatus() => TmdbKeyStatus =
        !string.IsNullOrWhiteSpace(TmdbKeyInput) && TmdbKeyInput.Trim() != _secrets.Unprotect(Settings.Metadata.TmdbKeyProtected) ? Strings.Settings_TmdbKeyNew
        : Settings.Metadata.TmdbKeyProtected is not null ? Strings.Settings_TmdbKeyStored
        : _store.Current.Metadata.TmdbKeyProtected is not null ? Strings.Settings_TmdbKeyRemoved
        : Strings.Settings_TmdbKeyNone;

    /// <summary>Removes the stored TMDB key from the edited settings (takes effect on Save).</summary>
    [RelayCommand]
    private void RemoveTmdbKey()
    {
        Settings.Metadata.TmdbKeyProtected = null;
        TmdbKeyInput = string.Empty;
        IsTmdbKeyShown = false;
        UpdateTmdbKeyStatus();
    }

    /// <summary>Gets or sets the result of the Plex test.</summary>
    [ObservableProperty]
    public partial string PlexTestText { get; set; } = string.Empty;

    /// <summary>Reads Plex's database (the typed path, or the one found automatically) and says what it holds — nothing is changed.</summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task TestPlexAsync()
    {
        PlexTestText = Strings.Common_Working;
        var path = Settings.Metadata.PlexDatabasePath;
        var read = await _runner.RunAsync<Application.Collection.IMediaServerLibrary, Application.Collection.MediaServerRead>(h =>
            Task.Run(() => h.ReadFilmsAsync(path, CancellationToken.None))).ConfigureAwait(true);
        PlexTestText = read.Status switch
        {
            Application.Collection.MediaServerReadStatus.Read => string.Format(CultureInfo.CurrentCulture, Strings.Settings_PlexFound, read.Location, read.Films.Count, read.WithTmdbId),
            Application.Collection.MediaServerReadStatus.Failed => string.Format(CultureInfo.CurrentCulture, Strings.Settings_PlexFailed, read.Location, read.Message),
            _ => string.Format(CultureInfo.CurrentCulture, Strings.Settings_PlexNotFound, read.Location is null ? string.Empty : $" ({read.Location})"),
        };
    }

    /// <summary>Tests the typed key (or the stored one) with one small TMDB call.</summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task TestTmdbAsync()
    {
        TmdbTestText = Strings.Common_Working;
        var candidate = string.IsNullOrWhiteSpace(TmdbKeyInput) ? _secrets.Unprotect(Settings.Metadata.TmdbKeyProtected) : TmdbKeyInput.Trim();
        var result = await _runner.RunAsync<TestMetadataConnectionHandler, Result<string>>(h =>
            Task.Run(() => h.HandleAsync(candidate, CancellationToken.None))).ConfigureAwait(true);
        TmdbTestText = result.IsSuccess ? result.Value : result.Error!.Message;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        try
        {
            Settings.Scoring.TierBoundsTenths = TierBoundsText
                .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
                .Select(t => int.Parse(t, NumberStyles.Integer, CultureInfo.InvariantCulture))
                .ToArray();
            if (!string.IsNullOrWhiteSpace(TmdbKeyInput))
            {
                // The key is only ever stored encrypted for this Windows user.
                Settings.Metadata.TmdbKeyProtected = _secrets.Protect(TmdbKeyInput.Trim());
                TmdbKeyInput = string.Empty;
                IsTmdbKeyShown = false;
            }

            TakeTypedApiKey();
            Settings.General.Theme = _store.Current.General.Theme;

            // The consent is stored at once by its own buttons and the question; the edited copy may be older.
            Settings.Claude.FramesConsentUtc = _store.Current.Claude.FramesConsentUtc;
            Settings.Claude.FramesConsentDeclined = _store.Current.Claude.FramesConsentDeclined;
            JsonSettingsStore.Validate(Settings);
            var cliPathChanged = !string.Equals(_store.Current.Claude.CliPathOverride ?? string.Empty, Settings.Claude.CliPathOverride ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            var aiSwitched = _registry is { } registry &&
                             (registry.State(AppFeature.AiVerdicts, _store.Current) != registry.State(AppFeature.AiVerdicts, Settings) ||
                              registry.IsOn(ServiceId.AnthropicApi, _store.Current) != registry.IsOn(ServiceId.AnthropicApi, Settings) ||
                              registry.IsOn(ServiceId.ClaudeCode, _store.Current) != registry.IsOn(ServiceId.ClaudeCode, Settings));
            var apiKeyChanged = _store.Current.AnthropicApi.KeyProtected != Settings.AnthropicApi.KeyProtected;
            var previous = _store.Current.Scoring;
            var scoringChanged = !previous.TierBoundsTenths.SequenceEqual(Settings.Scoring.TierBoundsTenths) ||
                                 Math.Abs(previous.CamConfidenceThreshold - Settings.Scoring.CamConfidenceThreshold) > 1e-9;
            await _store.SaveAsync(Clone(Settings)).ConfigureAwait(true);
            UpdateTmdbKeyStatus();
            UpdateApiKeyStatus();
            LoggingSetup.ChangeMinimumLevel(Settings.General.LogLevel);
            DetectTools();
            if (cliPathChanged || aiSwitched || apiKeyChanged)
            {
                _ = _ai.CheckAgainAsync();
            }

            _toasts.Show(ToastKind.Success, Strings.Settings_Title, Strings.Settings_Saved);
            if (scoringChanged && await _dialogs.ConfirmAsync(Strings.Settings_RescoreTitle, Strings.Settings_RescoreAllQuestion,
                    Strings.Libraries_RescoreYes, Strings.Libraries_RescoreNo).ConfigureAwait(true))
            {
                await RescoreAllAsync().ConfigureAwait(true);
            }
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or Domain.Common.DomainException or OverflowException)
        {
            _toasts.Show(ToastKind.Error, Strings.Settings_Title, string.Format(CultureInfo.CurrentCulture, Strings.Settings_Invalid, ex.Message));
        }
    }

    private async Task ChooseThemeAsync(ThemeChoice choice)
    {
        await _theme.ChooseAsync(choice, "Settings").ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task ChangeDataFolderAsync()
    {
        var folder = DialogService.PickFolder(Strings.Settings_DataFolder, _dataFolder.Root);
        if (folder is null)
        {
            return;
        }

        if (_guard.IsInsideLibrary(folder))
        {
            _toasts.Show(ToastKind.Error, Strings.Settings_DataFolder, string.Format(CultureInfo.CurrentCulture, Strings.Startup_DataFolderInLibrary, folder));
            return;
        }

        if (DataFolderBootstrap.IsInsideAppData(folder))
        {
            _logger.LogInformation("A data folder inside AppData was refused: {Folder}", folder);
            _toasts.Show(ToastKind.Error, Strings.DataFolder_InAppDataTitle, string.Format(CultureInfo.CurrentCulture, Strings.DataFolder_InAppData, folder));
            return;
        }

        await _fileSystem.WriteAllTextAtomicAsync(DataFolderBootstrap.BootstrapPath, DataFolderBootstrap.Serialize(folder), CancellationToken.None).ConfigureAwait(true);
        _logger.LogInformation("Data folder changed to {DataFolder} (effective after restart)", folder);
        _toasts.Show(ToastKind.Info, Strings.Settings_DataFolder, string.Format(CultureInfo.CurrentCulture, Strings.Settings_DataFolderChanged, folder));
    }

    [RelayCommand]
    private void OpenLogs() => _dialogs.OpenInExplorer(_dataFolder.LogsRoot);

    [RelayCommand]
    private void OpenDataFolder() => _dialogs.OpenInExplorer(_dataFolder.Root);

    /// <summary>Recomputes every final score from the stored signals with the current tiers and weights.</summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task RescoreAllAsync()
    {
        await RunMaintenanceAsync(async () =>
        {
            var report = await _runner.RunAsync<RescoreHandler, RescoreReport>(h =>
                Task.Run(() => h.HandleAsync(new RescoreCommand(null), null, CancellationToken.None))).ConfigureAwait(true);
            _toasts.Show(ToastKind.Success, Strings.Settings_TabScoring,
                string.Format(CultureInfo.CurrentCulture, Strings.Libraries_Rescored, report.Rescored, report.Changed, report.MeanAbsoluteChange));
            _changes.Notify("rescored");
        }).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task RefreshStorageAsync()
    {
        try
        {
            var lines = await _runner.RunAsync<GetStorageUsageHandler, IReadOnlyList<StorageLine>>(h =>
                Task.Run(() => h.HandleAsync(CancellationToken.None))).ConfigureAwait(true);
            Storage.Clear();
            foreach (var line in lines)
            {
                Storage.Add(new StorageRow(line));
            }

            StorageTotalText = string.Format(CultureInfo.CurrentCulture, Strings.Settings_StorageTotal, Converters.DisplayFormat.Size(lines.Sum(l => l.FrameBytes)),
                lines.Sum(l => l.SupersededAnalyses), lines.Sum(l => l.MissingItems));
            var temp = await _runner.RunAsync<ListTempFilesHandler, TempFilesView>(h => Task.Run(() => h.HandleAsync(CancellationToken.None))).ConfigureAwait(true);
            TempFilesText = string.Format(CultureInfo.CurrentCulture, Strings.Settings_TempFiles, Converters.DisplayFormat.Size(temp.TotalBytes),
                Converters.DisplayFormat.Size(temp.RemovableBytes));
            var bitrate = await _runner.RunAsync<Kinorascope.Application.Bitrate.GetBitrateOverviewHandler, Kinorascope.Application.Bitrate.BitrateOverview>(h =>
                Task.Run(() => h.HandleAsync(CancellationToken.None))).ConfigureAwait(true);
            BitrateStoredText = string.Format(CultureInfo.CurrentCulture, Strings.Settings_BitrateStored, bitrate.Storage.Profiles, BitrateSize.Format(bitrate.Storage.StoredBytes),
                bitrate.Storage.Removable, BitrateSize.Format(bitrate.Storage.RemovableBytes));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Loading the storage use failed");
            StorageTotalText = ex.Message;
        }
    }

    /// <summary>Removes the graphs that no longer show their files, after the user saw the list.</summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task RemoveDeletedBitrateAsync()
    {
        await RunMaintenanceAsync(() => _bitrateRemoval.ConfirmAndRemoveAsync()).ConfigureAwait(true);
        await RefreshStorageAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task PurgeSupersededAsync()
    {
        // The question names how many analyses lose their frames; with none there is nothing to ask.
        var lines = await _runner.RunAsync<GetStorageUsageHandler, IReadOnlyList<StorageLine>>(h =>
            Task.Run(() => h.HandleAsync(CancellationToken.None))).ConfigureAwait(true);
        var superseded = lines.Sum(l => l.SupersededAnalyses);
        if (superseded == 0)
        {
            _toasts.Show(ToastKind.Info, Strings.Settings_TabStorage, Strings.Settings_PurgeNothing);
            return;
        }

        if (!await _dialogs.ConfirmAsync(Strings.Settings_PurgeSuperseded,
                string.Format(CultureInfo.CurrentCulture, Strings.Settings_PurgeSupersededCount, superseded), Strings.Settings_PurgeYes, Strings.Common_Cancel)
                .ConfigureAwait(true))
        {
            return;
        }

        await RunMaintenanceAsync(async () =>
        {
            var report = await _runner.RunAsync<PurgeSupersededFramesHandler, PurgeReport>(h => Task.Run(() => h.HandleAsync(CancellationToken.None))).ConfigureAwait(true);
            _toasts.Show(ToastKind.Success, Strings.Settings_TabStorage, string.Format(CultureInfo.CurrentCulture, Strings.Settings_PurgeDone,
                report.Analyses, report.Items, Converters.DisplayFormat.Size(report.BytesFreed)));
        }).ConfigureAwait(true);
        await RefreshStorageAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task PurgeMissingAsync()
    {
        // The same confirmed list as on the Libraries page: only the items the user saw are removed.
        await RunMaintenanceAsync(() => _removal.ConfirmAndRemoveAsync(driveWarning: false)).ConfigureAwait(true);
        await RefreshStorageAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Shows exactly the temporary items that may go (<see cref="Kinorascope.Domain.Transcoding.TempFilesPolicy"/>) and removes them when
    /// the user confirms — only those, and only if they may still go then.
    /// </summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task CleanTempFilesAsync()
    {
        await RunMaintenanceAsync(async () =>
        {
            var view = await _runner.RunAsync<ListTempFilesHandler, TempFilesView>(h => Task.Run(() => h.HandleAsync(CancellationToken.None))).ConfigureAwait(true);
            if (view.Removable.Count == 0)
            {
                _toasts.Show(ToastKind.Info, Strings.Settings_TempCleanTitle, Strings.Settings_TempCleanNone);
                return;
            }

            var model = new RemovalListModel(
                string.Format(CultureInfo.CurrentCulture, Strings.Settings_TempCleanQuestion, view.Removable.Count, Converters.DisplayFormat.Size(view.RemovableBytes)),
                null,
                [.. view.Removable.Select(ToRemovalRow)]);
            if (!await _dialogs.ConfirmAsync(Strings.Settings_TempCleanTitle, model, Strings.Common_Remove, Strings.Common_Cancel).ConfigureAwait(true))
            {
                return;
            }

            var command = new CleanTempFilesCommand([.. view.Removable.Select(removal => removal.Item.Path)]);
            var report = await _runner.RunAsync<CleanTempFilesHandler, TempCleanReport>(h => Task.Run(() => h.HandleAsync(command, CancellationToken.None))).ConfigureAwait(true);
            _toasts.Show(ToastKind.Success, Strings.Settings_TempCleanTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.Settings_TempCleanDone, report.Items, Converters.DisplayFormat.Size(report.BytesFreed)));
        }).ConfigureAwait(true);
        await RefreshStorageAsync().ConfigureAwait(true);
    }

    private static RemovalListRow ToRemovalRow(Kinorascope.Domain.Transcoding.TempRemoval removal) => new(
        removal.Title ?? Path.GetFileName(removal.Item.Path),
        string.Format(CultureInfo.CurrentCulture, Strings.Settings_TempCleanDetails, Converters.DisplayFormat.Enum("TempItemKind", removal.Item.Kind),
            Converters.DisplayFormat.Size(removal.Item.Bytes), Converters.DisplayFormat.Enum("TempRemovalReason", removal.Reason)),
        removal.Item.Path,
        null,
        null);

    private async Task RunMaintenanceAsync(Func<Task> action)
    {
        IsMaintenanceRunning = true;
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Maintenance operation failed");
            _toasts.Show(ToastKind.Error, Strings.Common_Error, ex.Message);
        }
        finally
        {
            IsMaintenanceRunning = false;
        }
    }

    [RelayCommand]
    private Task CheckClaudeAgainAsync() => _ai.CheckAgainAsync();

    /// <summary>Asks whether frames may be sent to Claude and checks Claude Code again when the user agreed.</summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task TurnOnClaudeAsync()
    {
        if (await _ai.AskConsentAsync("Settings").ConfigureAwait(true))
        {
            await _ai.CheckAgainAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Turns Claude off after a confirmation: no further call goes to Claude.</summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task TurnOffClaudeAsync()
    {
        if (await _dialogs.ConfirmAsync(Strings.Consent_TurnOffTitle, Strings.Consent_TurnOffQuestion, Strings.Consent_TurnOff, Strings.Common_Cancel).ConfigureAwait(true))
        {
            await _ai.WithdrawConsentAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task CheckHealthAsync()
    {
        HealthText = Strings.Common_Working;
        var health = await _runner.RunAsync<CheckProviderHealthHandler, ProviderHealth>(h => h.HandleAsync(true, CancellationToken.None)).ConfigureAwait(true);
        HealthText = string.Join(Environment.NewLine, new[]
        {
            string.Format(CultureInfo.CurrentCulture, Strings.Settings_HealthAvailable, health.IsAvailable ? Strings.Common_Yes : Strings.Common_No),
            string.Format(CultureInfo.CurrentCulture, Strings.Settings_HealthPath, health.ExecutablePath),
            string.Format(CultureInfo.CurrentCulture, Strings.Settings_HealthVersion, health.Version),
            string.Format(CultureInfo.CurrentCulture, Strings.Settings_HealthSignedIn, health.IsLoggedIn ? Strings.Common_Yes : Strings.Common_No, health.AuthMethod, health.SubscriptionType),
            string.Format(CultureInfo.CurrentCulture, Strings.Settings_HealthSelfTest, health.SelfTestPassed switch
            {
                null => Strings.Settings_HealthSelfTestNotRun,
                true => Strings.Settings_HealthSelfTestPassed,
                false => Strings.Settings_HealthSelfTestFailed,
            }),
        }.Concat(_store.Current.Claude.FramesConsentUtc is null ? [Strings.Consent_HealthOff] : []).Concat(health.Messages));
    }

    private void DetectTools()
    {
        FfmpegStatus = _ffmpeg.FindFfmpeg() is { } ffmpeg ? string.Format(CultureInfo.CurrentCulture, Strings.Settings_ToolFound, ffmpeg) : Strings.Settings_ToolMissing;
        FfprobeStatus = _ffmpeg.FindFfprobe() is { } ffprobe ? string.Format(CultureInfo.CurrentCulture, Strings.Settings_ToolFound, ffprobe) : Strings.Settings_ToolMissing;
    }

    private static AppSettings Clone(AppSettings settings) =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings)) ?? new AppSettings();
}

/// <summary>One library line of the Storage tab.</summary>
/// <param name="Line">The storage line.</param>
public sealed record StorageRow(StorageLine Line)
{
    /// <summary>Gets the frame store size text.</summary>
    public string Size => Converters.DisplayFormat.Size(Line.FrameBytes);
}

