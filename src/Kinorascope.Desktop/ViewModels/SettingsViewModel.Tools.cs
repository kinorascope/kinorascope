using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Transcoding;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Infrastructure.Media.Tools;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>Settings → Media tools (helper tools) and Settings → Encode.</summary>
public sealed partial class SettingsViewModel
{
    /// <summary>Gets the helper tools with where they were found.</summary>
    public ObservableCollection<HelperToolRow> Tools { get; } = [];

    /// <summary>Gets the output folder layouts.</summary>
    public IReadOnlyList<OutputFolderLayout> Layouts { get; } = Enum.GetValues<OutputFolderLayout>();

    /// <summary>Gets the goals offered as defaults.</summary>
    public IReadOnlyList<TranscodeGoal> DefaultGoals { get; } = [TranscodeGoal.BestQuality, TranscodeGoal.Balanced, TranscodeGoal.Smaller];

    /// <summary>Gets the audio codecs.</summary>
    public IReadOnlyList<AudioCodec> EncodeAudioCodecs { get; } = Enum.GetValues<AudioCodec>();

    /// <summary>Gets the HDR handlings.</summary>
    public IReadOnlyList<DynamicHdrHandling> EncodeHdrHandlings { get; } = Enum.GetValues<DynamicHdrHandling>();

    /// <summary>Gets the sound handlings offered as defaults.</summary>
    public IReadOnlyList<AudioHandling> EncodeAudioHandlings { get; } = Enum.GetValues<AudioHandling>();

    /// <summary>Gets or sets the audio languages left out of films added later, as language codes separated by commas.</summary>
    public string EncodeExcludedAudioText
    {
        get => string.Join(", ", Settings.Encode?.ExcludedAudioLanguages ?? []);
        set
        {
            (Settings.Encode ??= new()).ExcludedAudioLanguages = LanguageList(value);
            OnPropertyChanged();
        }
    }

    /// <summary>Gets or sets the subtitle languages left out of films added later, as language codes separated by commas.</summary>
    public string EncodeExcludedSubtitleText
    {
        get => string.Join(", ", Settings.Encode?.ExcludedSubtitleLanguages ?? []);
        set
        {
            (Settings.Encode ??= new()).ExcludedSubtitleLanguages = LanguageList(value);
            OnPropertyChanged();
        }
    }

    /// <summary>Gets or sets the languages a new film's default audio track is chosen by, in order, separated by commas.</summary>
    public string EncodeDefaultAudioText
    {
        get => string.Join(", ", Settings.Encode?.DefaultAudioLanguages ?? []);
        set
        {
            (Settings.Encode ??= new()).DefaultAudioLanguages = LanguageList(value);
            OnPropertyChanged();
        }
    }

    /// <summary>Gets or sets the languages a new film's default subtitle track is chosen by, in order, separated by commas.</summary>
    public string EncodeDefaultSubtitleText
    {
        get => string.Join(", ", Settings.Encode?.DefaultSubtitleLanguages ?? []);
        set
        {
            (Settings.Encode ??= new()).DefaultSubtitleLanguages = LanguageList(value);
            OnPropertyChanged();
        }
    }

    /// <summary>Reads typed language codes (<c>ger, fre</c>, <c>de fr</c>) as the keys the editor's ticks use.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The keys, each once, without the unknown language.</returns>
    internal static List<string> LanguageList(string? text) =>
        [.. (text ?? string.Empty).Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(LanguageCodes.Normalize).Where(code => code != LanguageCodes.Unknown).Distinct(StringComparer.Ordinal)];

    partial void OnSettingsChanged(Application.Settings.AppSettings value)
    {
        OnPropertyChanged(nameof(EncodeExcludedAudioText));
        OnPropertyChanged(nameof(EncodeExcludedSubtitleText));
        OnPropertyChanged(nameof(EncodeDefaultAudioText));
        OnPropertyChanged(nameof(EncodeDefaultSubtitleText));
    }

    /// <summary>Gets the choices of encoders <em>Analyse &amp; suggest</em> tries.</summary>
    public IReadOnlyList<SuggestEncoders> SuggestEncoderChoices { get; } = [SuggestEncoders.Both, SuggestEncoders.X265, SuggestEncoders.Av1];

    /// <summary>Gets the speeds offered for GoPro clips.</summary>
    public IReadOnlyList<X265Preset> GoProPresets { get; } = Enum.GetValues<X265Preset>();

