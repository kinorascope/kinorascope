using System.Collections.ObjectModel;
using Kinorascope.Application.Collection;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Analysis.Dataset;
using Kinorascope.Application.Health;
using Kinorascope.Application.Reports;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Health;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>What the page <i>Health</i> lists.</summary>
public enum HealthFilter
{
    /// <summary>Files with a problem.</summary>
    Problems = 0,

    /// <summary>Files with a warning as the worst.</summary>
    Warnings = 1,

    /// <summary>Files with a note as the worst.</summary>
    Notes = 2,

    /// <summary>Every file with an open finding.</summary>
    AllFindings = 3,

    /// <summary>Files with an ignored finding.</summary>
    Ignored = 4,

    /// <summary>Files whose check failed.</summary>
    Failed = 5,

    /// <summary>Files not checked yet.</summary>
    NotChecked = 6,
}

/// <summary>
/// Page <i>Health</i>: unfinished downloads, cut-off files, missing indexes, damaged pictures,
/// silent or odd sound, wrong extensions — found by <i>Check files</i> in the background (only reading the files). Per file: <i>Play</i>,
/// <i>Open folder</i>, <i>Full check</i>, <i>Remux to MKV</i> (into the encode folder), <i>Change extension</i> (the one library write, after
/// the user confirms), <i>Add to encode queue</i>, <i>Ignore</i>. Nothing is ever deleted by the app.
/// </summary>
public sealed partial class HealthViewModel : PageViewModel
{
    private readonly UseCaseRunner _runner;
    private readonly DialogService _dialogs;
    private readonly ToastService _toasts;
    private readonly ActivityBoard _activities;
    private readonly Navigator _navigator;
    private readonly DataChangeHub _changes;
    private readonly ILogger<HealthViewModel> _logger;
    private HealthOverview? _overview;
    private CancellationTokenSource? _checkCancellation;

    /// <summary>Initializes a new instance of the <see cref="HealthViewModel"/> class.</summary>
    /// <param name="runner">Use-case runner.</param>
    /// <param name="dialogs">Dialogs (play, folder, confirm).</param>
    /// <param name="toasts">Toasts.</param>
    /// <param name="activities">What runs now (the notification-area panel).</param>
    /// <param name="navigator">Navigator (catalogue, encode).</param>
    /// <param name="changes">Tells the other pages when a check or a renamed file changed the data.</param>
    /// <param name="logger">Logger.</param>
    public HealthViewModel(UseCaseRunner runner, DialogService dialogs, ToastService toasts, ActivityBoard activities, Navigator navigator, DataChangeHub changes, ILogger<HealthViewModel> logger)
    {
        _runner = runner;
        _dialogs = dialogs;
        _toasts = toasts;
        _activities = activities;
        _navigator = navigator;
        _changes = changes;
        _logger = logger;
        SelectedFilter = Filters[0];
        SelectedLibrary = Libraries[0];
    }

    /// <summary>Gets the filter options.</summary>
    public IReadOnlyList<Option<HealthFilter>> Filters { get; } =
    [
        new(HealthFilter.Problems, Strings.Health_FilterProblems),
        new(HealthFilter.Warnings, Strings.Health_FilterWarnings),
        new(HealthFilter.Notes, Strings.Health_FilterNotes),
        new(HealthFilter.AllFindings, Strings.Health_FilterAll),
        new(HealthFilter.Ignored, Strings.Health_FilterIgnored),
        new(HealthFilter.Failed, Strings.Health_FilterFailed),
        new(HealthFilter.NotChecked, Strings.Health_FilterNotChecked),
    ];

    /// <summary>Gets the library options (the first is all libraries).</summary>
    public ObservableCollection<Option<string>> Libraries { get; } = [new(string.Empty, Strings.Health_AllLibraries)];

    /// <summary>Gets the listed files.</summary>
    public ObservableCollection<HealthFileRow> Rows { get; } = [];

    /// <summary>Gets or sets the filter.</summary>
    [ObservableProperty]
    public partial Option<HealthFilter> SelectedFilter { get; set; }

    /// <summary>Gets or sets the library.</summary>
    [ObservableProperty]
    public partial Option<string>? SelectedLibrary { get; set; }

