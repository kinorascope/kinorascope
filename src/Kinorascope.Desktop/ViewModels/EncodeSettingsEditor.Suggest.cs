using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kinorascope.Application.Transcoding;
using Kinorascope.Desktop.Controls;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>
/// <em>Analyse &amp; suggest</em> of the settings editor: the quality search on samples
/// spread over the film proposes the highest CRF that reaches the VMAF target. It runs in the app's analysis line
/// (<see cref="TranscodeSuggestRunner"/>, first in line) — selecting another entry does not stop it — and its result is stored with
/// the entry; <em>Accept this CRF</em> stores it at once. While it runs: elapsed and remaining time, the probe in progress, the CRF
/// range still open and every finished probe in a table and a chart; optionally the found CRF at the neighbouring speeds.
/// </summary>
public sealed partial class EncodeSettingsEditor
{
    private TranscodeSuggestion? _suggestion;
    private bool _inLine;
    private bool _cancelRequested;

    // The settings the analysis in the line was asked with, and — once it ended without storing a suggestion (stopped) — the same
    // settings for the rows it measured, which can still be used.
    private TranscodeSettings? _runSettings;
    private TranscodeSettings? _stoppedRun;

    /// <summary>Gets the probes of the analysis (filled while it runs, or from the stored suggestion).</summary>
    public ObservableCollection<SuggestProbeRow> Probes { get; } = [];

    /// <summary>Gets the chart points quality vs. file size (probes and tries).</summary>
    public ObservableCollection<ChartPoint> SizeChartPoints { get; } = [];

    /// <summary>Gets the chart points quality vs. encode time, bubble = file size (probes and tries).</summary>
    public ObservableCollection<ChartPoint> TimeChartPoints { get; } = [];

    /// <summary>Gets or sets a value indicating whether the thorough search (6 × 20 s) runs instead of the quick one (4 × 10 s).</summary>
    [ObservableProperty]
    public partial bool SuggestThorough { get; set; }

    /// <summary>Gets or sets a value indicating whether the found CRF is also measured at the neighbouring presets.</summary>
    [ObservableProperty]
    public partial bool CompareSpeeds { get; set; }

    /// <summary>Gets or sets the VMAF target.</summary>
    [ObservableProperty]
    public partial double? VmafTarget { get; set; } = QualityPolicy.DefaultVmafTarget;

    /// <summary>Gets or sets a value indicating whether the analysis of this entry runs or waits in the line.</summary>
    [ObservableProperty]
    public partial bool IsSuggesting { get; set; }

    /// <summary>Gets or sets the progress line of the analysis (probe, CRF, sample), its place in the line or its error.</summary>
    [ObservableProperty]
    public partial string SuggestStatus { get; set; } = string.Empty;

    /// <summary>Gets or sets the time line of the analysis (elapsed, remaining).</summary>
    [ObservableProperty]
    public partial string SuggestTiming { get; set; } = string.Empty;

    /// <summary>Gets or sets the open CRF range of the search.</summary>
    [ObservableProperty]
    public partial string SuggestRange { get; set; } = string.Empty;

    /// <summary>Gets or sets the share of the analysis done (0–100, from the elapsed and the likely remaining time).</summary>
    [ObservableProperty]
    public partial double SuggestPercent { get; set; }