    /// <summary>Gets the tools folder of the app.</summary>
    public string ToolsFolder => _dataFolder.ToolsRoot;

    /// <summary>Gets or sets the status line of a running download.</summary>
    [ObservableProperty]
    public partial string ToolStatus { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether a download runs.</summary>
    [ObservableProperty]
    public partial bool IsDownloading { get; set; }

    [RelayCommand]
    private async Task RefreshToolsAsync()
    {
        var found = await Task.Run(() => _tools.FindAllAsync(CancellationToken.None)).ConfigureAwait(true);
        Tools.Clear();
        foreach (var status in found)
        {
            Tools.Add(new HelperToolRow(status));
        }
    }

    [RelayCommand]
    private void OpenToolsFolder() => _dialogs.OpenInExplorer(Directory.Exists(_dataFolder.ToolsRoot) ? _dataFolder.ToolsRoot : _dataFolder.Root);

    [RelayCommand]
    private void BrowseEncodeFolder()
    {
        var folder = DialogService.PickFolder(Strings.Encode_ChooseFolder, Settings.Encode.Folder);
        if (folder is not null)
        {
            Settings.Encode.Folder = folder;
            OnPropertyChanged(nameof(Settings));
        }
    }

    /// <summary>
    /// Looks up a tool at its official source — for FFmpeg the newest release of the tested major version, a newer major version only
    /// named on the row — shows where it comes from and downloads it only after the user's confirmation; nothing is downloaded
    /// automatically. When the app cannot download the tool itself (MKVToolNix without its zip), it offers the publisher's download page.
    /// </summary>
    /// <param name="row">The tool.</param>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task DownloadToolAsync(HelperToolRow? row)
    {
        if (row is null || IsDownloading)
        {
            return;
        }

        IsDownloading = true;
        try
        {
            ToolStatus = Strings.Settings_ToolLookingUp;
            var lookup = await Task.Run(() => _tools.LookUpAsync(row.Status.Tool, CancellationToken.None)).ConfigureAwait(true);
            if (lookup.IsFailure)
            {
                ToolStatus = lookup.Error!.Message;
                return;
            }

            var found = lookup.Value;
            row.NewerUntested = found.NewerUntested;
            if (found.ManualDownloadPage is { } page)
            {
                await OfferDownloadPageAsync(page).ConfigureAwait(true);
                return;
            }

            if (found.Release is not { } release)
            {
                ToolStatus = string.Format(CultureInfo.CurrentCulture, Strings.Settings_ToolNoTestedRelease, "FFmpeg", HelperToolReleasePolicy.TestedFfmpegMajor);
                return;
            }

            await ConfirmAndInstallAsync(row, release, untested: false).ConfigureAwait(true);
        }
        finally
        {
            IsDownloading = false;
        }
    }

    /// <summary>Downloads the newer FFmpeg major version the row names — not tested with this version of the app — after a warning.</summary>
    /// <param name="row">The tool.</param>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task DownloadUntestedToolAsync(HelperToolRow? row)
    {
        if (row?.NewerUntested is not { } release || IsDownloading)
        {
            return;
        }

        IsDownloading = true;
        try
        {
            await ConfirmAndInstallAsync(row, release, untested: true).ConfigureAwait(true);
        }
        finally
        {
            IsDownloading = false;
        }
    }

    private async Task ConfirmAndInstallAsync(HelperToolRow row, HelperToolRelease release, bool untested)
    {
        var question = string.Format(CultureInfo.CurrentCulture, Strings.Settings_ToolDownloadQuestion, row.Name, release.Version, release.Source,
            release.Url.AbsoluteUri, release.SizeBytes is { } size ? $"{size / 1048576.0:0.0} MB" : "?",
            release.Sha256 is null ? Strings.Settings_ToolNoChecksum : Strings.Settings_ToolChecksum, _dataFolder.ToolsRoot);
        if (untested)
        {
            question = string.Format(CultureInfo.CurrentCulture, Strings.Settings_ToolUntestedWarning, "FFmpeg", release.Version,
                HelperToolReleasePolicy.TestedFfmpegMajor + ".x") + question;
        }

        var title = untested ? Strings.Settings_ToolDownloadUntestedTitle : Strings.Settings_ToolDownloadTitle;
        if (!await _dialogs.ConfirmAsync(title, question, Strings.Settings_ToolDownloadYes, Strings.Common_Cancel).ConfigureAwait(true))
        {
            ToolStatus = string.Empty;
            return;
        }

        using var activity = _activities.Begin(ActivityKind.ToolDownload, row.Name);
        var progress = new Progress<long>(bytes =>
        {
            ToolStatus = string.Format(CultureInfo.CurrentCulture, Strings.Settings_ToolDownloading, row.Name, bytes / 1048576.0);
            activity.Report(ToolStatus);
        });
        var installed = await Task.Run(() => _tools.InstallAsync(release, progress, CancellationToken.None)).ConfigureAwait(true);
        if (installed.IsFailure)
        {
            ToolStatus = installed.Error!.Message;
            _toasts.Show(ToastKind.Error, row.Name, installed.Error.Message);
            return;
        }

        ToolStatus = string.Format(CultureInfo.CurrentCulture, untested ? Strings.Settings_ToolDownloadedUntested : Strings.Settings_ToolInstalled, row.Name,
            release.Version, installed.Value.Path);
        _toasts.Show(untested ? ToastKind.Warning : ToastKind.Success, row.Name, ToolStatus);
        _logger.LogInformation("{Tool} {Version} installed by the user's click from {Url}{Untested}", row.Name, release.Version, release.Url,
            untested ? " (a major version not tested with this version of the app)" : string.Empty);
        await RefreshToolsAsync().ConfigureAwait(true);
    }

    /// <summary>MKVToolNix cannot be downloaded here: says what to do and opens the publisher's download page on the user's click.</summary>
    private async Task OfferDownloadPageAsync(Uri page)
    {
        ToolStatus = Strings.Settings_ToolManualStatus;
        if (await _dialogs.ConfirmAsync(Strings.Settings_ToolManualTitle, Strings.Settings_ToolManualQuestion, Strings.Settings_ToolManualOpen, Strings.Common_Cancel).ConfigureAwait(true))
        {
            _logger.LogInformation("MKVToolNix cannot be downloaded by the app; the user opened {Page}", page);
            _dialogs.OpenWebPage(page);
        }
    }

    /// <summary>
    /// Shows exactly the folders of the tools folder with their sizes and removes only those the user confirms — refused, with the
    /// reason, while work that runs the tools runs (an encode, an analysis, a health check, a bitrate measurement).
    /// </summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task RemoveDownloadedToolsAsync()
    {
        if (IsDownloading)
        {
            return;
        }

        await RunMaintenanceAsync(async () =>
        {
            var view = await _runner.RunAsync<ListDownloadedToolsHandler, DownloadedToolsView>(h => Task.Run(h.Handle)).ConfigureAwait(true);
            if (view.InUse.Count > 0)
            {
                ShowToolsBusy(view.InUse);
                return;
            }

            if (view.Folders.Count == 0)
            {
                _toasts.Show(ToastKind.Info, Strings.Settings_ToolsRemoveTitle, Strings.Settings_ToolsRemoveNone);
                return;
            }

            var model = new RemovalListModel(
                string.Format(CultureInfo.CurrentCulture, Strings.Settings_ToolsRemoveQuestion, Converters.DisplayFormat.Size(view.TotalBytes)),
                null,
                [.. view.Folders.Select(folder => new RemovalListRow(
                    folder.Name,
                    string.Format(CultureInfo.CurrentCulture, Strings.Settings_ToolsRemoveDetails,
                        folder.Tool is { } tool ? HelperToolRow.DisplayName(tool) : Strings.Settings_ToolsRemoveOther, Converters.DisplayFormat.Size(folder.Bytes)),
                    folder.Path,
                    null,
                    null))]);
            if (!await _dialogs.ConfirmAsync(Strings.Settings_ToolsRemoveTitle, model, Strings.Common_Remove, Strings.Common_Cancel).ConfigureAwait(true))
            {
                return;
            }

            var command = new RemoveDownloadedToolsCommand([.. view.Folders.Select(folder => folder.Path)]);
            var report = await _runner.RunAsync<RemoveDownloadedToolsHandler, ToolRemovalReport>(h => Task.Run(() => h.Handle(command))).ConfigureAwait(true);
            if (report.RefusedFor.Count > 0)
            {
                ShowToolsBusy(report.RefusedFor);
                return;
            }

            _toasts.Show(report.NotRemoved.Count > 0 ? ToastKind.Warning : ToastKind.Success, Strings.Settings_ToolsRemoveTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.Settings_ToolsRemoveDone, report.Removed, Converters.DisplayFormat.Size(report.BytesFreed)) +
                (report.NotRemoved.Count > 0
                    ? Environment.NewLine + string.Format(CultureInfo.CurrentCulture, Strings.Settings_ToolsRemoveFailed, string.Join(", ", report.NotRemoved))
                    : string.Empty));
        }).ConfigureAwait(true);
        DetectTools();
        await RefreshToolsAsync().ConfigureAwait(true);
    }