    /// <summary>Gets or sets the search text.</summary>
    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    /// <summary>Gets or sets the selected file.</summary>
    [ObservableProperty]
    public partial HealthFileRow? SelectedRow { get; set; }

    /// <summary>Gets or sets the summary line.</summary>
    [ObservableProperty]
    public partial string SummaryText { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether a check runs.</summary>
    [ObservableProperty]
    public partial bool IsChecking { get; set; }

    /// <summary>Gets or sets the check's progress (0–100).</summary>
    [ObservableProperty]
    public partial double CheckProgressValue { get; set; }

    /// <summary>Gets or sets the check's status line.</summary>
    [ObservableProperty]
    public partial string CheckStatus { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether an action on one file runs (full check, remux).</summary>
    [ObservableProperty]
    public partial bool IsWorking { get; set; }

    /// <summary>Gets or sets the action's status line.</summary>
    [ObservableProperty]
    public partial string WorkStatus { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the filter lists nothing.</summary>
    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    /// <inheritdoc />
    public override Task ActivateAsync() => IsChecking ? Task.CompletedTask : RefreshAsync();

    partial void OnSelectedFilterChanged(Option<HealthFilter> value) => Fill();

    partial void OnSelectedLibraryChanged(Option<string>? value) => Fill();

    partial void OnSearchTextChanged(string value) => Fill();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        try
        {
            _overview = await _runner.RunAsync<GetFileHealthHandler, HealthOverview>(h => Task.Run(() => h.HandleAsync(CancellationToken.None))).ConfigureAwait(true);
            var s = _overview.Summary;
            SummaryText = string.Format(CultureInfo.CurrentCulture, Strings.Health_Summary, s.Checked, s.Files, s.Problems, s.Warnings, s.Notes);
            foreach (var library in _overview.Rows.Select(row => row.File.LibraryName).Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCulture))
            {
                if (Libraries.All(option => option.Value != library))
                {
                    Libraries.Add(new Option<string>(library, library));
                }
            }

            Fill();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Loading the file health failed");
            _toasts.Show(ToastKind.Error, Strings.Health_Title, ex.Message);
        }
    }

    [RelayCommand]
    private Task CheckAsync() => RunCheckAsync(new CheckFileHealthCommand());

    [RelayCommand]
    private Task CheckAllAsync() => RunCheckAsync(new CheckFileHealthCommand(CheckAll: true));

    [RelayCommand]
    private void CancelCheck() => _checkCancellation?.Cancel();

    /// <summary>
    /// Checks the files of the new and replaced titles of a sync:
    /// after a check that already runs, quietly when there is nothing to check.
    /// </summary>
    /// <param name="items">The titles.</param>
    /// <returns>A task.</returns>
    public async Task CheckAfterSyncAsync(IReadOnlyCollection<MediaItemId> items)
    {
        while (IsChecking)
        {
            await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(true);
        }

        await RunCheckAsync(new CheckFileHealthCommand(Items: items), automatic: true).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        try
        {
            var format = CsvFormat.ForCulture(CultureInfo.CurrentCulture);
            var result = await _runner.RunAsync<ExportFileHealthCsvHandler, ExportResult>(h => Task.Run(() => h.HandleAsync(CancellationToken.None, format))).ConfigureAwait(true);
            _toasts.Show(ToastKind.Success, Strings.Export_Title, string.Format(CultureInfo.CurrentCulture, Strings.Export_Done, result.Rows, result.MainFile));
            _dialogs.OpenInExplorer(result.MainFile);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "File health export failed");
            _toasts.Show(ToastKind.Error, Strings.Export_Title, ex.Message);
        }
    }