    /// <summary>Gets or sets the suggestion text.</summary>
    [ObservableProperty]
    public partial string SuggestionText { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the suggestion's whole file in parts — the video measured by the analysis plus the tracks ticked now — or an empty text
    /// before the film is known.
    /// </summary>
    [ObservableProperty]
    public partial string SuggestionSizeText { get; set; } = string.Empty;

    /// <summary>Gets or sets the note under the suggestion (accepted, or measured with other settings).</summary>
    [ObservableProperty]
    public partial string SuggestionNote { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether a suggestion is shown.</summary>
    [ObservableProperty]
    public partial bool HasSuggestion { get; set; }

    /// <summary>Gets or sets a value indicating whether the shown suggestion can be accepted (not yet in the settings).</summary>
    [ObservableProperty]
    public partial bool CanAcceptSuggestion { get; set; }

    /// <summary>Gets or sets the other point the user may prefer (the smallest at the target, or the balanced one), or an empty text.</summary>
    [ObservableProperty]
    public partial string SuggestionAltText { get; set; } = string.Empty;

    /// <summary>Gets or sets the caption of the button that uses the other point.</summary>
    [ObservableProperty]
    public partial string AlternativeButtonText { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the other point can be used (it is not in the settings).</summary>
    [ObservableProperty]
    public partial bool CanUseAlternative { get; set; }

    /// <summary>Gets or sets how the suggestion was chosen (the aim, the weakest sample, balancing), or an empty text.</summary>
    [ObservableProperty]
    public partial string SuggestionRulesText { get; set; } = string.Empty;

    /// <summary>Gets a value indicating whether there is anything to chart.</summary>
    public bool HasChart => SizeChartPoints.Count > 0;

    /// <summary>Gets the charts' legend: each encoder's search, the test segments, the other speeds.</summary>
    public string ChartLegend => SuggestionTexts.ChartLegend(Probes.Select(row => row.Probe.Encoder));

    /// <summary>
    /// Gets the largest video worth encoding in GB — the file's limit less the tracks ticked now (the vertical line of the chart, which shows
    /// the video alone), or NaN when unknown.
    /// </summary>
    public double SizeLimitGb => SizeLimitBytes > 0 && _plan is { } plan && SizeLimitBytes > plan.OtherStreamsBytes
        ? (SizeLimitBytes - plan.OtherStreamsBytes) / 1e9
        : double.NaN;

    /// <summary>Gets the label of the size limit line (e.g. <c>−20 % of the original</c>).</summary>
    public string SizeLimitText => string.Format(CultureInfo.CurrentCulture, Strings.Encode_ChartSizeLimit, RequiredSaving);

    private double RequiredSaving => _suggestion is { SizeLimitBytes: > 0 } stored
        ? stored.MinimumSavingPercent
        : _settings.Current.Encode?.RequiredSavingPercent ?? SuggestionPolicy.DefaultRequiredSavingPercent;

    private long SizeLimitBytes => _suggestion is { SizeLimitBytes: > 0 } stored ? stored.SizeLimitBytes : SuggestionPolicy.SizeLimit(SourceBytes, RequiredSaving);

    /// <summary>Gets the entry this editor changes.</summary>
    public TranscodeEntryId EntryId => _row.Id;

    private double Target => VmafTarget is > 50 and <= 100 ? VmafTarget.Value : QualityPolicy.DefaultVmafTarget;

    private long SourceBytes => _source?.SizeBytes ?? _suggestion?.SourceBytes ?? 0;

    private long SourceVideoBytes => _source is { } source ? FileSizePolicy.SourceVideoBytes(source) : 0;

    /// <summary>Returns a probe's video for the whole film (its measured rate × the film's length), or <see langword="null"/> before the film is known.</summary>
    private long? VideoOf(SuggestProbe probe) =>
        _source is { Duration.TotalSeconds: > 0 } source && probe.Probe.BytesPerSecond > 0 ? FileSizePolicy.VideoBytes(probe.Probe.BytesPerSecond, source.Duration) : null;

    /// <summary>Returns a probe's whole file with the tracks ticked now (the analysis's own projection before the first preview).</summary>
    private long FileBytes(SuggestProbe probe) => VideoOf(probe) is { } video && _plan is { } plan ? video + plan.OtherStreamsBytes : probe.ExpectedBytes;

    private SuggestProbeRow ProbeRow(SuggestProbe probe, bool isSuggested, double target, int order, TranscodeSuggestion? suggestion = null, bool stopped = false) =>
        new(probe, VideoOf(probe), SourceVideoBytes, isSuggested, SizeLimitBytes, target, order, suggestion, stopped);

    /// <summary>Applies the analysis line's state of this entry (called twice a second by the page).</summary>
    /// <param name="state">The state, or <see langword="null"/> when the entry is not in the line.</param>
    /// <param name="waitsForEncode">The film being encoded while the line waits for it (one after the other), or <see langword="null"/>.</param>
    public void ApplyAnalysis(SuggestRunState? state, string? waitsForEncode = null)
    {
        if (state is { Stage: SuggestRunStage.Waiting or SuggestRunStage.Running })
        {
            if (!_inLine)
            {
                _inLine = true;
                _cancelRequested = false;
                _stoppedRun = null;
                IsSuggesting = true;
                HasSuggestion = false;
                SuggestionText = string.Empty;
                SuggestionNote = string.Empty;
                Probes.Clear();
                RefreshCharts();
            }

            _runSettings = state.Request.Settings;

            if (state.Stage == SuggestRunStage.Waiting)
            {
                SuggestStatus = waitsForEncode is null
                    ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_SuggestQueued, state.Place)
                    : string.Format(CultureInfo.CurrentCulture, Strings.Encode_SuggestWaitsForEncode, waitsForEncode, state.Place);
                SuggestTiming = string.Empty;
                SuggestRange = string.Empty;
                SuggestPercent = 0;
                return;
            }

            if (state.Probes.Count != Probes.Count)
            {
                Probes.Clear();
                foreach (var (probe, index) in state.Probes.Select((probe, index) => (probe, index)))
                {
                    Probes.Add(ProbeRow(probe, false, Target, index + 1));
                }

                RefreshCharts();
            }

            if (state.Progress is { } progress)
            {
                ShowProgress(progress);
            }
            else
            {
                SuggestStatus = Strings.Encode_RowAnalysingStart;
            }

            return;
        }

        if (_inLine)
        {
            // The analysis ended: the stored suggestion is shown (again after the queue reloads with the new one).
            _inLine = false;
            IsSuggesting = false;
            SuggestTiming = string.Empty;
            SuggestRange = string.Empty;
            SuggestPercent = 0;
            SuggestStatus = state is { Stage: SuggestRunStage.Failed, Error: { } error } ? error : _cancelRequested ? Strings.Encode_SuggestCancelled : string.Empty;
            _suggestion = null;
            ShowStoredSuggestion();
            KeepStoppedRun();
        }
        else if (state is { Stage: SuggestRunStage.Failed, Error: { } failed } && SuggestStatus.Length == 0)
        {
            SuggestStatus = failed;
        }
    }

    /// <summary>Shows the entry's stored suggestion (when the editor opens, after an analysis, after the queue reloads).</summary>
    public void ShowStoredSuggestion()
    {
        if (_inLine)
        {
            return;
        }

        var suggestion = _row.Entry.Suggestion;
        if (suggestion is null)
        {
            if (_suggestion is not null)
            {
                _suggestion = null;
                _stoppedRun = null;
                HasSuggestion = false;
                Probes.Clear();
                RefreshCharts();
            }

            return;
        }

        if (_suggestion is { } shown && shown.AnalysedAtUtc == suggestion.AnalysedAtUtc)
        {
            // The same analysis, perhaps with the point the user chose since.
            _suggestion = suggestion;
            UpdateSuggestionNote();
            return;
        }

        _suggestion = suggestion;
        VmafTarget = suggestion.VmafTarget;
        SuggestThorough = suggestion.Thorough;
        FillSuggestion(suggestion);

        // The estimate and the expected quality now come from the analysis's probes.
        if (!_loading)
        {
            Changed();
        }
    }

    /// <summary>
    /// The analysis ended without storing a suggestion (stopped — needed only x265, not the AV1 search): the
    /// rows it measured stay and each search point can still be used.
    /// </summary>
    private void KeepStoppedRun()
    {
        if (_suggestion is not null || _runSettings is not { } asked || Probes.Count == 0)
        {
            return;
        }

        _stoppedRun = asked;
        // The rows are in the order of measuring (as the analysis showed them).
        var probes = Probes.Select(row => row.Probe).ToList();
        Probes.Clear();
        foreach (var (probe, index) in probes.Select((probe, index) => (probe, index)))
        {
            Probes.Add(ProbeRow(probe, false, Target, index + 1, stopped: true));
        }

        if (SuggestStatus.Length == 0 || SuggestStatus == Strings.Encode_SuggestCancelled)
        {
            SuggestStatus = Strings.Encode_SuggestStoppedUse;
        }
    }

    /// <summary>Shows a suggestion: its text, every probe in the table and the charts.</summary>
    /// <param name="suggestion">The suggestion.</param>
    private void FillSuggestion(TranscodeSuggestion suggestion)
    {
        if (_stoppedRun is not null)
        {
            _stoppedRun = null;
            if (SuggestStatus == Strings.Encode_SuggestStoppedUse)
            {
                SuggestStatus = string.Empty;
            }
        }

        HasSuggestion = true;
        ShowSuggestionText(suggestion);
        SuggestionRulesText = SuggestionTexts.Rules(suggestion);

        // The suggested encoder first, each encoder's search by CRF, its other speeds after it; # is the order of measuring (the user
        // read the table sorted by CRF as "30 measured after 29 failed" — it was measured before 28 and 29).
        Probes.Clear();
        var results = suggestion.Results.ToList();
        foreach (var probe in suggestion.Results.OrderBy(result => result.Encoder != suggestion.Settings.Encoder).ThenBy(result => result.Encoder)
                     .ThenBy(result => result.IsSpeedComparison).ThenBy(result => result.Probe.Crf))
        {
            Probes.Add(ProbeRow(probe, suggestion.IsBest(probe), suggestion.VmafTarget, results.IndexOf(probe) + 1, suggestion));
        }

        RefreshCharts();
        UpdateSuggestionNote();
    }

    /// <summary>
    /// Shows the suggestion's texts: its point, the other point, the other encoders and the whole file in parts — every file size with the
    /// tracks ticked now (the video measured by the analysis, the tracks as the settings treat them), so it follows a track unticked later.
    /// </summary>
    /// <param name="suggestion">The suggestion.</param>
    private void ShowSuggestionText(TranscodeSuggestion suggestion)
    {
        var c = CultureInfo.CurrentCulture;
        var multiple = _source is { Duration.TotalSeconds: > 0 } source ? suggestion.Estimate.ExpectedTime.TotalSeconds / source.Duration.TotalSeconds : 0;
        var best = suggestion.Best;
        var bestFile = suggestion.BestResult is { } bestResult ? FileBytes(bestResult) : suggestion.Estimate.ExpectedBytes;
        var gb = bestFile / 1e9;
        var change = SizeChange(bestFile, suggestion.SourceBytes);
        var time = Format.Duration(suggestion.Estimate.ExpectedTime);
        var took = Format.Duration(suggestion.Elapsed);
        var crf = SuggestionTexts.Crf(suggestion);
        SuggestionText = suggestion.CopyVideo
            ? string.Format(c, Strings.Encode_SuggestionCopy, suggestion.VmafTarget, suggestion.MinimumSavingPercent, crf, best.Vmaf, suggestion.SizeChangePercent, took)
            : SuggestionTexts.WithEncoders(suggestion, !suggestion.FitsSizeLimit
            ? string.Format(c, Strings.Encode_SuggestionNotWorth, crf, gb, change,
                suggestion.SizeLimitBytes > 0 ? suggestion.MinimumSavingPercent : SuggestionPolicy.MinimumSavingPercent, took)
            : suggestion.ReachedTarget
                ? string.Format(c, Strings.Encode_SuggestionText, crf, best.Vmaf, suggestion.VmafTarget, best.LowestSample, gb, change, time, multiple, took)
                : suggestion.MissedBecauseOfSize
                    ? string.Format(c, Strings.Encode_SuggestionSmaller, suggestion.VmafTarget, suggestion.MinimumSavingPercent, crf, best.Vmaf,
                        best.LowestSample, gb, change, time, multiple, took)
                    : string.Format(c, Strings.Encode_SuggestionMissed, crf, best.Vmaf, suggestion.VmafTarget, best.LowestSample, gb, change, time, multiple, took),
              fileBytes: FileBytes);

        // The whole file in parts (a copied video keeps the original's).
        SuggestionSizeText = !suggestion.CopyVideo && suggestion.BestResult is { } suggestedPoint && VideoOf(suggestedPoint) is { } video && _plan is { } plan
            ? FileSizeTexts.Whole(FileSizePolicy.Of(plan, video), suggestion.SourceBytes)
            : string.Empty;

        // The other point.
        SuggestionAltText = string.Empty;
        AlternativeButtonText = string.Empty;
        if (suggestion.Alternative is { } alternative && suggestion.BestResult is { } suggested)
        {
            var balancedSuggested = suggestion.Balanced is { } balanced && Math.Abs(balanced.Crf - best.Crf) < 0.01;
            var (smaller, bigger) = balancedSuggested ? (alternative, suggested) : (suggested, alternative);
            SuggestionAltText = string.Format(c, balancedSuggested ? Strings.Encode_SuggestAltSmallest : Strings.Encode_SuggestAltBalanced,
                SuggestionTexts.Crf(suggestion, alternative.Encoder, alternative.Probe.Crf), alternative.Probe.Vmaf, alternative.Probe.LowestSample, FileBytes(alternative) / 1e9,
                SizeChange(FileBytes(alternative), suggestion.SourceBytes), (FileBytes(bigger) - FileBytes(smaller)) / 1e9, bigger.Probe.Vmaf - smaller.Probe.Vmaf);
            AlternativeButtonText = balancedSuggested ? Strings.Encode_SuggestUseSmallest : Strings.Encode_SuggestUseBalanced;
        }
    }

    [RelayCommand]
    private async Task SuggestAsync()
    {
        if (IsSuggesting || !await _confirmAnalysis().ConfigureAwait(true))
        {
            return;
        }

        // First in the analysis line, with the editor's current values (also the ones not applied yet).
        _suggestions.Enqueue([new SuggestRequest(_row.Id, _row.Title, Build(), Target, SuggestThorough, CompareSpeeds)], first: true);
        ApplyAnalysis(_suggestions.Snapshot.Of(_row.Id));
    }

    /// <summary>
    /// Stops the analysis of this entry: the probes it measured make its suggestion — asked first when the film has an earlier analysis (a stop
    /// must not bring an earlier quick analysis back and lose the new probes).
    /// </summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task CancelSuggestAsync()
    {
        if (await _keepMeasured(_row.Id).ConfigureAwait(true) is not { } keep)
        {
            return; // the user goes on measuring
        }

        _cancelRequested = !keep;
        _suggestions.Cancel(_row.Id, keep);
    }

    /// <summary>Accepts the suggestion: the measured CRF (and video settings) into the editor, stored on the entry at once.</summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    private async Task ApplySuggestionAsync()
    {
        if (_suggestion is not { } suggestion)
        {
            return;
        }

        Load(SuggestionPolicy.Apply(Build(), suggestion));
        _loading = false;
        _measurement = suggestion.Measurement;
        _measuredSettings = Build();
        _measuredByTry = false;
        await SaveAsync("editor — Accept this CRF").ConfigureAwait(true);
        await PreviewAsync().ConfigureAwait(true);
    }

    /// <summary>Uses the other point of the analysis (the smallest at the target, or the balanced one).</summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    private Task UseAlternativeAsync() =>
        _suggestion?.Alternative is { } alternative
            ? UsePointAsync(alternative, $"editor — {AlternativeButtonText} (CRF {alternative.Probe.Crf.ToString("0.#", CultureInfo.InvariantCulture)})")
            : Task.CompletedTask;

    /// <summary>Uses a measured point of the table ("Use this CRF").</summary>
    /// <param name="row">The row.</param>
    /// <returns>A task.</returns>
    [RelayCommand]
    private Task UseProbeAsync(SuggestProbeRow? row) =>
        row is not { CanUse: true } ? Task.CompletedTask
        : _suggestion is not null ? UsePointAsync(row.Probe, $"editor — Use CRF {row.Probe.Probe.Crf.ToString("0.#", CultureInfo.InvariantCulture)} of the analysis")
        : _stoppedRun is { } analysed ? UseStoppedPointAsync(row.Probe, analysed,
            $"editor — Use CRF {row.Probe.Probe.Crf.ToString("0.#", CultureInfo.InvariantCulture)} of the stopped analysis ({QualityPolicy.EncoderName(row.Probe.Encoder)} {QualityPolicy.SpeedName(row.Probe.Encoder, row.Probe.Preset)})")
        : Task.CompletedTask;

    /// <summary>
    /// Puts a point of an analysis stopped before its suggestion into the settings and stores them at once — its encoder, CRF and speed
    /// with goal <em>Quality target</em>, so that the speed stays as measured. Not learned from:
    /// there is no suggestion to compare the choice with.
    /// </summary>
    private async Task UseStoppedPointAsync(SuggestProbe point, TranscodeSettings analysed, string origin)
    {
        if (IsSuggesting)
        {
            return;
        }

        Load(SuggestionPolicy.ApplyStopped(Build(), analysed, point));
        _loading = false;
        _measurement = new SegmentMeasurement(point.Probe.Fps, point.Probe.BytesPerSecond, point.Preset);
        _measuredSettings = Build();
        _measuredByTry = false;
        await SaveAsync(origin).ConfigureAwait(true);
        await PreviewAsync().ConfigureAwait(true);
    }

    /// <summary>Puts a measured point of the analysis into the settings and stores them at once (the user's choice, learned from).</summary>
    private async Task UsePointAsync(SuggestProbe point, string origin)
    {
        if (_suggestion is not { } suggestion || IsSuggesting)
        {
            return;
        }

        Load(SuggestionPolicy.Apply(Build(), suggestion, point));
        _loading = false;
        _measurement = new SegmentMeasurement(point.Probe.Fps, point.Probe.BytesPerSecond, point.Preset);
        _measuredSettings = Build();
        _measuredByTry = false;
        await SaveAsync(origin, suggestion.IsBest(point) ? null : new SuggestPoint(point.Encoder, point.Probe.Crf)).ConfigureAwait(true);
        await PreviewAsync().ConfigureAwait(true);
    }

    private static double SizeChange(long bytes, long sourceBytes) => sourceBytes > 0 ? 100.0 * (bytes - sourceBytes) / sourceBytes : 0;

    /// <summary>Opens the guide: what the settings do, with every measurement of this film.</summary>
    [RelayCommand]
    private void OpenGuide() =>
        DialogService.ShowGuide(new EncodeGuideViewModel(_row.Title, SizeChartPoints, TimeChartPoints, Target, Probes.Select(row => row.Probe).ToList(), ChartLegend));

    /// <summary>Updates the note and the accept button from the editor's current values.</summary>
    private void UpdateSuggestionNote()
    {
        if (_suggestion is not { } suggestion)
        {
            CanAcceptSuggestion = false;
            SuggestionNote = string.Empty;
            return;
        }

        var current = Build();
        var status = SuggestionPolicy.Status(current, suggestion);

        bool Uses(SuggestProbe? point) => point is not null && current.Encoder == point.Encoder && Math.Abs(current.Quality - point.Probe.Crf) < 0.01;
        var usesSuggested = status == SuggestionStatus.Accepted && (suggestion.CopyVideo || Uses(suggestion.BestResult));
        CanAcceptSuggestion = (status == SuggestionStatus.Outdated || !usesSuggested) && suggestion.CanAccept;
        CanUseAlternative = suggestion.Alternative is { } alternative && (status == SuggestionStatus.Outdated || !Uses(alternative));
        SuggestionNote = status switch
        {
            SuggestionStatus.Accepted when !usesSuggested => string.Format(CultureInfo.CurrentCulture, Strings.Encode_SuggestAcceptedOther,
                SuggestionTexts.Crf(suggestion, current.Encoder, current.Quality), SuggestionTexts.Crf(suggestion)),
            SuggestionStatus.Accepted => Strings.Encode_SuggestAccepted,
            SuggestionStatus.Outdated => string.Format(CultureInfo.CurrentCulture, Strings.Encode_SuggestOutdated, SuggestionTexts.Video(suggestion.Settings)),
            _ => string.Empty,
        };
    }

    private void ShowProgress(SuggestProgress value)
    {
        var preset = $"{QualityPolicy.EncoderName(value.Encoder)} {QualityPolicy.SpeedName(value.Encoder, value.Preset)}";
        SuggestStatus = value.IsSpeedComparison
            ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_SuggestProgressCompare, value.Probe - Probes.Count(row => !row.Probe.IsSpeedComparison),
                Math.Max(1, value.ProbesLikely - Probes.Count(row => !row.Probe.IsSpeedComparison)), value.Crf, preset, SuggestionTexts.Samples(value), value.Samples)
            : string.Format(CultureInfo.CurrentCulture, Strings.Encode_SuggestProgress, value.Probe, Math.Max(value.Probe, value.ProbesLikely),
                Math.Max(value.Probe, value.ProbesAtMost), value.Crf, preset, SuggestionTexts.Samples(value), value.Samples);
        SuggestTiming = value.Remaining is { } remaining
            ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_SuggestTiming, Format.Clock(value.Elapsed), Format.Duration(remaining),
                Format.Duration(value.RemainingAtMost ?? remaining))
            : string.Format(CultureInfo.CurrentCulture, Strings.Encode_SuggestTimingFirst, Format.Clock(value.Elapsed));
        SuggestPercent = value.Remaining is { } left && value.Elapsed + left > TimeSpan.Zero
            ? 100 * value.Elapsed.TotalSeconds / (value.Elapsed + left).TotalSeconds
            : 0;
        SuggestRange = (value.HighestPassing, value.LowestFailing) switch
        {
            ({ } pass, { } fail) => string.Format(CultureInfo.CurrentCulture, Strings.Encode_SuggestRangeBoth, pass, fail),
            ({ } pass, null) => string.Format(CultureInfo.CurrentCulture, Strings.Encode_SuggestRangePass, pass),
            (null, { } fail) => string.Format(CultureInfo.CurrentCulture, Strings.Encode_SuggestRangeFail, fail),
            _ => string.Empty,
        };
    }

    /// <summary>Rebuilds both charts from the probes and the test segment tries.</summary>
    private void RefreshCharts()
    {
        SizeChartPoints.Clear();
        TimeChartPoints.Clear();

        // The video alone, like the table: the tracks are the same at every point and only hid how the video changes.
        var sourceBytes = SourceVideoBytes;
        var encoders = Probes.Select(row => row.Probe.Encoder).Distinct().Count();
        // Each encoder its own colour and curve (two CRF scales are never one line); another speed is a hollow ring of its encoder.
        var items = Probes.Where(row => row.VideoBytes is not null).Select(row => Point(row.Probe.Probe.Vmaf, row.Probe.Probe.LowestSample, row.VideoBytes!.Value, row.Probe.ExpectedTime, row.Probe.Probe.Fps,
                    (encoders > 1 || row.Probe.Encoder == VideoEncoder.SvtAv1 ? QualityPolicy.EncoderName(row.Probe.Encoder) + " " : string.Empty) +
                    $"CRF {row.Probe.Probe.Crf.ToString("0.#", CultureInfo.CurrentCulture)}" +
                    (row.Probe.IsSpeedComparison || Probes.Any(other => other.Probe.Preset != row.Probe.Preset) ? " " + QualityPolicy.SpeedName(row.Probe.Encoder, row.Probe.Preset) : string.Empty),
                    row.Probe.Encoder == VideoEncoder.SvtAv1 ? ChartSeries.SearchAv1 : ChartSeries.Search, row.IsSuggested, row.Probe.IsSpeedComparison))
            .Concat(Tries.Where(row => row.Try.VmafMean is not null && row.Estimate.VideoBytes > 0).Select(row => Point(row.Try.VmafMean!.Value, row.Try.VmafLow ?? row.Try.VmafMean.Value, row.Estimate.VideoBytes,
                row.Estimate.ExpectedTime, row.Try.Fps, $"#{row.Number} {row.SettingsText}", ChartSeries.Tries, false, false)))
            .ToList();
        OnPropertyChanged(nameof(ChartLegend));
        if (items.Count == 0)
        {
            OnPropertyChanged(nameof(HasChart));
            return;
        }

        var largest = items.Max(item => item.Bytes);
        foreach (var point in items)
        {
            SizeChartPoints.Add(new ChartPoint(point.Bytes / 1e9, point.Vmaf, point.Label, point.Series, point.Tooltip, 0, point.Highlight, point.OtherSpeed));
            TimeChartPoints.Add(new ChartPoint(point.Time.TotalHours, point.Vmaf, point.Label, point.Series, point.Tooltip, largest > 0 ? point.Bytes / (double)largest : 0, point.Highlight,
                point.OtherSpeed));
        }

        OnPropertyChanged(nameof(HasChart));
        OnPropertyChanged(nameof(SizeLimitGb));
        OnPropertyChanged(nameof(SizeLimitText));

        (double Vmaf, long Bytes, TimeSpan Time, string Label, ChartSeries Series, string Tooltip, bool Highlight, bool OtherSpeed) Point(
            double vmaf, double weakest, long bytes, TimeSpan time, double fps, string label, ChartSeries series, bool highlight, bool otherSpeed)
        {
            var saving = sourceBytes > 0 ? 100.0 * (bytes - sourceBytes) / sourceBytes : 0;
            var tooltip = string.Format(CultureInfo.CurrentCulture, Strings.Encode_ChartTooltip, label, vmaf, weakest, bytes / 1e9, saving, Format.Duration(time), fps);
            return (vmaf, bytes, time, label, series, tooltip, highlight, otherSpeed);
        }
    }

    /// <summary>Returns the VMAF measured for exactly these video settings (a probe of the stored analysis or a test segment), if any.</summary>
    /// <param name="settings">The settings.</param>
    /// <returns>VMAF and where it comes from.</returns>
    private (double Vmaf, string Source)? MeasuredVmaf(TranscodeSettings settings)
    {
        if (SuggestProbeFor(settings) is { } probe)
        {
            return (probe.Probe.Vmaf, Strings.Encode_QualityFromSuggest);
        }

        var match = Tries.FirstOrDefault(row => row.Try.VmafMean is not null && SameVideo(row.Try.Settings, settings));
        return match is null ? null : (match.Try.VmafMean!.Value, string.Format(CultureInfo.CurrentCulture, Strings.Encode_QualityFromTry, match.Number));
    }

    /// <summary>Returns the probe of the stored analysis that measured exactly these video settings (CRF and preset), if any.</summary>
    /// <param name="settings">The settings.</param>
    /// <returns>The probe, or <see langword="null"/>.</returns>
    private SuggestProbe? SuggestProbeFor(TranscodeSettings settings) =>
        _suggestion is { } suggestion
            ? suggestion.Results.FirstOrDefault(result => SameVideo(suggestion.Settings with { Encoder = result.Encoder, Quality = result.Probe.Crf, Preset = result.Preset }, settings))
            : null;
}

/// <summary>One row of the probe table of <em>Analyse &amp; suggest</em>.</summary>
/// <param name="probe">The measured point with its projection.</param>
/// <param name="videoBytes">Its video for the whole film, or <see langword="null"/> before the film's length is known.</param>
/// <param name="sourceVideoBytes">The original's video (for the percentage).</param>
/// <param name="isSuggested">Whether it is the suggested CRF.</param>
/// <param name="limitBytes">Largest film size worth encoding, or 0 when unknown.</param>
/// <param name="target">The VMAF target (a VMAF that one decimal would round onto the other side of it is shown with two).</param>
/// <param name="order">When it was measured (1 = first of the analysis), or 0 when unknown.</param>
/// <param name="suggestion">The stored suggestion it belongs to (its rules and points), or <see langword="null"/> while the analysis runs.</param>
/// <param name="stopped">Whether it belongs to an analysis stopped before it stored a suggestion (its points can still be used).</param>
public sealed class SuggestProbeRow(SuggestProbe probe, long? videoBytes, long sourceVideoBytes, bool isSuggested, long limitBytes = 0, double target = double.NaN,
    int order = 0, TranscodeSuggestion? suggestion = null, bool stopped = false)
{
    /// <summary>Gets its video for the whole film (the measured rate × the film's length), or <see langword="null"/> before the film is known.</summary>
    public long? VideoBytes { get; } = videoBytes;

    /// <summary>Gets when it was measured (<c>4</c> = the fourth probe of the analysis), or an empty text.</summary>
    public string OrderText => order > 0 ? order.ToString(CultureInfo.CurrentCulture) : string.Empty;

    /// <summary>Gets the probe.</summary>
    public SuggestProbe Probe { get; } = probe;

    /// <summary>Gets a value indicating whether it is the suggestion.</summary>
    public bool IsSuggested { get; } = isSuggested;

    /// <summary>Gets the CRF.</summary>
    public string CrfText => Probe.Probe.Crf.ToString("0.#", CultureInfo.CurrentCulture);

    /// <summary>Gets the encoder and its speed (e.g. <c>x265 slow</c>, <c>AV1 preset 4</c>).</summary>
    public string SpeedText => $"{QualityPolicy.EncoderName(Probe.Encoder)} {QualityPolicy.SpeedName(Probe.Encoder, Probe.Preset)}";

    /// <summary>Gets the mean VMAF (94.97 against a target of 95 reads <c>94.97</c>, not <c>95.0</c> — a rounded 95.0 hid a film that missed its target).</summary>
    public string VmafText => Probe.Probe.Vmaf.ToString(
        !double.IsNaN(target) && (Math.Round(Probe.Probe.Vmaf, 1, MidpointRounding.AwayFromZero) >= target) != (Probe.Probe.Vmaf >= target) ? "0.00" : "0.0",
        CultureInfo.CurrentCulture);

    /// <summary>Gets the VMAF of the weakest sample.</summary>
    public string WeakestText => Probe.Probe.LowestSample.ToString("0.0", CultureInfo.CurrentCulture);

    /// <summary>
    /// Gets the projected video — without sound and subtitles, which are the same at every point — and its change against the original's
    /// video; <c>–</c> before the film is known.
    /// </summary>
    public string SizeText => VideoBytes is { } video
        ? string.Format(CultureInfo.CurrentCulture, "{0:0.00} GB ({1:+0;-0} %)", video / 1e9, FileSizePolicy.ChangePercent(video, sourceVideoBytes))
        : "–";

    /// <summary>Gets the projected encode time and speed.</summary>
    public string TimeText => string.Format(CultureInfo.CurrentCulture, "{0} · {1:0.0} fps", Format.Duration(Probe.ExpectedTime), Probe.Probe.Fps);

    /// <summary>Gets a value indicating whether the row can be put into the settings (a search point of a stored or a stopped analysis).</summary>
    public bool CanUse => (suggestion is not null || stopped) && !Probe.IsSpeedComparison;

    /// <summary>Gets the result.</summary>
    public string ResultText
    {
        get
        {
            var role = Role();
            if (IsSuggested)
            {
                return role switch
                {
                    "balanced" => Strings.Encode_ProbeSuggestedBalanced,
                    "smallest" when suggestion?.Alternative is not null => Strings.Encode_ProbeSuggestedSmallest,
                    _ => Strings.Encode_ProbeSuggested,
                };
            }

            if (limitBytes > 0 && Probe.ExpectedBytes > limitBytes && !Probe.IsSpeedComparison)
            {
                return Strings.Encode_ProbeTooBig;
            }

            if (role == "balanced")
            {
                return Strings.Encode_ProbeBalanced;
            }

            if (role == "smallest" && suggestion?.Alternative is not null)
            {
                return Strings.Encode_ProbeSmallest;
            }

            if (Probe.ReachesTarget)
            {
                return Strings.Encode_ProbePasses;
            }

            // Why it misses by the rules it was measured with: the weakest scene, or the mean below the aim.
            if (suggestion?.Rules is { } rules && !Probe.IsSpeedComparison)
            {
                if (rules.WeakestTooLow(Probe.Probe, Probe.Encoder))
                {
                    return string.Format(CultureInfo.CurrentCulture, Strings.Encode_ProbeWeakestLow, rules.Floor);
                }

                if (Probe.Probe.Vmaf >= rules.Target && Probe.Probe.Vmaf < rules.AimFor(Probe.Encoder))
                {
                    return string.Format(CultureInfo.CurrentCulture, Strings.Encode_ProbeBelowAim, rules.AimFor(Probe.Encoder));
                }
            }

            return Strings.Encode_ProbeMisses;
        }
    }

    private string? Role()
    {
        if (suggestion is null || Probe.IsSpeedComparison)
        {
            return null;
        }

        bool Same(CrfProbe? point) => point is not null && Math.Abs(point.Crf - Probe.Probe.Crf) < 0.01;

        // The other encoder's balanced point the encoders were compared at.
        if (Probe.Encoder != suggestion.Settings.Encoder)
        {
            return Same(suggestion.BalancedOf(Probe.Encoder)?.Probe) ? "balanced" : null;
        }

        return Same(suggestion.Balanced) && !Same(suggestion.Smallest) ? "balanced" : Same(suggestion.Smallest) ? "smallest" : null;
    }
}

/// <summary>
/// Texts that name the encoders of a suggestion: the suggested CRF with its encoder (<c>AV1 CRF 19</c>) and what each
/// other encoder would need — never a bare "wins" next to the other's CRF (<i>AV1 wins (x265: CRF 23 …)</i> reads as two
/// suggestions).
/// </summary>
internal static class SuggestionTexts
{
    /// <summary>Returns the samples running now: <c>sample 5</c>, or <c>samples 4–6</c> when several run at once.</summary>
    /// <param name="progress">The progress.</param>
    /// <returns>The text.</returns>
    public static string Samples(SuggestProgress progress) =>
        progress.LastSample > progress.Sample
            ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_SampleRange, progress.Sample, progress.LastSample)
            : string.Format(CultureInfo.CurrentCulture, Strings.Encode_SampleOne, progress.Sample);

    /// <summary>Returns the suggested quality as the user reads it: <c>CRF 21</c>, or <c>AV1 CRF 19</c> after more than one encoder / AV1.</summary>
    /// <param name="suggestion">The suggestion.</param>
    /// <returns>The text.</returns>
    public static string Crf(TranscodeSuggestion suggestion) => Crf(suggestion, suggestion.Settings.Encoder, suggestion.Best.Crf);

    /// <summary>
    /// Returns the text of a suggestion to copy a GoPro clip's video: the target, the saving asked for and what the search measured
    /// at best — format arguments {0} target, {1} saving %, {2} CRF, {3} VMAF, {4} size change %.
    /// </summary>
    /// <param name="suggestion">The suggestion.</param>
    /// <param name="format">The text's format.</param>
    /// <returns>The text.</returns>
    public static string Copy(TranscodeSuggestion suggestion, string format) =>
        string.Format(CultureInfo.CurrentCulture, format, suggestion.VmafTarget, suggestion.MinimumSavingPercent, Crf(suggestion), suggestion.Best.Vmaf, suggestion.SizeChangePercent);

    /// <summary>Returns a CRF of the analysis as the user reads it: <c>CRF 21</c>, or <c>AV1 CRF 19</c> after more than one encoder / AV1.</summary>
    /// <param name="suggestion">The suggestion.</param>
    /// <param name="encoder">The encoder.</param>
    /// <param name="crf">The CRF.</param>
    /// <returns>The text.</returns>
    public static string Crf(TranscodeSuggestion suggestion, VideoEncoder encoder, double crf) =>
        suggestion.TriedEncoders.Count > 1 || encoder == VideoEncoder.SvtAv1
            ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_EncoderCrf, QualityPolicy.EncoderName(encoder), crf)
            : string.Format(CultureInfo.CurrentCulture, Strings.Encode_Crf, crf);

    /// <summary>
    /// Returns how a suggestion was chosen: the aim of each encoder (or the target), the weakest sample, balancing; empty for a
    /// suggestion stored before these rules.
    /// </summary>
    /// <param name="suggestion">The suggestion.</param>
    /// <returns>The text.</returns>
    public static string Rules(TranscodeSuggestion suggestion)
    {
        if (suggestion.Rules is not { } rules)
        {
            return string.Empty;
        }

        var c = CultureInfo.CurrentCulture;
        var parts = new List<string>();
        var aims = suggestion.TriedEncoders.Select(encoder => (Encoder: encoder, Aim: rules.Aims?.FirstOrDefault(aim => aim.Encoder == encoder)))
            .Where(item => item.Aim is not null)
            .Select(item => string.Format(c, Strings.Encode_SuggestRulesAim, QualityPolicy.EncoderName(item.Encoder), rules.AimFor(item.Encoder), item.Aim!.Encodes))
            .ToList();
        parts.Add(aims.Count > 0 ? string.Join(", ", aims) : string.Format(c, Strings.Encode_SuggestRulesTarget, rules.Target));
        if (rules.HasFloor)
        {
            parts.Add(string.Format(c, Strings.Encode_SuggestRulesFloor, rules.Floor));
        }

        parts.Add(rules.Balances
            ? string.Format(c, rules.FilmCeiling ? Strings.Encode_SuggestRulesBalanceFilm : Strings.Encode_SuggestRulesBalance, rules.PerDoubling, rules.Ceiling) +
              (rules.LearnedFrom > 0 ? string.Format(c, Strings.Encode_SuggestRulesLearned, rules.LearnedFrom) : string.Empty)
            : Strings.Encode_SuggestRulesSmallest);
        if (suggestion.BalancedPoints is { Count: > 1 })
        {
            parts.Add(Strings.Encode_SuggestRulesCompare);
        }

        return string.Format(c, Strings.Encode_SuggestRulesLine, string.Join(" · ", parts));
    }

    /// <summary>Returns the charts' legend: the x265 (or Quick Sync) search, the AV1 search, test segments, other speeds.</summary>
    /// <param name="encoders">The encoders of the probes.</param>
    /// <returns>The legend texts separated by <c>|</c>.</returns>
    public static string ChartLegend(IEnumerable<VideoEncoder> encoders) =>
        string.Format(CultureInfo.CurrentCulture, Strings.Encode_ChartLegend,
            QualityPolicy.EncoderName(encoders.FirstOrDefault(encoder => encoder != VideoEncoder.SvtAv1, VideoEncoder.X265)), QualityPolicy.EncoderName(VideoEncoder.SvtAv1));

    /// <summary>Returns the video settings in a few words (e.g. <c>AV1 preset 4</c>, <c>x265 slow</c>).</summary>
    /// <param name="settings">The settings.</param>
    /// <returns>The text.</returns>
    public static string Video(TranscodeSettings settings) =>
        $"{QualityPolicy.EncoderName(settings.Encoder)} {QualityPolicy.SpeedName(settings.Encoder, settings.Preset)}";

    /// <summary>
    /// Appends what each other encoder would need (<c>x265 would need CRF 23 for the target: VMAF 95.3, 4.75 GB (−51 %) — 0.76 GB more</c>)
    /// or reached at best when it misses the target — or, when the encoders were compared at their balanced points, the other's balanced
    /// point (<c>AV1 balanced: CRF 28 → VMAF 96.4, 1.30 GB (−78 %) — less film quality for its size</c>); nothing for a single encoder.
    /// </summary>
    /// <param name="suggestion">The suggestion.</param>
    /// <param name="text">The text.</param>
    /// <param name="compact">The queue row's short form.</param>
    /// <param name="fileBytes">A point's whole file with the tracks ticked now (the editor), or <see langword="null"/> for the analysis's own projection.</param>
    /// <returns>The text with the encoders (and, for an analysis the user stopped, that note).</returns>
    public static string WithEncoders(TranscodeSuggestion suggestion, string text, bool compact = false, Func<SuggestProbe, long>? fileBytes = null)
    {
        if (text.Length == 0)
        {
            return text;
        }

        return OtherEncoders(suggestion, text, compact, fileBytes) + StoppedNote(suggestion, compact);
    }

    /// <summary>
    /// Returns the note of an analysis the user stopped and kept (made from the probes measured until then — an encoder not searched yet is
    /// missing from it), or an empty text.
    /// </summary>
    /// <param name="suggestion">The suggestion.</param>
    /// <param name="compact">The queue row's short form.</param>
    /// <returns>The note, starting with its separator.</returns>
    public static string StoppedNote(TranscodeSuggestion suggestion, bool compact = false) =>
        suggestion is { Stopped: true }
            ? compact ? Strings.Encode_RowStopped : string.Format(CultureInfo.CurrentCulture, Strings.Encode_SuggestStopped, suggestion.Results.Count)
            : string.Empty;

    /// <summary>
    /// Returns the probes of an analysis in progress in a few words, each encoder with its CRFs in the order measured
    /// (<c>x265 CRF 21, 24, 26, 27 · AV1 CRF 30</c>).
    /// </summary>
    /// <param name="probes">The probes.</param>
    /// <returns>The text.</returns>
    public static string Measured(IEnumerable<SuggestProbe> probes) =>
        string.Join(" · ", probes.GroupBy(probe => probe.Encoder).Select(group => string.Format(CultureInfo.CurrentCulture, Strings.Encode_StopKeepProbes,
            QualityPolicy.EncoderName(group.Key), string.Join(", ", group.Select(probe => probe.IsSpeedComparison
                ? $"{probe.Probe.Crf.ToString("0.#", CultureInfo.CurrentCulture)} {QualityPolicy.SpeedName(probe.Encoder, probe.Preset)}"
                : probe.Probe.Crf.ToString("0.#", CultureInfo.CurrentCulture))))));

    private static string OtherEncoders(TranscodeSuggestion suggestion, string text, bool compact, Func<SuggestProbe, long>? withTicked)
    {
        var c = CultureInfo.CurrentCulture;
        Func<SuggestProbe, long> fileBytes = withTicked ?? (point => point.ExpectedBytes);
        var suggestedBytes = withTicked is not null && suggestion.BestResult is { } suggested ? withTicked(suggested) : suggestion.Estimate.ExpectedBytes;
        var others = suggestion.TriedEncoders.Where(encoder => encoder != suggestion.Settings.Encoder)
            .Select(encoder => (Encoder: encoder, Balanced: suggestion.BalancedOf(encoder), Best: suggestion.BestOf(encoder)))
            .Where(other => other.Balanced is not null || other.Best is not null)
            .Select(other =>
            {
                var best = other.Balanced ?? other.Best!;
                var name = QualityPolicy.EncoderName(other.Encoder);
                var crf = string.Format(c, Strings.Encode_Crf, best.Probe.Crf);
                var bytes = fileBytes(best);
                var change = FileSizePolicy.ChangePercent(bytes, suggestion.SourceBytes);
                var more = (bytes - suggestedBytes) / 1e9;
                if (other.Balanced is not null)
                {
                    return string.Format(c, compact ? Strings.Encode_RowOtherBalanced : Strings.Encode_SuggestOtherBalanced, name, crf, best.Probe.Vmaf, bytes / 1e9, change);
                }

                return best.ReachesTarget && more >= 0
                    ? string.Format(c, compact ? Strings.Encode_RowOtherBigger : Strings.Encode_SuggestOtherBigger, name, crf, best.Probe.Vmaf, bytes / 1e9, change, more)
                    : string.Format(c, compact ? Strings.Encode_RowOtherMissed : Strings.Encode_SuggestOtherMissed, name, crf, best.Probe.Vmaf, bytes / 1e9, change);
            })
            .ToList();
        return others.Count == 0 ? text : $"{text} · {string.Join(" · ", others)}";
    }
}