    private void ShowToolsBusy(IReadOnlyList<ToolUse> uses) =>
        _toasts.Show(ToastKind.Warning, Strings.Settings_ToolsRemoveTitle, string.Format(CultureInfo.CurrentCulture, Strings.Settings_ToolsRemoveBusy,
            string.Join(", ", uses.Select(use => Converters.DisplayFormat.Enum("ToolUse", use)))));
}

/// <summary>One helper tool on the Media tools tab.</summary>
/// <param name="status">Where the tool was found.</param>
public sealed partial class HelperToolRow(HelperToolStatus status) : ObservableObject
{
    /// <summary>Gets the status.</summary>
    public HelperToolStatus Status { get; } = status;

    /// <summary>Gets the display name.</summary>
    public string Name => DisplayName(Status.Tool);

    /// <summary>
    /// Gets or sets a newer major version the last look-up found that this version of the app was not tested with (FFmpeg), or
    /// <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewerUntested), nameof(NewerUntestedText), nameof(DownloadUntestedText))]
    public partial HelperToolRelease? NewerUntested { get; set; }

    /// <summary>Gets a value indicating whether a newer untested major version was found.</summary>
    public bool HasNewerUntested => NewerUntested is not null;

    /// <summary>Gets the note about the newer untested version ("FFmpeg 10.0 is available — not tested …").</summary>
    public string NewerUntestedText => NewerUntested is { } newer
        ? string.Format(CultureInfo.CurrentCulture, Strings.Settings_ToolNewerUntested, newer.Version)
        : string.Empty;

