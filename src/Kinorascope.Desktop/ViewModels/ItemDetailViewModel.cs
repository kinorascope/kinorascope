using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Analysis;
using Kinorascope.Application.Catalog;
using Kinorascope.Application.Transcoding;
using Kinorascope.Domain.Analysis;
using Kinorascope.Domain.Catalog;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;
using Kinorascope.Desktop.Converters;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>Item detail page with tabs: frames, technical, AI verdict, history and the user's verdict.</summary>
public sealed partial class ItemDetailViewModel : PageViewModel
{
    private readonly UseCaseRunner _runner;
    private readonly Navigator _navigator;
    private readonly DialogService _dialogs;
    private readonly ToastService _toasts;
    private readonly AiCapability _ai;
    private readonly ILogger<ItemDetailViewModel> _logger;
    private MediaItemId _itemId;
    private IReadOnlyList<MediaItemId> _films = [];
    private Action<MediaItemId>? _back;
    private int _loading;
    private MediaItemId? _bitrateItem;
    private MediaItemId? _inspectedItem;

    /// <summary>Initializes a new instance of the <see cref="ItemDetailViewModel"/> class.</summary>
    /// <param name="runner">Use-case runner.</param>
    /// <param name="navigator">Navigator.</param>
    /// <param name="dialogs">Dialogs.</param>
    /// <param name="toasts">Toasts.</param>
    /// <param name="ai">AI availability.</param>
    /// <param name="bitrate">The tab <i>Bitrate &amp; sound</i>.</param>
    /// <param name="logger">Logger.</param>
    public ItemDetailViewModel(
        UseCaseRunner runner, Navigator navigator, DialogService dialogs, ToastService toasts, AiCapability ai, BitrateViewModel bitrate, ILogger<ItemDetailViewModel> logger)
    {
        Bitrate = bitrate;
        _runner = runner;
        _navigator = navigator;
        _dialogs = dialogs;
        _toasts = toasts;
        _ai = ai;
        _logger = logger;
    }

    /// <summary>Gets the frames of the current analysis.</summary>
    public ObservableCollection<FrameView> Frames { get; } = [];

    /// <summary>Gets the technical property lines.</summary>
    public ObservableCollection<PropertyLine> TechnicalLines { get; } = [];

    /// <summary>Gets everything the files say about themselves (read when the Technical tab is shown).</summary>
    public ObservableCollection<PropertyLine> FileDetailLines { get; } = [];

    /// <summary>Gets or sets a value indicating whether the Technical tab is shown (its file details are read then).</summary>
    [ObservableProperty]
    public partial bool IsTechnicalTab { get; set; }

    /// <summary>Gets or sets the state of the file details (reading … / why they could not be read), or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? FileDetailsStatus { get; set; }

    /// <summary>Gets the AI verdicts.</summary>
    public ObservableCollection<VerdictView> Verdicts { get; } = [];

    /// <summary>Gets the analysis history.</summary>
    public ObservableCollection<AnalysisHistoryEntry> History { get; } = [];

    /// <summary>Gets the encode history of the item: every finished re-encode, kept after the original is replaced.</summary>
    public ObservableCollection<EncodeEntryRow> Encodes { get; } = [];

    /// <summary>Gets the file health lines of the item's files.</summary>
    public ObservableCollection<string> HealthLines { get; } = [];

    /// <summary>Gets the tab <i>Bitrate &amp; sound</i> — loaded when the tab is shown.</summary>
    public BitrateViewModel Bitrate { get; }

    /// <summary>Gets or sets a value indicating whether the tab <i>Bitrate &amp; sound</i> is shown.</summary>
    [ObservableProperty]
    public partial bool IsBitrateTab { get; set; }

    /// <summary>Gets whether Claude is connected (its actions are off without it).</summary>
    public AiCapability Ai => _ai;

    /// <summary>Gets or sets the loaded detail.</summary>
    [ObservableProperty]
    public partial MediaItemDetail? Detail { get; set; }

