using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kinorascope.Application.Transcoding;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>
/// Test segment of the settings editor: a range of the film is encoded with the current settings,
/// measured and projected onto the whole film; every run is a <em>try</em> that can be compared frame by frame or applied.
/// </summary>
public sealed partial class EncodeSettingsEditor
{
    private CancellationTokenSource? _segmentCancellation;
    private SegmentMeasurement? _measurement;
    private TranscodeSettings? _measuredSettings;

    // Whether the measurement above came from a test segment (otherwise from Analyse & suggest) — the estimate says which.
    private bool _measuredByTry;

    /// <summary>Gets the tries.</summary>
    public ObservableCollection<SegmentTryRow> Tries { get; } = [];

    /// <summary>Gets or sets the film duration in seconds (the timeline).</summary>
    [ObservableProperty]
    public partial double DurationSeconds { get; set; }

    /// <summary>Gets or sets the segment start in seconds.</summary>
    [ObservableProperty]
    public partial double SegmentStart { get; set; }

    /// <summary>Gets or sets the segment length in seconds (5–60).</summary>
    [ObservableProperty]
    public partial double SegmentLength { get; set; } = 20;

    /// <summary>Gets or sets the segment status line.</summary>
    [ObservableProperty]
    public partial string SegmentStatus { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether a test segment is being encoded.</summary>
    [ObservableProperty]
    public partial bool IsSegmentRunning { get; set; }

    /// <summary>Gets the chosen range as text (e.g. <c>0:41:10 – 0:41:30 (20 s)</c>).</summary>
    public string SegmentText => string.Format(CultureInfo.CurrentCulture, Strings.Encode_SegmentRange,
        TimeSpan.FromSeconds(SegmentStart).ToString(@"h\:mm\:ss", CultureInfo.CurrentCulture),
        TimeSpan.FromSeconds(SegmentStart + SegmentLength).ToString(@"h\:mm\:ss", CultureInfo.CurrentCulture), SegmentLength);

    /// <summary>Gets the measurement of the current settings, when a try or a probe of the stored analysis measured exactly these video settings.</summary>
    private SegmentMeasurement? CurrentMeasurement(TranscodeSettings settings) =>
        _measuredSettings is { } measured && SameVideo(measured, settings)
            ? _measurement
            : SuggestProbeFor(settings) is { } probe ? new SegmentMeasurement(probe.Probe.Fps, probe.Probe.BytesPerSecond, probe.Preset) : null;

    partial void OnSegmentStartChanged(double value) => OnPropertyChanged(nameof(SegmentText));

    partial void OnSegmentLengthChanged(double value)
    {
        if (value is < 5 or > 60)
        {
            SegmentLength = Math.Clamp(value, 5, 60);
            return;
        }

        OnPropertyChanged(nameof(SegmentText));
    }

    [RelayCommand]
    private void RandomSegment()
    {
        // Somewhere between 10 % and 90 % of the film (skips opening and end credits).
        var from = DurationSeconds * 0.1;
        var to = Math.Max(from, (DurationSeconds * 0.9) - SegmentLength);
        SegmentStart = Math.Round(from + (Random.Shared.NextDouble() * (to - from)));
    }

    [RelayCommand]
    private async Task RunSegmentAsync()
    {
        if (IsSegmentRunning)
        {
            return;
        }

        IsSegmentRunning = true;
        _segmentCancellation = new CancellationTokenSource();
        var token = _segmentCancellation.Token;
        var settings = Build();
        var number = Tries.Count == 0 ? 1 : Tries.Max(row => row.Try.Number) + 1;
        try
        {
            var progress = new Progress<TranscodeProgress>(value => SegmentStatus = value.Fps > 0
                ? string.Format(CultureInfo.CurrentCulture, Strings.Encode_SegmentProgress, value.Stage, value.Frame, value.Fps)
                : value.Stage);
            var source = new TranscodeSourceRef(_row.SourcePath, _row.Title, _row.MediaItemId, null);
            var command = new RunTestSegmentCommand(source, settings, TimeSpan.FromSeconds(SegmentStart), TimeSpan.FromSeconds(SegmentLength), number, _row.Id.ToString());
            var result = await _runner.RunAsync<RunTestSegmentHandler, Result<TestSegmentResult>>(
                handler => Task.Run(() => handler.HandleAsync(command, progress, token))).ConfigureAwait(true);
            if (result.IsFailure)
            {
                SegmentStatus = result.Error!.Message;
                return;
            }

            var value = result.Value;
            Tries.Insert(0, new SegmentTryRow(value, _source));
            RefreshCharts();
            _measurement = value.Try.Measurement;
            _measuredSettings = value.Try.Settings;
            _measuredByTry = true;
            SegmentStatus = string.Empty;
            await PreviewAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            SegmentStatus = Strings.Encode_SegmentCancelled;
        }
        finally
        {
            IsSegmentRunning = false;
            _segmentCancellation?.Dispose();
            _segmentCancellation = null;
        }
    }

    [RelayCommand]
    private void CancelSegment() => _segmentCancellation?.Cancel();

    /// <summary>Applies a try's settings to the editor (the user then clicks Apply).</summary>
    /// <param name="row">The try.</param>
    [RelayCommand]
    private void UseTry(SegmentTryRow? row)
    {
        if (row is null)
        {
            return;
        }

        Load(row.Try.Settings);
        _loading = false;
        _measurement = row.Try.Measurement;
        _measuredSettings = row.Try.Settings;
        _measuredByTry = true;
        ShowAdvanced = true;
        Changed();
    }

    /// <summary>Opens the compare window of a try.</summary>
    /// <param name="row">The try.</param>
    [RelayCommand]
    private void CompareTry(SegmentTryRow? row)
    {
        if (row is not null)
        {
            DialogService.ShowCompare(new CompareViewModel(row.Try, _row.Title, _runner, _toasts));
        }
    }

    private static bool SameVideo(TranscodeSettings a, TranscodeSettings b) =>
        a.Encoder == b.Encoder && a.RateControl == b.RateControl && Math.Abs(a.Quality - b.Quality) < 0.01 && a.TargetSizeBytes == b.TargetSizeBytes &&
        a.VideoBitrateKbps == b.VideoBitrateKbps && a.VbvMaxrateKbps == b.VbvMaxrateKbps && a.VbvBufsizeKbps == b.VbvBufsizeKbps && a.Preset == b.Preset &&
        a.Tune == b.Tune && a.ExtraX265Params == b.ExtraX265Params && a.UseRecommendedParams == b.UseRecommendedParams && a.DynamicHdr == b.DynamicHdr;
}

/// <summary>One try of the test segment table.</summary>
public sealed class SegmentTryRow
{
    /// <summary>Initializes a new instance of the <see cref="SegmentTryRow"/> class.</summary>
    /// <param name="result">The try and its projection.</param>
    /// <param name="source">The source (for the saving).</param>
    public SegmentTryRow(TestSegmentResult result, TranscodeSource? source)
    {
        ArgumentNullException.ThrowIfNull(result);
        Try = result.Try;
        Estimate = result.Estimate;
        var s = Try.Settings;
        var av1 = s.Encoder == VideoEncoder.SvtAv1 ? "AV1 " : string.Empty;
        SettingsText = s.Encoder == VideoEncoder.QuickSync
            ? EncodeEntryRow.QuickSyncText(s.Quality)
            : s.RateControl is RateControlMode.TargetSize or RateControlMode.Bitrate
                ? $"{av1}{QualityPolicy.SpeedName(s.Encoder, s.Preset)} · {EncodeEntryRow.Passes(s.Encoder)}"
                : $"{av1}CRF {s.Quality.ToString("0.#", CultureInfo.CurrentCulture)} · {QualityPolicy.SpeedName(s.Encoder, s.Preset)}";
        // The video alone, like the analysis's table: its change against the original's video.
        var saving = source is null ? 0 : FileSizePolicy.ChangePercent(Estimate.VideoBytes, FileSizePolicy.SourceVideoBytes(source));
        SizeText = string.Format(CultureInfo.CurrentCulture, "{0:0.00} GB ({1:+0;-0} %)", Estimate.VideoBytes / 1e9, saving);
        var multiple = source is { Duration.TotalSeconds: > 0 } ? Estimate.ExpectedTime.TotalSeconds / source.Duration.TotalSeconds : 0;
        TimeText = string.Format(CultureInfo.CurrentCulture, "{0} ({1:0.0}×) · {2:0.0} fps", Format.Duration(Estimate.ExpectedTime), multiple, Try.Fps);
        VmafText = Try.VmafMean is { } mean
            ? string.Format(CultureInfo.CurrentCulture, "{0:0.0} / {1:0.0}{2}", mean, Try.VmafLow ?? mean, Try.IsHdr ? " ≈" : string.Empty)
            : "–";
    }

    /// <summary>Gets the try.</summary>
    public SegmentTry Try { get; }

    /// <summary>Gets the projection onto the whole film.</summary>
    public TranscodeEstimate Estimate { get; }

    /// <summary>Gets the try number.</summary>
    public int Number => Try.Number;

    /// <summary>Gets the settings in short.</summary>
    public string SettingsText { get; }

    /// <summary>Gets the projected video of the whole film (without sound and subtitles) and its change against the original's video.</summary>
    public string SizeText { get; }

    /// <summary>Gets the projected time and the speed.</summary>
    public string TimeText { get; }

    /// <summary>Gets the VMAF mean / 1 % low.</summary>
    public string VmafText { get; }
}