    /// <summary>Gets the label of the button that downloads the untested version anyway.</summary>
    public string DownloadUntestedText => NewerUntested is { } newer
        ? string.Format(CultureInfo.CurrentCulture, Strings.Settings_ToolDownloadUntested, newer.Version)
        : string.Empty;

    /// <summary>Gets the display name of a tool.</summary>
    /// <param name="tool">The tool.</param>
    /// <returns>The name.</returns>
    public static string DisplayName(HelperTool tool) => tool switch
    {
        HelperTool.Ffmpeg => "FFmpeg / FFprobe",
        HelperTool.MkvToolNix => "MKVToolNix (mkvmerge, mkvpropedit)",
        HelperTool.DoviTool => "dovi_tool",
        _ => "hdr10plus_tool",
    };

    /// <summary>Gets what the tool is used for.</summary>
    public string UsedFor => Strings.ResourceManager.GetString("HelperTool_UsedFor_" + Status.Tool, CultureInfo.CurrentCulture) ?? string.Empty;

    /// <summary>Gets where it was found, or "missing".</summary>
    public string FoundText => Status.Path is null
        ? Strings.Settings_ToolMissing
        : $"{Status.Path} ({Status.Source}{(Status.Version is null ? string.Empty : ", " + Status.Version)})";

    /// <summary>Gets a value indicating whether this is an FFmpeg too old to encode with (encodes need FFmpeg 9 or newer).</summary>
    public bool IsTooOldToEncode => Status.Tool == HelperTool.Ffmpeg && FfmpegVersionPolicy.IsTooOldForEncoding(Status.Version);

    /// <summary>Gets the note on an FFmpeg too old to encode with, or an empty text.</summary>
    public string TooOldText => IsTooOldToEncode
        ? string.Format(CultureInfo.CurrentCulture, Strings.Settings_ToolTooOld, FfmpegVersionPolicy.MinimumMajorForEncoding)
        : string.Empty;

    /// <summary>Gets the download button label (newer copy for an existing tool).</summary>
    public string DownloadText => Status.IsAvailable ? Strings.Settings_ToolDownloadNewer : Strings.Settings_ToolDownload;
}