    /// <summary>Gets or sets the title.</summary>
    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the subtitle (folder and parts).</summary>
    [ObservableProperty]
    public partial string Subtitle { get; set; } = string.Empty;

    /// <summary>Gets or sets the final score text.</summary>
    [ObservableProperty]
    public partial string FinalText { get; set; } = "—";

    /// <summary>Gets or sets the final tier.</summary>
    [ObservableProperty]
    public partial QualityTier? Tier { get; set; }

    /// <summary>Gets or sets the AI line.</summary>
    [ObservableProperty]
    public partial string AiText { get; set; } = "—";

    /// <summary>Gets or sets the technical score text.</summary>
    [ObservableProperty]
    public partial string TechnicalText { get; set; } = "—";

    /// <summary>Gets or sets the metrics score text.</summary>
    [ObservableProperty]
    public partial string MetricsText { get; set; } = "—";

    /// <summary>Gets or sets a value indicating whether the score is provisional.</summary>
    [ObservableProperty]
    public partial bool IsProvisional { get; set; }

    /// <summary>Gets the note under a score without an AI verdict (without Claude it is the technical score, not a provisional one).</summary>
    public string ProvisionalText => _ai.IsAvailable ? Strings.Detail_Provisional : Strings.Detail_TechnicalOnly;

    /// <summary>Gets the note of the AI tab without a verdict.</summary>
    public string NoVerdictText => _ai.IsAvailable ? Strings.Detail_NoVerdict : Strings.Detail_NoVerdictOffline;

    /// <summary>Gets or sets the selected frame.</summary>
    [ObservableProperty]
    public partial FrameView? SelectedFrame { get; set; }

    /// <summary>Gets or sets the caption of the selected frame.</summary>
    [ObservableProperty]
    public partial string FrameCaption { get; set; } = string.Empty;

    /// <summary>Gets or sets the metrics line of the selected frame.</summary>
    [ObservableProperty]
    public partial string FrameMetrics { get; set; } = string.Empty;

    /// <summary>Gets or sets the user verdict text.</summary>
    [ObservableProperty]
    public partial string UserVerdictText { get; set; } = string.Empty;