    [RelayCommand]
    private void Play()
    {
        if (SelectedRow is { } row)
        {
            _dialogs.Play(row.Path);
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (SelectedRow is { } row)
        {
            _dialogs.OpenInExplorer(row.Path);
        }
    }

    [RelayCommand]
    private void OpenItem()
    {
        if (SelectedRow is { } row)
        {
            // ↑ ↓ on the film's page go through the files' titles in their order on the screen; back, the title shown last is selected.
            var films = System.Windows.Data.CollectionViewSource.GetDefaultView(Rows).Cast<HealthFileRow>().Select(file => file.ItemId).Distinct().ToList();
            _navigator.ShowItemDetail(row.ItemId, films, shown =>
            {
                if (shown != row.ItemId)
                {
                    SelectedRow = Rows.FirstOrDefault(file => file.ItemId == shown) ?? SelectedRow;
                }
            });
        }
    }

    [RelayCommand]
    private void Encode()
    {
        if (SelectedRow is { } row)
        {
            _navigator.ShowEncodeFor([row.ItemId]);
        }
    }

    [RelayCommand]
    private Task FullCheckAsync() => SelectedRow is { } row ? RunCheckAsync(new CheckFileHealthCommand(Files: [row.FileId], Level: HealthCheckLevel.Full), row.FileId) : Task.CompletedTask;

    [RelayCommand]
    private async Task RemuxAsync()
    {
        if (SelectedRow is not { } row || IsWorking)
        {
            return;
        }

        IsWorking = true;
        WorkStatus = Strings.Health_Remuxing;
        try
        {
            var result = await _runner.RunAsync<RemuxHandler, Result<RemuxResult>>(h => Task.Run(() => h.HandleAsync(new RemuxCommand(row.Path), CancellationToken.None))).ConfigureAwait(true);
            if (result.IsFailure)
            {
                _toasts.Show(ToastKind.Error, Strings.Health_Remux, result.Error!.Message);
                return;
            }

            _toasts.Show(ToastKind.Success, Strings.Health_Remux, string.Format(CultureInfo.CurrentCulture, Strings.Health_RemuxDone, result.Value.OutputPath, result.Value.Bytes / 1e9));
            _dialogs.OpenInExplorer(result.Value.OutputPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Remux of {Path} failed", row.Path);
            _toasts.Show(ToastKind.Error, Strings.Health_Remux, ex.Message);
        }
        finally
        {
            IsWorking = false;
            WorkStatus = string.Empty;
        }
    }

    [RelayCommand]
    private async Task ChangeExtensionAsync()
    {
        if (SelectedRow is not { NewPath: { } newPath } row)
        {
            return;
        }

        var text = string.Format(CultureInfo.CurrentCulture, Strings.Health_ChangeExtensionText, row.Path, newPath, row.ContainerName);
        if (!await _dialogs.ConfirmAsync(Strings.Health_ChangeExtensionTitle, text, Strings.Health_ChangeExtensionYes, Strings.Health_ChangeExtensionNo).ConfigureAwait(true))
        {
            return;
        }

        var result = await _runner.RunAsync<ChangeExtensionHandler, Result<ExtensionChange>>(h => h.HandleAsync(new ChangeExtensionCommand(row.FileId), CancellationToken.None))
            .ConfigureAwait(true);
        if (result.IsFailure)
        {
            _toasts.Show(ToastKind.Error, Strings.Health_ChangeExtensionTitle, result.Error!.Message);
            return;
        }

        _toasts.Show(ToastKind.Success, Strings.Health_Title, string.Format(CultureInfo.CurrentCulture, Strings.Health_ChangeExtensionDone, result.Value.NewPath));
        await RefreshAsync().ConfigureAwait(true);
        _changes.Notify("extension changed");
    }

    [RelayCommand]
    private async Task IgnoreAsync(HealthFindingRow? finding)
    {
        if (SelectedRow is not { } row || finding is null)
        {
            return;
        }

        var result = await _runner.RunAsync<SetHealthIgnoreHandler, Result>(h => h.HandleAsync(new SetHealthIgnoreCommand(row.FileId, finding.Kind, !finding.IsIgnored), CancellationToken.None))
            .ConfigureAwait(true);
        if (result.IsFailure)
        {
            _toasts.Show(ToastKind.Error, Strings.Health_Title, result.Error!.Message);
            return;
        }

        await RefreshAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Reads the films' running times from a crosswalk service (Wikidata) before the files are checked — the length check needs them; a
    /// failure there never stops the check (it compares what is known).
    /// </summary>
    private async Task ReadFilmRuntimesAsync(CancellationToken token)
    {
        try
        {
            CheckStatus = Strings.Health_ReadingRuntimes;
            await _runner.RunAsync<CheckFilmRuntimesHandler, FilmRuntimeReport>(h => Task.Run(() => h.HandleAsync(false, token), token)).ConfigureAwait(true);
        }
        catch (MetadataSourceException ex)
        {
            _logger.LogWarning("The films' running times could not be read ({Kind} {Message}) — the length check uses what is known", ex.Kind, ex.Message);
        }
    }

    private async Task RunCheckAsync(CheckFileHealthCommand command, MediaFileId? keep = null, bool automatic = false)
    {
        if (IsChecking)
        {
            return;
        }

        IsChecking = true;
        CheckProgressValue = 0;
        CheckStatus = Strings.Health_Checking;
        _checkCancellation = new CancellationTokenSource();
        var started = DateTime.UtcNow;
        using var activity = _activities.Begin(ActivityKind.HealthCheck);
        var progress = new Progress<HealthCheckProgress>(p =>
        {
            CheckProgressValue = p.Total == 0 ? 100 : 100.0 * p.Processed / p.Total;
            CheckStatus = ProgressText(p, DateTime.UtcNow - started);
            activity.Report(CheckStatus, CheckProgressValue / 100);
        });

        try
        {
            var token = _checkCancellation.Token;
            await ReadFilmRuntimesAsync(token).ConfigureAwait(true);
            var report = await _runner.RunAsync<CheckFileHealthHandler, HealthCheckReport>(h => Task.Run(() => h.HandleAsync(command, progress, token), token)).ConfigureAwait(true);
            if (automatic && report.Checked == 0)
            {
                return;
            }

            _toasts.Show(report.Failed > 0 ? ToastKind.Warning : ToastKind.Success, Strings.Health_Title,
                string.Format(CultureInfo.CurrentCulture, Strings.Health_CheckDone, report.Checked,
                    report.Elapsed < TimeSpan.FromMinutes(1) ? Format.Clock(report.Elapsed) : Format.Duration(report.Elapsed), report.Problems, report.Warnings, report.Notes, report.Failed,
                    report.Checked == 0 ? 0 : report.Elapsed.TotalSeconds / report.Checked));
        }
        catch (OperationCanceledException)
        {
            _toasts.Show(ToastKind.Warning, Strings.Health_Title, Strings.Health_CheckCancelled);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "File health check failed");
            _toasts.Show(ToastKind.Error, Strings.Health_Title, ex.Message);
        }
        finally
        {
            IsChecking = false;
            _checkCancellation.Dispose();
            _checkCancellation = null;
            await RefreshAsync().ConfigureAwait(true);
            _changes.Notify("file health check");
            if (keep is { } file)
            {
                SelectedRow = Rows.FirstOrDefault(row => row.FileId == file) ?? SelectedRow;
            }
        }
    }

    /// <summary>
    /// The check's progress line: the time
    /// per file is the elapsed time over the files done — the workers run at once, so it is the page's pace, not one file's read.
    /// </summary>
    /// <param name="p">The progress.</param>
    /// <param name="elapsed">Time since the check started.</param>
    /// <returns>The line.</returns>
    internal static string ProgressText(HealthCheckProgress p, TimeSpan elapsed)
    {
        var c = CultureInfo.CurrentCulture;
        var current = string.Join(" · ", p.Current);
        if (p.Processed == 0)
        {
            return string.Format(c, Strings.Health_ProgressStarting, p.Processed, p.Total, Format.Clock(elapsed), current);
        }

        var perFile = elapsed / p.Processed;
        var left = perFile * Math.Max(0, p.Total - p.Processed);
        return string.Format(c, Strings.Health_ProgressTimed, p.Processed, p.Total, Format.Clock(elapsed), Format.Duration(left), perFile.TotalSeconds, current);
    }

    private void Fill()
    {
        var selected = SelectedRow?.FileId;
        Rows.Clear();
        if (_overview is null)
        {
            IsEmpty = true;
            return;
        }

        var filter = SelectedFilter?.Value ?? HealthFilter.Problems;
        var library = SelectedLibrary?.Value;
        var search = SearchText.Trim();
        foreach (var row in _overview.Rows.Where(row => filter switch
                 {
                     HealthFilter.Problems => row.Verdict == HealthSeverity.Problem,
                     HealthFilter.Warnings => row.Verdict == HealthSeverity.Warning,
                     HealthFilter.Notes => row.Verdict == HealthSeverity.Note,
                     HealthFilter.AllFindings => row.Verdict is not null,
                     HealthFilter.Ignored => row.Record?.Ignored.Count > 0,
                     HealthFilter.Failed => row.Record?.LastError is not null,
                     _ => row.Record is null,
                 }))
        {
            if ((string.IsNullOrEmpty(library) || row.File.LibraryName == library) &&
                (search.Length == 0 || row.File.DisplayTitle.Contains(search, StringComparison.CurrentCultureIgnoreCase) || row.File.Path.Contains(search, StringComparison.OrdinalIgnoreCase)))
            {
                Rows.Add(new HealthFileRow(row));
            }
        }

        SelectedRow = Rows.FirstOrDefault(row => row.FileId == selected) ?? Rows.FirstOrDefault();
        IsEmpty = Rows.Count == 0;
    }
}

/// <summary>One file of the page <i>Health</i>.</summary>
/// <param name="row">The file with its record.</param>
public sealed class HealthFileRow(HealthRow row)
{
    /// <summary>Gets the media file.</summary>
    public MediaFileId FileId { get; } = row.File.FileId;

    /// <summary>Gets the catalogue item.</summary>
    public MediaItemId ItemId { get; } = row.File.ItemId;

    /// <summary>Gets the title (a film's part: <c>Tessaly Point (2001) · part 2 of 2</c>).</summary>
    public string Title { get; } = row.File.IsPart
        ? string.Format(CultureInfo.CurrentCulture, Strings.Health_TitlePart, row.File.DisplayTitle, row.File.PartNumber, row.File.PartCount)
        : row.File.DisplayTitle;

    /// <summary>Gets the note of a film's part (checked together with the others), or <see langword="null"/>.</summary>
    public string? PartsText { get; } = row.File.IsPart ? string.Format(CultureInfo.CurrentCulture, Strings.Health_PartsNote, row.File.PartNumber, row.File.PartCount) : null;

    /// <summary>Gets the library.</summary>
    public string LibraryName { get; } = row.File.LibraryName;

    /// <summary>Gets the absolute path.</summary>
    public string Path { get; } = row.File.Path;

    /// <summary>Gets the size and path line.</summary>
    public string FileText { get; } = string.Format(CultureInfo.CurrentCulture, "{0} · {1:N2} GB", row.File.Path, row.File.SizeBytes / 1e9);

    /// <summary>Gets the verdict's word.</summary>
    public string VerdictText { get; } = row.Verdict switch
    {
        HealthSeverity.Problem => Strings.Health_Problem,
        HealthSeverity.Warning => Strings.Health_Warning,
        HealthSeverity.Note => Strings.Health_Note,
        _ => row.Record is null ? Strings.Health_NotCheckedYet : Strings.Health_Fine,
    };

    /// <summary>Gets a value indicating whether the worst finding is a problem.</summary>
    public bool IsProblem { get; } = row.Verdict == HealthSeverity.Problem;

    /// <summary>Gets a value indicating whether the worst finding is a warning.</summary>
    public bool IsWarning { get; } = row.Verdict == HealthSeverity.Warning;

    /// <summary>Gets a value indicating whether the worst finding is a note or none.</summary>
    public bool IsOther { get; } = row.Verdict is not (HealthSeverity.Problem or HealthSeverity.Warning);

    /// <summary>Gets the open findings.</summary>
    public IReadOnlyList<HealthFindingRow> Findings { get; } = [.. (row.Record?.Open ?? []).Select(f => new HealthFindingRow(f, row.File, false))];

    /// <summary>Gets the ignored findings.</summary>
    public IReadOnlyList<HealthFindingRow> IgnoredFindings { get; } =
        [.. (row.Record?.Findings ?? []).Where(f => row.Record!.Ignored.Contains(f.Kind)).Select(f => new HealthFindingRow(f, row.File, true))];

    /// <summary>Gets a value indicating whether there are ignored findings.</summary>
    public bool HasIgnored => IgnoredFindings.Count > 0;

    /// <summary>Gets the main finding's text (the list's column).</summary>
    public string MainFindingText => Findings.Count > 0 ? Findings[0].Text : row.Record?.LastError ?? string.Empty;

    /// <summary>Gets when and how far the file was checked.</summary>
    public string CheckedText { get; } = row.Record is { CheckedAtUtc: var at } record && at != default
        ? record.LastError is { } error
            ? string.Format(CultureInfo.CurrentCulture, Strings.Health_LastError, error)
            : string.Format(CultureInfo.CurrentCulture, Strings.Health_CheckedAt, at.ToLocalTime(), record.Level == HealthCheckLevel.Full ? Strings.Health_LevelFull : Strings.Health_LevelQuick)
        : Strings.Health_NotCheckedYet;

    /// <summary>Gets a value indicating whether a remux helps (a missing index, zeros only at the end, a missing index tail).</summary>
    public bool CanRemux => Findings.Any(f => f.Kind is HealthFindingKind.NoSeekIndex or HealthFindingKind.IndexTailMissing ||
        (f.Kind == HealthFindingKind.ZeroFilled && f.Severity == HealthSeverity.Warning));

    /// <summary>Gets the file's right name, when its extension is wrong.</summary>
    public string? NewPath { get; } = ChangeExtensionHandler.NewPath(row.Record, row.File.Path);

    /// <summary>Gets a value indicating whether the extension can be changed.</summary>
    public bool CanChangeExtension => NewPath is not null;

    /// <summary>Gets the button's text (<c>Change extension to .mkv</c>).</summary>
    public string ChangeExtensionText => NewPath is { } path
        ? string.Format(CultureInfo.CurrentCulture, Strings.Health_ChangeExtension, System.IO.Path.GetExtension(path).TrimStart('.'))
        : string.Empty;

    /// <summary>Gets the real container's name (for the dialog).</summary>
    public string ContainerName => HealthFindingRow.ContainerName(System.IO.Path.GetExtension(NewPath ?? string.Empty).TrimStart('.'));
}

/// <summary>One finding of a file, as a sentence.</summary>
/// <param name="finding">The finding.</param>
/// <param name="file">Its file.</param>
/// <param name="ignored">Whether the user ignores it.</param>
public sealed class HealthFindingRow(HealthFinding finding, HealthFile file, bool ignored)
{
    /// <summary>Gets the kind.</summary>
    public HealthFindingKind Kind { get; } = finding.Kind;

    /// <summary>Gets the severity.</summary>
    public HealthSeverity Severity { get; } = finding.Severity;

    /// <summary>Gets a value indicating whether the user ignores it.</summary>
    public bool IsIgnored { get; } = ignored;

    /// <summary>Gets the severity's word.</summary>
    public string SeverityText { get; } = finding.Severity switch
    {
        HealthSeverity.Problem => Strings.Health_Problem,
        HealthSeverity.Warning => Strings.Health_Warning,
        _ => Strings.Health_Note,
    };

    /// <summary>Gets a value indicating whether it is a problem.</summary>
    public bool IsProblem { get; } = finding.Severity == HealthSeverity.Problem;

    /// <summary>Gets a value indicating whether it is a warning.</summary>
    public bool IsWarning { get; } = finding.Severity == HealthSeverity.Warning;

    /// <summary>Gets a value indicating whether it is a note.</summary>
    public bool IsNote { get; } = finding.Severity == HealthSeverity.Note;

    /// <summary>Gets the ignore button's text.</summary>
    public string IgnoreText { get; } = ignored ? Strings.Health_ShowAgain : Strings.Health_Ignore;

    /// <summary>Gets the sentence.</summary>
    public string Text { get; } = Describe(finding, file);

    /// <summary>Returns a container's display name for its extension.</summary>
    /// <param name="extension">The extension.</param>
    /// <returns>The name.</returns>
    public static string ContainerName(string extension) => extension.ToLowerInvariant() switch
    {
        "mkv" => "Matroska (MKV)",
        "mp4" => "MP4",
        "ogm" => "Ogg (OGM)",
        "mpg" => "MPEG program stream",
        "ts" => "MPEG transport stream",
        "wmv" => "ASF (WMV)",
        "avi" => "AVI",
        "flv" => "Flash video",
        var other => other.ToUpperInvariant(),
    };

    /// <summary>Turns a finding into a sentence.</summary>
    /// <param name="f">The finding.</param>
    /// <param name="file">Its file.</param>
    /// <returns>The sentence.</returns>
    public static string Describe(HealthFinding f, HealthFile file)
    {
        ArgumentNullException.ThrowIfNull(f);
        ArgumentNullException.ThrowIfNull(file);
        var c = CultureInfo.CurrentCulture;
        return f.Kind switch
        {
            HealthFindingKind.ZeroFilled when f.Detail == "start" => Strings.Health_FindingZerosStart,
            HealthFindingKind.ZeroFilled when f.Severity == HealthSeverity.Problem =>
                string.Format(c, Strings.Health_FindingZerosProblem, f.Share ?? 0, At(f.AtSeconds) ?? Percent(f.Value)),
            HealthFindingKind.ZeroFilled => string.Format(c, Strings.Health_FindingZerosEnd, At(f.AtSeconds) ?? Percent(f.Value)),
            HealthFindingKind.CutOff => string.Format(c, Strings.Health_FindingCutOff, (f.Value ?? 0) / 1e6),
            HealthFindingKind.VideoEndsEarly => string.Format(c, Strings.Health_FindingVideoEnds, At(f.AtSeconds), At(f.Expected)),
            HealthFindingKind.AudioEndsEarly => string.Format(c, Strings.Health_FindingAudioEnds, At(f.AtSeconds), At(f.Expected)),
            HealthFindingKind.DecodeErrors when f.Expected is null => string.Format(c, Strings.Health_FindingDecodeFull, f.Value ?? 0, At(f.AtSeconds), f.Detail),
            HealthFindingKind.DecodeErrors => string.Format(c, Strings.Health_FindingDecode, f.Value ?? 0, f.Expected ?? 0, At(f.AtSeconds), f.Detail),
            HealthFindingKind.NoVideo => Strings.Health_FindingNoVideo,
            HealthFindingKind.LengthDiffers when f.Detail is { Length: > 0 } parts => string.Format(c, Strings.Health_FindingLengthParts, f.Value ?? 0, f.Expected ?? 0, parts),
            HealthFindingKind.LengthDiffers => string.Format(c, Strings.Health_FindingLength, f.Value ?? 0, f.Expected ?? 0),
            HealthFindingKind.PartMissing when f.Detail is { Length: > 0 } missing =>
                string.Format(c, Strings.Health_FindingPartMissing, f.Value ?? 0, missing.Replace(",", ", ", StringComparison.Ordinal)),
            HealthFindingKind.PartMissing => string.Format(c, Strings.Health_FindingPartAlone, f.Value ?? 0),
            HealthFindingKind.AudioSilent => Strings.Health_FindingSilent,
            HealthFindingKind.NoSeekIndex => Strings.Health_FindingNoIndex,
            HealthFindingKind.IndexTailMissing => string.Format(c, Strings.Health_FindingIndexTail, f.Value ?? 0),
            HealthFindingKind.TrailingData => string.Format(c, Strings.Health_FindingTrailing, (f.Value ?? 0) / 1e6),
            HealthFindingKind.WrongExtension => string.Format(c, Strings.Health_FindingWrongExtension, ContainerName(f.Detail ?? string.Empty),
                System.IO.Path.GetExtension(file.Path).TrimStart('.'), f.Detail),
            HealthFindingKind.DualMono => Strings.Health_FindingDualMono,
            HealthFindingKind.MonoOnly => Strings.Health_FindingMono,
            HealthFindingKind.VeryQuiet => string.Format(c, Strings.Health_FindingQuiet, f.Value ?? 0),
            HealthFindingKind.AudioUnreadable => string.Format(c, Strings.Health_FindingAudioUnreadable, f.Detail),
            _ => f.Kind.ToString(),
        };
    }

    private static string? At(double? seconds) => seconds is { } s ? Format.Clock(TimeSpan.FromSeconds(Math.Max(0, s))) : null;

    private static string Percent(double? share) => (share ?? 0).ToString("P0", CultureInfo.CurrentCulture);
}