    /// <summary>Gets or sets the note for the user verdict.</summary>
    [ObservableProperty]
    public partial string VerdictNote { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether a capture/assessment runs.</summary>
    [ObservableProperty]
    public partial bool IsWorking { get; set; }

    /// <summary>Gets or sets the film's place in the list it was opened from and the keys of the page.</summary>
    [ObservableProperty]
    public partial string KeysText { get; set; } = Strings.Detail_KeysHintAlone;

    /// <summary>Tells the page the list it was opened from and what to do on the way back.</summary>
    /// <param name="films">The list's films in their order on the screen, or <see langword="null"/>.</param>
    /// <param name="back">Called on the way back with the film shown last, or <see langword="null"/>.</param>
    public void OpenedFrom(IReadOnlyList<MediaItemId>? films, Action<MediaItemId>? back)
    {
        _films = films ?? [];
        _back = back;
    }

    /// <summary>Shows the next or the previous film of the list the page was opened from (↑ ↓); it stops at the ends.</summary>
    /// <param name="step">+1 for the next film, −1 for the previous one.</param>
    /// <returns><see langword="true"/> when there is a film to go to.</returns>
    public bool StepFilm(int step)
    {
        var index = IndexOf(_itemId);
        var next = index + step;
        if (index < 0 || next < 0 || next >= _films.Count)
        {
            return false;
        }

        _ = LoadAsync(_films[next]);
        return true;
    }

    private int IndexOf(MediaItemId itemId)
    {
        for (var i = 0; i < _films.Count; i++)
        {
            if (_films[i] == itemId)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Loads an item.</summary>
    /// <param name="itemId">The item.</param>
    /// <returns>A task.</returns>
    public async Task LoadAsync(MediaItemId itemId)
    {
        _itemId = itemId;
        var index = IndexOf(itemId);
        KeysText = index < 0
            ? Strings.Detail_KeysHintAlone
            : string.Format(CultureInfo.CurrentCulture, Strings.Detail_KeysHint, index + 1, _films.Count);

        // ↑ ↓ held down starts a load per film: only the last one shows its film.
        var loading = ++_loading;
        IsBusy = true;
        try
        {
            var detail = await _runner.RunAsync<GetMediaItemDetailHandler, MediaItemDetail?>(h => h.HandleAsync(itemId, CancellationToken.None)).ConfigureAwait(true);
            if (loading != _loading)
            {
                return;
            }

            if (detail is not null)
            {
                Apply(detail);
            }

            var encodes = await _runner.RunAsync<GetTranscodeHistoryHandler, IReadOnlyList<TranscodeEntry>>(h => h.HandleAsync(itemId, CancellationToken.None)).ConfigureAwait(true);
            if (loading != _loading)
            {
                return;
            }

            Encodes.Clear();
            foreach (var entry in encodes)
            {
                Encodes.Add(new EncodeEntryRow(entry));
            }

            await LoadHealthAsync(itemId).ConfigureAwait(true);
            _bitrateItem = null;
            if (IsBitrateTab)
            {
                await LoadBitrateAsync().ConfigureAwait(true);
            }

            _inspectedItem = null;
            FileDetailLines.Clear();
            if (IsTechnicalTab)
            {
                await LoadFileDetailsAsync().ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Loading item {ItemId} failed", itemId);
            _toasts.Show(ToastKind.Error, Strings.Common_Error, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnIsTechnicalTabChanged(bool value)
    {
        if (value)
        {
            _ = LoadFileDetailsAsync();
        }
    }

    /// <summary>Reads everything the item's files say about themselves — once per item while it is shown; nothing is stored.</summary>
    private async Task LoadFileDetailsAsync()
    {
        if (_inspectedItem == _itemId || _itemId == default)
        {
            return;
        }

        var itemId = _itemId;
        _inspectedItem = itemId;
        FileDetailLines.Clear();
        FileDetailsStatus = Strings.FileDetails_Reading;
        try
        {
            var results = await _runner.RunAsync<InspectMediaItemHandler, IReadOnlyList<Result<FileInspection>>>(
                h => Task.Run(() => h.HandleAsync(itemId, CancellationToken.None))).ConfigureAwait(true);
            if (_itemId != itemId)
            {
                return;
            }

            var culture = CultureInfo.CurrentCulture;
            var errors = new List<string>();
            for (var part = 0; part < results.Count; part++)
            {
                if (results[part].IsFailure)
                {
                    errors.Add(results[part].Error!.Message);
                    continue;
                }

                var inspection = results[part].Value;
                if (results.Count > 1)
                {
                    FileDetailLines.Add(new PropertyLine(string.Format(culture, Strings.Detail_Part, part + 1), Path.GetFileName(inspection.Path), true));
                }

                foreach (var section in inspection.Sections)
                {
                    var header = section.Number > 0
                        ? string.Format(culture, DisplayFormat.Enum("FileSection", section.Kind), section.Number)
                        : DisplayFormat.Enum("FileSection", section.Kind);
                    FileDetailLines.Add(new PropertyLine(header, string.Empty, true));
                    foreach (var line in section.Lines)
                    {
                        FileDetailLines.Add(new PropertyLine(line.Fact == FileFact.Tag ? line.Name ?? string.Empty : DisplayFormat.Enum("FileFact", line.Fact), line.Value, false));
                    }
                }
            }

            FileDetailsStatus = errors.Count == 0 ? null : string.Join(Environment.NewLine, errors);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The file details of {ItemId} could not be read", itemId);
            FileDetailsStatus = ex.Message;
        }
    }

    partial void OnIsBitrateTabChanged(bool value)
    {
        if (value)
        {
            _ = LoadBitrateAsync();
        }
    }

    private async Task LoadBitrateAsync()
    {
        if (_bitrateItem == _itemId || _itemId == default)
        {
            return;
        }

        _bitrateItem = _itemId;
        await Bitrate.LoadItemAsync(_itemId, Detail?.Kind == MediaItemKind.Episode).ConfigureAwait(true);
    }

    private async Task LoadHealthAsync(MediaItemId itemId)
    {
        var rows = await _runner.RunAsync<Application.Health.GetItemHealthHandler, IReadOnlyList<Application.Health.HealthRow>>(h => h.HandleAsync(itemId, CancellationToken.None))
            .ConfigureAwait(true);
        HealthLines.Clear();
        foreach (var row in rows)
        {
            var file = new HealthFileRow(row);
            if (file.Findings.Count == 0)
            {
                // "No finding" only after a check that ran; a file never checked or whose check failed says so.
                HealthLines.Add(string.Format(CultureInfo.CurrentCulture, row.IsChecked ? Strings.Detail_HealthFine : Strings.Detail_HealthNotChecked,
                    System.IO.Path.GetFileName(row.File.Path), file.CheckedText));
                continue;
            }

            foreach (var finding in file.Findings)
            {
                HealthLines.Add($"{finding.SeverityText} · {System.IO.Path.GetFileName(row.File.Path)}: {finding.Text}");
            }
        }
    }

    [RelayCommand]
    private async Task CheckHealthAsync()
    {
        IsBusy = true;
        try
        {
            var rows = await _runner.RunAsync<Application.Health.GetItemHealthHandler, IReadOnlyList<Application.Health.HealthRow>>(h => h.HandleAsync(_itemId, CancellationToken.None))
                .ConfigureAwait(true);
            var files = rows.Select(row => row.File.FileId).ToList();
            await _runner.RunAsync<Application.Health.CheckFileHealthHandler, Application.Health.HealthCheckReport>(h =>
                Task.Run(() => h.HandleAsync(new Application.Health.CheckFileHealthCommand(Files: files), null, CancellationToken.None))).ConfigureAwait(true);
            await LoadHealthAsync(_itemId).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Health check of item {ItemId} failed", _itemId);
            _toasts.Show(ToastKind.Error, Strings.Health_Title, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Selects the next or the previous frame (wraps around; the Review page's ← → keys).</summary>
    /// <param name="step">+1 for the next frame, −1 for the previous one.</param>
    /// <returns><see langword="true"/> when there is a frame to go to.</returns>
    public bool StepFrame(int step)
    {
        if (Frames.Count == 0)
        {
            return false;
        }

        var index = SelectedFrame is { } current ? Frames.IndexOf(current) : -1;
        SelectedFrame = Frames[((index < 0 ? 0 : index + step) % Frames.Count + Frames.Count) % Frames.Count];
        return true;
    }

    partial void OnSelectedFrameChanged(FrameView? value)
    {
        if (value is null)
        {
            FrameCaption = string.Empty;
            FrameMetrics = string.Empty;
            return;
        }

        var culture = CultureInfo.CurrentCulture;
        var time = value.Timestamp.ToString(@"h\:mm\:ss", culture);
        FrameCaption = value.Kind == FrameKind.NativeCrop
            ? string.Format(culture, Strings.Detail_CropInfo, time)
            : string.Format(culture, Strings.Detail_FrameInfo, value.Index, time, value.PartNumber);
        if (value.TonemapMethod != TonemapMethod.None)
        {
            FrameCaption += " · " + string.Format(culture, Strings.Detail_Tonemapped, value.TonemapMethod);
        }

        FrameMetrics = string.Format(culture, Strings.Detail_MetricsLine, value.Metrics.LumaAverage, value.Metrics.LumaMinimum,
            value.Metrics.SaturationAverage, value.Metrics.Blur, value.Metrics.Blockiness)
            + (value.AiNote is null ? string.Empty : "\n" + value.AiNote);
    }

    /// <summary>Back to the list (also Esc): the list selects the film shown last, not the one first opened.</summary>
    [RelayCommand]
    private void Back()
    {
        _back?.Invoke(_itemId);
        _navigator.GoBack();
    }

    /// <summary>Queues the item on the Encode page.</summary>
    [RelayCommand]
    private void AddToEncodeQueue()
    {
        if (_itemId is { } itemId)
        {
            _navigator.ShowEncodeFor([itemId]);
        }
    }

    /// <summary>Shows an encode's output in Explorer.</summary>
    /// <param name="row">The encode.</param>
    [RelayCommand]
    private void OpenEncodeOutput(EncodeEntryRow? row)
    {
        if (row is not null)
        {
            _dialogs.OpenInExplorer(File.Exists(row.OutputPath) ? row.OutputPath : Path.GetDirectoryName(row.OutputPath) ?? row.OutputPath);
        }
    }

    [RelayCommand]
    private Task CaptureAsync() => RunCaptureAsync(reRoll: false);

    [RelayCommand]
    private async Task ReRollAsync()
    {
        // New frames delete the earlier analyses with their AI verdicts — asked when verdicts (usage spent) would go.
        if (Verdicts.Count > 0 && !await _dialogs.ConfirmAsync(Strings.ReRoll_Title,
                string.Format(CultureInfo.CurrentCulture, Strings.ReRoll_FilmQuestion, Verdicts.Count, Math.Max(0, History.Count - 1)),
                Strings.ReRoll_Yes, Strings.Common_Cancel).ConfigureAwait(true))
        {
            return;
        }

        await RunCaptureAsync(reRoll: true).ConfigureAwait(true);
    }

    [RelayCommand]
    private Task AssessAsync() => RunAssessAsync(secondOpinion: false);

    [RelayCommand]
    private Task SecondOpinionAsync() => RunAssessAsync(secondOpinion: true);

    /// <summary>
    /// Reports a wrong or inappropriate AI verdict to the developer (Microsoft Store policy 11.16): shows the report — the verdict's text,
    /// score, model and the app's version, never the title, files or frames — and opens it as an e-mail or a GitHub issue; the user
    /// sends it.
    /// </summary>
    /// <param name="verdict">The verdict.</param>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task ReportVerdictAsync(VerdictView? verdict)
    {
        if (verdict is null)
        {
            return;
        }

        var version = typeof(ItemDetailViewModel).Assembly.GetName().Version?.ToString(3) ?? "?";
        var subject = AiVerdictReport.Subject(version);
        var body = AiVerdictReport.Body(verdict, version);
        var mail = AiVerdictReport.Mail(AiReportChannels.SupportEmail, subject, body);
        var issue = AiVerdictReport.Issue(AiReportChannels.IssuesPage, subject, body);
        var model = new AiReportModel(body, mail is null || issue is null ? Strings.Report_NotSetUp : null);
        var choice = await _dialogs.ChooseAsync(Strings.Report_Title, model, Strings.Report_ByMail, mail is not null, Strings.Report_ByIssue, issue is not null,
            Strings.Report_Close).ConfigureAwait(true);
        switch (choice)
        {
            case 1 when mail is not null:
                _logger.LogInformation("A wrong AI verdict ({Model}, {Assessed}) is reported by e-mail", verdict.ModelId, verdict.AssessedAtUtc);
                if (_dialogs.OpenMail(mail))
                {
                    _toasts.Show(ToastKind.Info, Strings.Report_Title, Strings.Report_MailOpened);
                }
                else
                {
                    _toasts.Show(ToastKind.Warning, Strings.Report_Title, Strings.Report_MailFailed);
                }

                break;
            case 2 when issue is not null:
                _logger.LogInformation("A wrong AI verdict ({Model}, {Assessed}) is reported as a GitHub issue", verdict.ModelId, verdict.AssessedAtUtc);
                _dialogs.OpenWebPage(issue);
                _toasts.Show(ToastKind.Info, Strings.Report_Title, Strings.Report_IssueOpened);
                break;
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (Detail is not null)
        {
            _dialogs.OpenInExplorer(Detail.Files.FirstOrDefault()?.AbsolutePath ?? Detail.AbsoluteFolder);
        }
    }

    [RelayCommand]
    private void Play()
    {
        if (Detail?.Files.FirstOrDefault() is { } file)
        {
            _dialogs.Play(file.AbsolutePath);
        }
    }

    [RelayCommand]
    private async Task SetVerdictAsync(string kind)
    {
        UserVerdictKind? verdict = Enum.TryParse<UserVerdictKind>(kind, out var parsed) ? parsed : null;
        var result = await _runner.RunAsync<SetUserVerdictHandler, Result>(
            h => h.HandleAsync(new SetUserVerdictCommand(_itemId, verdict, VerdictNote), CancellationToken.None)).ConfigureAwait(true);
        if (result.IsFailure)
        {
            _toasts.Show(ToastKind.Error, Strings.Common_Error, result.Error!.Message);
        }

        await LoadAsync(_itemId).ConfigureAwait(true);
    }

    private async Task RunCaptureAsync(bool reRoll)
    {
        IsWorking = true;
        try
        {
            var result = await _runner.RunAsync<CaptureFramesHandler, Result<CaptureReport>>(
                h => Task.Run(() => h.HandleAsync(new CaptureFramesCommand(_itemId, reRoll, DeleteEarlier: reRoll), CancellationToken.None))).ConfigureAwait(true);
            if (result.IsFailure)
            {
                _toasts.Show(ToastKind.Error, Title, result.Error!.Message);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Capture failed for {ItemId}", _itemId);
            _toasts.Show(ToastKind.Error, Title, ex.Message);
        }
        finally
        {
            IsWorking = false;
        }

        await LoadAsync(_itemId).ConfigureAwait(true);
    }

    private async Task RunAssessAsync(bool secondOpinion)
    {
        if (!_ai.IsAvailable)
        {
            return;
        }

        IsWorking = true;
        try
        {
            var result = await _runner.RunAsync<AssessQualityHandler, Result<AssessmentReport>>(
                h => Task.Run(() => h.HandleAsync(new AssessQualityCommand(_itemId, null, secondOpinion), CancellationToken.None))).ConfigureAwait(true);
            if (result.IsFailure)
            {
                _toasts.Show(ToastKind.Error, Title, result.Error!.Message);
            }
            else if (result.Value.Failure == AiFailureKind.ProviderUnavailable)
            {
                _ai.MarkUnavailable(result.Value.ErrorMessage);
                _toasts.Show(ToastKind.Warning, Strings.Claude_NotConnected, Strings.Claude_NotConnectedHint);
            }
            else if (!result.Value.IsSuccess)
            {
                _toasts.Show(ToastKind.Warning, Title, string.Format(CultureInfo.CurrentCulture, Strings.Detail_AssessFailed, DisplayFormat.Enum("AiFailure", result.Value.Failure), result.Value.ErrorMessage));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Assessment failed for {ItemId}", _itemId);
            _toasts.Show(ToastKind.Error, Title, ex.Message);
        }
        finally
        {
            IsWorking = false;
        }

        await LoadAsync(_itemId).ConfigureAwait(true);
    }

    private void Apply(MediaItemDetail detail)
    {
        var culture = CultureInfo.CurrentCulture;
        Detail = detail;
        Title = detail.Kind == MediaItemKind.Episode && detail.Episode is { } episode
            ? $"{detail.Title.DisplayTitle} {episode.Code}{(episode.EpisodeTitle is null ? string.Empty : " - " + episode.EpisodeTitle)}"
            : detail.Title.DisplayTitle;
        var extras = new List<string> { detail.AbsoluteFolder, string.Format(culture, Strings.Detail_PartCount, detail.Files.Count) };
        if (detail.Title.Edition is { } edition)
        {
            extras.Add(string.Format(culture, Strings.Detail_Edition, edition));
        }

        if (detail.Title.CollectionName is { } collection)
        {
            extras.Add(string.Format(culture, Strings.Detail_Collection, collection));
        }

        Subtitle = string.Join("  ·  ", extras);
        FinalText = DisplayFormat.Score(detail.Quality?.FinalScore);
        Tier = detail.Quality?.Tier;
        IsProvisional = detail.Quality?.IsProvisional ?? false;
        AiText = detail.Quality?.AiScore is { } ai
            ? string.Create(culture, $"{ai} · {DisplayFormat.Enum("Source", detail.Quality.SourceType)} · {string.Format(CultureInfo.InvariantCulture, Strings.Detail_Confidence, detail.Quality.AiConfidence ?? 0)}")
            : Strings.Common_None;
        TechnicalText = DisplayFormat.Score(detail.TechnicalScore);
        MetricsText = DisplayFormat.Score(detail.Quality?.MetricsScore);
        UserVerdictText = detail.UserVerdict is { } verdict ? DisplayFormat.Enum("Verdict", verdict.Kind) : Strings.Common_None;
        VerdictNote = detail.UserVerdict?.Note ?? string.Empty;

        Frames.Clear();
        foreach (var frame in detail.Frames)
        {
            Frames.Add(frame);
        }

        SelectedFrame = Frames.FirstOrDefault();

        TechnicalLines.Clear();
        foreach (var file in detail.Files)
        {
            TechnicalLines.Add(new PropertyLine(string.Format(culture, Strings.Detail_Part, file.PartNumber), file.AbsolutePath, true));
            TechnicalLines.Add(new PropertyLine(Strings.Detail_Size, DisplayFormat.Size(file.SizeBytes), false));
            if (file.Profile is { } p)
            {
                var v = p.Video;
                TechnicalLines.Add(new PropertyLine(Strings.Detail_Container, p.Container, false));
                TechnicalLines.Add(new PropertyLine(Strings.Detail_Duration, DisplayFormat.Duration(p.Duration.TotalSeconds), false));
                TechnicalLines.Add(new PropertyLine(Strings.Detail_OverallBitrate, p.OverallBitrate is { } b ? string.Create(culture, $"{b / 1000:N0} kbps") : Strings.Common_None, false));
                TechnicalLines.Add(new PropertyLine(Strings.Detail_Video,
                    string.Create(culture, $"{v.Codec} {v.Profile} · {v.Width}×{v.Height} (DAR {v.DisplayAspectRatio}) · {v.FrameRate:0.###} fps · {v.BitDepth}-bit {v.PixelFormat}"), false));
                TechnicalLines.Add(new PropertyLine(Strings.Detail_DynamicRange,
                    string.Create(culture, $"{v.HdrFormat}{(v.DolbyVisionProfile is { } dv ? $" (profile {dv}, BL compatibility {v.DolbyVisionBaseLayerCompatibilityId})" : string.Empty)} · {v.ColorPrimaries} / {v.ColorTransfer}"), false));
                TechnicalLines.Add(new PropertyLine(Strings.Detail_Format, p.FormatLabel + (p.BitsPerPixel is { } bpp ? string.Create(culture, $" · {bpp:0.000} bits/pixel") : string.Empty), false));
                TechnicalLines.Add(new PropertyLine(Strings.Detail_Audio,
                    string.Join(", ", p.AudioStreams.Select(a => string.Create(culture, $"{a.Codec} {a.Channels}ch{(a.Language is null ? string.Empty : " " + a.Language)}"))), false));
            }
            else if (file.ProbeError is not null)
            {
                TechnicalLines.Add(new PropertyLine(Strings.Detail_ProbeError, file.ProbeError, false));
            }
        }

        if (detail.Subtitles.Count > 0)
        {
            TechnicalLines.Add(new PropertyLine(Strings.Detail_Subtitles,
                string.Join(", ", detail.Subtitles.Select(s => $"{s.LanguageCode ?? "?"} ({s.Format})")), true));
        }

        Verdicts.Clear();
        foreach (var view in detail.Verdicts)
        {
            Verdicts.Add(view);
        }

        History.Clear();
        foreach (var entry in detail.History)
        {
            History.Add(entry);
        }
    }
}

/// <summary>A label/value line of the technical tab.</summary>
/// <param name="Label">Label.</param>
/// <param name="Value">Value.</param>
/// <param name="IsHeader">Whether the line starts a new group.</param>
public sealed record PropertyLine(string Label, string Value, bool IsHeader);
