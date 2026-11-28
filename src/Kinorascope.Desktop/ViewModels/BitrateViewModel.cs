using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Bitrate;
using Kinorascope.Desktop.Controls;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Bitrate;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Transcoding;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>One figure of the visible range.</summary>
/// <param name="Caption">What it is.</param>
/// <param name="Value">Its value.</param>
/// <param name="Detail">Where / how (may be empty).</param>
/// <param name="Other">The second file's value (may be empty).</param>
public sealed record BitrateFigureRow(string Caption, string Value, string Detail, string Other);

/// <summary>An audio track in the tab's sound choice.</summary>
/// <param name="AudioIndex">The track (<c>a:N</c>).</param>
/// <param name="Label">How it is shown.</param>
/// <param name="IsMeasured">Whether its sound was measured.</param>
public sealed record BitrateTrackChoice(int AudioIndex, string Label, bool IsMeasured)
{
    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>
/// The graph panel shared by the film page's tab, the page <i>Bitrate</i> and the encode's compare window: the
/// state of the file(s) (not measured / measuring / measured / outdated / gone), the chart's data and view, the figures of the
/// view, the status line, the sound track, measuring through the measurement line, frames read for a zoomed view of a profile kept
/// per second and the picture of the hovered moment. Active only while on screen (<see cref="SetActive"/>).
/// </summary>
public sealed partial class BitrateViewModel : ObservableObject
{
    private readonly UseCaseRunner _runner;
    private readonly BitrateMeasureRunner _line;
    private readonly ToastService _toasts;
    private readonly DialogService _dialogs;
    private readonly ILogger<BitrateViewModel> _logger;
    private readonly DispatcherTimer _figuresTimer;
    private readonly DispatcherTimer _pictureTimer;
    private IReadOnlyList<BitrateFileView> _files = [];
    private BitrateCompareTargets? _compare;
    private Func<Task<Func<bool>>>? _reload;
    private MediaItemId? _item;
    private bool _isEpisode;
    private bool _active;
    private int _loads;
    private int? _trackIndex;
    private int _pictureRequest;

    /// <summary>Initializes a new instance of the <see cref="BitrateViewModel"/> class.</summary>
    /// <param name="runner">Use case runner.</param>
    /// <param name="line">The measurement line.</param>
    /// <param name="toasts">Toasts.</param>
    /// <param name="dialogs">Dialogs.</param>
    /// <param name="logger">Logger.</param>
    public BitrateViewModel(UseCaseRunner runner, BitrateMeasureRunner line, ToastService toasts, DialogService dialogs, ILogger<BitrateViewModel> logger)
    {
        _runner = runner;
        _line = line;
        _toasts = toasts;
        _dialogs = dialogs;
        _logger = logger;
        _figuresTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _figuresTimer.Tick += (_, _) =>
        {
            _figuresTimer.Stop();
            UpdateFigures();
        };
        _pictureTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _pictureTimer.Tick += async (_, _) =>
        {
            _pictureTimer.Stop();
            await GrabPictureAsync().ConfigureAwait(true);
        };
    }

    /// <summary>Gets the chart's data.</summary>
    [ObservableProperty]
    public partial BitrateChartData? ChartData { get; set; }

    /// <summary>Gets or sets the view's start.</summary>
    [ObservableProperty]
    public partial double ViewStart { get; set; }

    /// <summary>Gets or sets the view's end.</summary>
    [ObservableProperty]
    public partial double ViewEnd { get; set; }

    /// <summary>Gets or sets the hovered moment (NaN: none).</summary>
    [ObservableProperty]
    public partial double HoverTime { get; set; } = double.NaN;

    /// <summary>Gets the picture of the hovered moment.</summary>
    [ObservableProperty]
    public partial ImageSource? Picture { get; set; }

    /// <summary>Gets or sets a value indicating whether the second file is drawn.</summary>
    [ObservableProperty]
    public partial bool ShowOther { get; set; } = true;

    /// <summary>Gets a value indicating whether there is a second file.</summary>
    [ObservableProperty]
    public partial bool HasOther { get; set; }

    /// <summary>Gets the second file's checkbox text.</summary>
    [ObservableProperty]
    public partial string ShowOtherText { get; set; } = Strings.Bitrate_ShowEarlier;

    /// <summary>Gets a value indicating whether a graph is shown.</summary>
    [ObservableProperty]
    public partial bool HasGraph { get; set; }

    /// <summary>Gets a value indicating whether the not-measured panel is shown.</summary>
    [ObservableProperty]
    public partial bool IsNotMeasured { get; set; }

    /// <summary>Gets the not-measured panel's text.</summary>
    [ObservableProperty]
    public partial string NotMeasuredText { get; set; } = string.Empty;

    /// <summary>Gets a value indicating whether a measurement of this file runs or waits.</summary>
    [ObservableProperty]
    public partial bool IsMeasuring { get; set; }

    /// <summary>Gets the measuring panel's text.</summary>
    [ObservableProperty]
    public partial string MeasuringText { get; set; } = string.Empty;

    /// <summary>Gets the measurement's share done (0–100).</summary>
    [ObservableProperty]
    public partial double MeasurePercent { get; set; }

    /// <summary>Gets the outdated note, or empty.</summary>
    [ObservableProperty]
    public partial string OutdatedText { get; set; } = string.Empty;

    /// <summary>Gets the file-gone note, or empty.</summary>
    [ObservableProperty]
    public partial string MissingText { get; set; } = string.Empty;

    /// <summary>Gets a note on the original of an encode, or empty.</summary>
    [ObservableProperty]
    public partial string OriginalNote { get; set; } = string.Empty;

    /// <summary>Gets a value indicating whether an encode's graph is shown while its original, still present, was never measured.</summary>
    [ObservableProperty]
    public partial bool IsOriginalNotMeasured { get; set; }

    /// <summary>Gets the failed measurement's reason, or empty.</summary>
    [ObservableProperty]
    public partial string FailedText { get; set; } = string.Empty;

    /// <summary>Gets a value indicating whether the status line says the file matches.</summary>
    [ObservableProperty]
    public partial bool StatusOk { get; set; }

    /// <summary>Gets the status line's first part.</summary>
    [ObservableProperty]
    public partial string StatusState { get; set; } = string.Empty;

    /// <summary>Gets the status line's other parts.</summary>
    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    /// <summary>Gets or sets the view's start as text.</summary>
    [ObservableProperty]
    public partial string FromText { get; set; } = string.Empty;

    /// <summary>Gets or sets the view's end as text.</summary>
    [ObservableProperty]
    public partial string ToText { get; set; } = string.Empty;

    /// <summary>Gets or sets the selected sound track.</summary>
    [ObservableProperty]
    public partial BitrateTrackChoice? SelectedTrack { get; set; }

    /// <summary>Gets a value indicating whether the selected track can be measured.</summary>
    [ObservableProperty]
    public partial bool CanMeasureTrack { get; set; }

    /// <summary>Gets a value indicating whether the file is an episode (<i>Measure the whole season</i>).</summary>
    [ObservableProperty]
    public partial bool CanMeasureSeason { get; set; }

    /// <summary>Gets a value indicating whether every frame can still be measured (the graph keeps seconds).</summary>
    [ObservableProperty]
    public partial bool CanMeasureFrames { get; set; }

    /// <summary>Gets a value indicating whether the file(s) can be measured (present).</summary>
    [ObservableProperty]
    public partial bool CanMeasure { get; set; }

    /// <summary>Gets a value indicating whether the not-measured panel is shown (not while a measurement runs or waits).</summary>
    public bool ShowNotMeasuredPanel => IsNotMeasured && !IsMeasuring;

    /// <summary>Gets a value indicating whether the offer to measure the original is shown (not while a measurement runs or waits).</summary>
    public bool ShowMeasureOriginal => IsOriginalNotMeasured && !IsMeasuring;

    /// <summary>Gets the figures of the view.</summary>
    public ObservableCollection<BitrateFigureRow> Figures { get; } = [];

    /// <summary>Gets the sound tracks.</summary>
    public ObservableCollection<BitrateTrackChoice> Tracks { get; } = [];

    /// <summary>Gets a value indicating whether the sound choice is shown (more than one track).</summary>
    public bool HasTracks => Tracks.Count > 1;

    private BitrateProfile? PrimaryProfile => _compare is { } compare ? compare.Encode.Profile : _files.Count == 1 ? _files[0].Profile : null;

    /// <summary>Turns the panel on or off with its view (runner events only while on screen).</summary>
    /// <param name="active">Whether the panel is on screen.</param>
    public void SetActive(bool active)
    {
        if (active == _active)
        {
            return;
        }

        _active = active;
        if (active)
        {
            _line.Changed += OnLineChanged;
            _line.Measured += OnMeasured;
            UpdateLine();
        }
        else
        {
            _line.Changed -= OnLineChanged;
            _line.Measured -= OnMeasured;
            _figuresTimer.Stop();
            _pictureTimer.Stop();
        }
    }

    /// <summary>Loads a catalogue item (its files in part order).</summary>
    /// <param name="item">The item.</param>
    /// <param name="isEpisode">Whether it is an episode.</param>
    /// <returns>A task.</returns>
    public Task LoadItemAsync(MediaItemId item, bool isEpisode)
    {
        _item = item;
        _isEpisode = isEpisode;
        _compare = null;
        _reload = async () =>
        {
            var views = await _runner.RunAsync<GetBitrateViewHandler, IReadOnlyList<BitrateFileView>>(h => Task.Run(() => h.HandleAsync(item, CancellationToken.None))).ConfigureAwait(true);
            var present = views.Where(v => v.State != BitrateState.Missing || views.All(o => o.State == BitrateState.Missing)).ToList();
            return () => Apply(present, null);
        };
        return ReloadAsync(resetView: true);
    }

    /// <summary>Loads one file (outside the catalogue).</summary>
    /// <param name="target">The file.</param>
    /// <returns>A task.</returns>
    public Task LoadTargetAsync(BitrateTarget target)
    {
        _item = target.ItemId;
        _isEpisode = false;
        _compare = null;
        _reload = async () =>
        {
            var view = await _runner.RunAsync<GetBitrateViewHandler, BitrateFileView>(h => Task.Run(() => h.HandleAsync(target, CancellationToken.None))).ConfigureAwait(true);
            return () => Apply([view], null);
        };
        return ReloadAsync(resetView: true);
    }

    /// <summary>Loads an encode and its original.</summary>
    /// <param name="entry">The encode.</param>
    /// <returns><see langword="true"/> when the encode was found.</returns>
    public async Task<bool> LoadCompareAsync(TranscodeEntryId entry)
    {
        _item = null;
        _isEpisode = false;
        _reload = async () =>
        {
            var compare = await _runner.RunAsync<GetBitrateCompareHandler, BitrateCompareTargets?>(h => Task.Run(() => h.HandleAsync(entry, CancellationToken.None))).ConfigureAwait(true);
            return () => compare is not null && Apply([compare.Encode], compare);
        };
        return await ReloadAsync(resetView: true).ConfigureAwait(true);
    }

    /// <summary>Loads what is shown again, keeping the view (the page shown again, its list reloaded).</summary>
    /// <returns>A task.</returns>
    public Task RefreshAsync() => ReloadAsync(resetView: false);

    /// <summary>Empties the panel.</summary>
    public void Clear()
    {
        // A load still reading must not fill the panel after it was emptied.
        _loads++;
        _reload = null;
        _files = [];
        _compare = null;
        ChartData = null;
        HasGraph = false;
        IsNotMeasured = false;
        IsOriginalNotMeasured = false;
        OutdatedText = MissingText = OriginalNote = FailedText = StatusText = StatusState = string.Empty;
        Figures.Clear();
        Tracks.Clear();
        OnPropertyChanged(nameof(HasTracks));
    }

    partial void OnIsNotMeasuredChanged(bool value) => OnPropertyChanged(nameof(ShowNotMeasuredPanel));

    partial void OnIsMeasuringChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowNotMeasuredPanel));
        OnPropertyChanged(nameof(ShowMeasureOriginal));
    }

    partial void OnIsOriginalNotMeasuredChanged(bool value) => OnPropertyChanged(nameof(ShowMeasureOriginal));

    partial void OnViewStartChanged(double value) => RestartFigures();

    partial void OnViewEndChanged(double value) => RestartFigures();

    partial void OnShowOtherChanged(bool value) => RestartFigures();

    partial void OnHoverTimeChanged(double value)
    {
        _pictureTimer.Stop();
        if (double.IsNaN(value))
        {
            Picture = null;
            return;
        }

        _pictureTimer.Start();
    }

    partial void OnSelectedTrackChanged(BitrateTrackChoice? value)
    {
        CanMeasureTrack = value is { IsMeasured: false } && CanMeasure;
        if (value is not null && value.AudioIndex != _trackIndex)
        {
            _trackIndex = value.AudioIndex;
            BuildChart();
        }
    }

    private async Task<bool> ReloadAsync(bool resetView)
    {
        if (_reload is not { } reload)
        {
            return false;
        }

        var load = ++_loads;
        try
        {
            var duration = ChartData?.Duration;
            var (start, end) = (ViewStart, ViewEnd);
            var apply = await reload().ConfigureAwait(true);

            // Only the newest load fills the panel: a slower read of the row clicked before must not replace the one clicked last.
            if (load != _loads)
            {
                return false;
            }

            var found = apply();

            if (ChartData is { } data && (resetView || duration is null || Math.Abs(duration.Value - data.Duration) > 1))
            {
                ViewStart = 0;
                ViewEnd = data.Duration;
            }
            else
            {
                ViewStart = start;
                ViewEnd = end;
            }

            UpdateLine();
            UpdateFigures();
            return found;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Loading the bitrate graph failed");
            _toasts.Show(ToastKind.Error, Strings.Bitrate_Title, ex.Message);
            return false;
        }
    }

    private bool Apply(IReadOnlyList<BitrateFileView> files, BitrateCompareTargets? compare)
    {
        _files = files;
        _compare = compare;
        CanMeasureSeason = _isEpisode && _item is not null;
        CanMeasure = files.Any(f => f.State != BitrateState.Missing) || (compare is not null && !compare.OriginalReplaced && compare.Original.State != BitrateState.Missing);
        OriginalNote = compare is null ? string.Empty
            : compare.OriginalReplaced ? (compare.Original.Profile is null ? Strings.Bitrate_OriginalLost : Strings.Bitrate_OriginalReplaced)
            : string.Empty;

        // The tracks of the (first) measured file.
        var profile = PrimaryProfile ?? files.FirstOrDefault(f => f.Profile is not null)?.Profile;
        Tracks.Clear();
        foreach (var track in profile?.Tracks ?? [])
        {
            Tracks.Add(new BitrateTrackChoice(track.AudioIndex, TrackLabel(track), track.IsMeasured));
        }

        OnPropertyChanged(nameof(HasTracks));
        var measured = profile?.Tracks.Where(t => t.IsMeasured).ToList() ?? [];
        _trackIndex = measured.Any(t => t.AudioIndex == _trackIndex) ? _trackIndex : (measured.FirstOrDefault(t => t.IsDefault) ?? measured.FirstOrDefault())?.AudioIndex;
        SelectedTrack = Tracks.FirstOrDefault(t => t.AudioIndex == _trackIndex);
        CanMeasureTrack = SelectedTrack is { IsMeasured: false } && CanMeasure;
        BuildChart();
        return files.Count > 0;
    }

    private void BuildChart()
    {
        var files = _files;
        OutdatedText = MissingText = string.Empty;
        var measuredParts = files.Count(f => f.Profile is not null);
        if (files.Count == 0 || measuredParts < files.Count)
        {
            ChartData = null;
            HasGraph = false;
            HasOther = false;
            IsOriginalNotMeasured = false;
            IsNotMeasured = true;
            var bytes = files.Sum(f => f.SizeNow ?? 0);
            NotMeasuredText = string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_NotMeasuredText, Estimate(bytes))
                              + (files.Count > 1 && measuredParts > 0 ? " " + string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_NotMeasuredParts, measuredParts, files.Count) : string.Empty);
            CanMeasureFrames = false;
            Status();
            return;
        }

        IsNotMeasured = false;
        var series = BitrateSeries.Join([.. files.Select(f => f.Profile!.Series())]);
        var loudness = _trackIndex is { } track
            ? BitrateSeries.JoinLoudness([.. files.Select(f => (f.Profile!.Series(), (IReadOnlyList<byte>?)f.Profile.Loudness().FirstOrDefault(l => l.AudioIndex == track)?.Momentary))])
            : null;
        var info = _trackIndex is { } index ? files[0].Profile!.Tracks.FirstOrDefault(t => t.AudioIndex == index) : null;
        var single = files.Count == 1 ? files[0] : null;
        var name = _compare is not null ? Strings.Bitrate_Encode : Strings.Bitrate_ThisFile;
        var primary = new BitrateChartLine(name, series, loudness is { Count: > 0 } ? loudness : null,
            files.Count == 1 ? info?.IntegratedLufs : (loudness is { Count: > 0 } ? BitrateSeriesPolicy.Gated(loudness, 0, BitrateSeriesPolicy.SoundEnd(loudness)) : null),
            files.Count == 1 ? info?.EndSeconds : null);

        BitrateChartLine? other = null;
        var otherProfile = _compare is { } compare ? compare.Original.Profile : single?.Earlier;
        if (otherProfile is not null)
        {
            var otherLoudness = otherProfile.Loudness();
            var otherTrack = otherLoudness.FirstOrDefault(l => l.AudioIndex == _trackIndex) ?? otherLoudness.FirstOrDefault();
            other = new BitrateChartLine(_compare is not null ? Strings.Bitrate_Original : Strings.Bitrate_EarlierFile, otherProfile.Series(), otherTrack?.Momentary, null, null);
        }

        HasOther = other is not null;
        ShowOtherText = _compare is not null ? Strings.Bitrate_ShowOriginal : Strings.Bitrate_ShowEarlier;

        // An encode measured, its original never: offered on its own (only "Measure again", which reads both files, measured it before).
        IsOriginalNotMeasured = _compare is { OriginalReplaced: false, Original: { Profile: null, State: not BitrateState.Missing } };
        var outdated = files.FirstOrDefault(f => f.State == BitrateState.Outdated);
        var missing = files.FirstOrDefault(f => f.State == BitrateState.Missing);
        if (outdated is { Profile: { } old })
        {
            OutdatedText = string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_OutdatedText,
                SmallSize(old.MeasuredSizeBytes), LocalTime(old.MeasuredLastWriteUtc), SmallSize(outdated.SizeNow ?? 0), outdated.LastWriteNow is { } now ? LocalTime(now) : string.Empty);
        }
        else if (missing is { Profile: { } gone })
        {
            MissingText = string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_MissingText, LocalTime(gone.MeasuredAtUtc));
        }

        var canRead = single is { State: BitrateState.Current, Profile.Detail: BitrateDetail.PerSecond };
        ChartData = new BitrateChartData(primary, other, dim: outdated is not null || missing is not null, canRead);
        HasGraph = true;
        CanMeasureFrames = files.Any(f => f.Profile!.Detail == BitrateDetail.PerSecond) && files.All(f => f.State != BitrateState.Missing);
        Status();
    }

    private void Status()
    {
        var files = _files;
        var profiles = files.Where(f => f.Profile is not null).Select(f => f.Profile!).ToList();
        if (profiles.Count == 0)
        {
            StatusState = StatusText = string.Empty;
            StatusOk = false;
            return;
        }

        var state = files.Any(f => f.State == BitrateState.Missing) ? BitrateState.Missing : files.Any(f => f.State == BitrateState.Outdated) ? BitrateState.Outdated : BitrateState.Current;
        StatusOk = state == BitrateState.Current;
        StatusState = state switch
        {
            BitrateState.Current => Strings.Bitrate_StatusCurrent,
            BitrateState.Outdated => Strings.Bitrate_StatusOutdated,
            _ => Strings.Bitrate_StatusMissing,
        };
        var first = profiles[0];
        var parts = new List<string>
        {
            string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_StatusMeasured, LocalTime(profiles.Max(p => p.MeasuredAtUtc)),
                BitrateChart.FormatTime(profiles.Sum(p => p.Took.TotalSeconds), hours: false)),
            string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_StatusVideo, first.VideoCodec?.ToUpperInvariant() ?? "?", first.Width, first.Height,
                first.FrameRate.ToString("0.###", CultureInfo.CurrentCulture), profiles.Sum(p => p.FrameCount), Converters.DisplayFormat.Size(profiles.Sum(p => p.MeasuredSizeBytes))),
            string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_StatusStored, SmallSize(profiles.Sum(p => p.StoredBytes)),
                Converters.DisplayFormat.Enum("BitrateDetail", first.Detail).Split('(')[0].Trim()),
        };
        if (files.Count == 1 && _trackIndex is { } index && first.Tracks.FirstOrDefault(t => t.AudioIndex == index) is { IsMeasured: true } track)
        {
            if (track.IntegratedLufs is { } whole && track.RangeLu is { } range)
            {
                parts.Add(string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_StatusLoudness, BitrateChart.FormatLoudness(whole), range));
            }

            if (track.EndSeconds is { } end && first.DurationSeconds - end > 5)
            {
                var hours = first.DurationSeconds >= 3600;
                parts.Add(string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_StatusSoundEnds, BitrateChart.FormatTime(end, hours), BitrateChart.FormatTime(first.DurationSeconds - end, false)));
            }
        }

        StatusText = string.Join(" · ", parts);
    }

    private void RestartFigures()
    {
        _figuresTimer.Stop();
        _figuresTimer.Start();
    }

    private void UpdateFigures()
    {
        var hours = (ChartData?.Duration ?? 0) >= 3600;
        FromText = BitrateChart.FormatTime(ViewStart, hours);
        ToText = BitrateChart.FormatTime(ViewEnd, hours);
        Figures.Clear();
        if (ChartData is not { } data)
        {
            return;
        }

        var (from, to) = (Math.Max(0, ViewStart), ViewEnd > ViewStart ? ViewEnd : data.Duration);
        var frames = data.FramesFor(from, to);
        var mine = BitrateSeriesPolicy.Figures(data.Primary.Video, data.Primary.Loudness, from, to, frames);
        var other = data.Other is { } o && ShowOther ? BitrateSeriesPolicy.Figures(o.Video, o.Loudness, from, to, o.Video.Frames) : null;
        string Other(Func<BitrateFigures, string> text) => other is null ? string.Empty : string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_Other, data.Other!.Name, text(other));
        string At(double seconds) => string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_At, BitrateChart.FormatTime(seconds, hours));

        Figures.Add(new BitrateFigureRow(Strings.Bitrate_FigAverage, BitrateChart.FormatRate(mine.AverageKbps), string.Empty, Other(f => BitrateChart.FormatRate(f.AverageKbps))));
        Figures.Add(new BitrateFigureRow(Strings.Bitrate_FigHighest, mine.HighestKbps is { } high ? BitrateChart.FormatRate(high) : "—",
            mine.HighestKbps is null ? string.Empty : At(mine.HighestAt), Other(f => f.HighestKbps is { } h ? BitrateChart.FormatRate(h) : "—")));
        Figures.Add(new BitrateFigureRow(Strings.Bitrate_FigLowest, mine.LowestKbps is { } low ? BitrateChart.FormatRate(low) : "—",
            mine.LowestKbps is null ? string.Empty : At(mine.LowestAt), Other(f => f.LowestKbps is { } l ? BitrateChart.FormatRate(l) : "—")));
        if (mine.WeakestMinuteKbps is { } weakest)
        {
            Figures.Add(new BitrateFigureRow(Strings.Bitrate_FigWeakestMinute, BitrateChart.FormatRate(weakest),
                string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_StartsAt, BitrateChart.FormatTime(mine.WeakestMinuteAt, hours)),
                Other(f => f.WeakestMinuteKbps is { } w ? BitrateChart.FormatRate(w) : "—")));
        }
        if (mine.LargestFrameBytes is { } largest)
        {
            Figures.Add(new BitrateFigureRow(Strings.Bitrate_FigLargest, string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_Kb, largest / 1024.0),
                string.Format(CultureInfo.CurrentCulture, mine.LargestFrameIsKey ? Strings.Bitrate_FrameAtKey : Strings.Bitrate_FrameAt, mine.LargestFrameNumber,
                    BitrateChart.FormatTime(mine.LargestFrameAt, hours, tenths: true)), string.Empty));
        }

        Figures.Add(new BitrateFigureRow(Strings.Bitrate_FigLoudness, BitrateChart.FormatLoudness(mine.GatedLufs), Strings.Bitrate_Gated, Other(f => BitrateChart.FormatLoudness(f.GatedLufs))));
        Figures.Add(new BitrateFigureRow(Strings.Bitrate_FigLoudest, BitrateChart.FormatLoudness(mine.LoudestLufs),
            mine.LoudestLufs is null ? string.Empty : string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_At, BitrateChart.FormatTime(mine.LoudestAt, hours, tenths: true)), string.Empty));
        var spacing = mine.KeySpacing(data.Primary.Video.FrameRate);
        Figures.Add(new BitrateFigureRow(Strings.Bitrate_FigKeys, mine.KeyFrames.ToString("N0", CultureInfo.CurrentCulture),
            spacing is { } every ? string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_KeySpacing, mine.Frames, every)
                : string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_Frames, mine.Frames), string.Empty));
    }

    private void OnLineChanged(object? sender, EventArgs e) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(UpdateLine);

    private void OnMeasured(object? sender, BitrateTarget target)
    {
        if (Keys().Contains(target.Key))
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(async () => await ReloadAsync(resetView: false).ConfigureAwait(true));
        }
    }

    private HashSet<string> Keys()
    {
        var keys = _files.Select(f => f.Target.Key).ToHashSet();
        if (_compare is { } compare)
        {
            keys.Add(compare.Original.Target.Key);
            keys.Add(compare.Encode.Target.Key);
        }

        return keys;
    }

    private void UpdateLine()
    {
        var snapshot = _line.Snapshot;
        var keys = Keys();
        var current = snapshot.Current is { } now && keys.Contains(now.Job.Command.Target.Key) ? now : null;
        var waiting = snapshot.Waiting.Select((job, place) => (job, place)).FirstOrDefault(w => keys.Contains(w.job.Command.Target.Key));
        IsMeasuring = current is not null || waiting.job is not null;
        if (current is not null)
        {
            MeasurePercent = current.Share * 100;
            MeasuringText = string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_MeasuringText, current.Share * 100,
                current.Remaining is { } left ? string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_LineLeft, BitrateChart.FormatTime(left.TotalSeconds, false)) : string.Empty);
        }
        else if (waiting.job is not null)
        {
            MeasurePercent = 0;
            MeasuringText = string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_Waiting, waiting.place + (snapshot.Current is null ? 0 : 1));
        }

        var failed = snapshot.Failed.FirstOrDefault(f => keys.Contains(f.Job.Command.Target.Key));
        FailedText = failed is null ? string.Empty : string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_Failed, failed.Error);
    }

    private IReadOnlyList<BitrateTarget> TargetsToMeasure(bool all)
    {
        if (_compare is { } compare)
        {
            var targets = new List<BitrateTarget>();
            if (!compare.OriginalReplaced && (all || compare.Original.State is not BitrateState.Current) && compare.Original.State != BitrateState.Missing)
            {
                targets.Add(compare.Original.Target);
            }

            if ((all || compare.Encode.State is not BitrateState.Current) && compare.Encode.State != BitrateState.Missing)
            {
                targets.Add(compare.Encode.Target);
            }

            return targets;
        }

        var present = _files.Where(f => f.State != BitrateState.Missing).ToList();
        var due = present.Where(f => f.State != BitrateState.Current).ToList();
        return [.. (all || due.Count == 0 ? present : due).Select(f => f.Target)];
    }

    [RelayCommand]
    private void Measure() => Enqueue(TargetsToMeasure(all: false).Select(t => new BitrateJob(new MeasureBitrateCommand(t))));

    [RelayCommand]
    private void MeasureAgain() => Enqueue(TargetsToMeasure(all: true).Select(t => new BitrateJob(new MeasureBitrateCommand(t))));

    [RelayCommand]
    private void MeasureFrames() => Enqueue(TargetsToMeasure(all: true).Select(t => new BitrateJob(new MeasureBitrateCommand(t, BitrateDetail.PerFrame))));

    [RelayCommand]
    private void MeasureTrack()
    {
        if (SelectedTrack is not { } track)
        {
            return;
        }

        Enqueue(_files.Where(f => f.State == BitrateState.Current).Select(f => new BitrateJob(new MeasureBitrateCommand(f.Target, AudioIndexes: [track.AudioIndex], OnlyAudio: true))));
    }

    [RelayCommand]
    private async Task MeasureSeasonAsync()
    {
        if (_item is not { } item)
        {
            return;
        }

        try
        {
            var targets = await _runner.RunAsync<GetSeasonTargetsHandler, IReadOnlyList<BitrateTarget>>(h => Task.Run(() => h.HandleAsync(item, CancellationToken.None, onlyUnmeasured: true))).ConfigureAwait(true);
            Enqueue(targets.Select(t => new BitrateJob(new MeasureBitrateCommand(t))));
            _toasts.Show(ToastKind.Info, Strings.Bitrate_Title, string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_MeasureSeasonQueued, targets.Count));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Queueing the season failed");
            _toasts.Show(ToastKind.Error, Strings.Bitrate_Title, ex.Message);
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        foreach (var key in Keys())
        {
            _line.Cancel(key);
        }
    }

    [RelayCommand]
    private void Zoom(string? span)
    {
        if (ChartData is not { } data)
        {
            return;
        }

        if (!double.TryParse(span, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || seconds <= 0 || seconds >= data.Duration)
        {
            ViewStart = 0;
            ViewEnd = data.Duration;
            return;
        }

        var middle = (ViewStart + ViewEnd) / 2;
        var start = Math.Clamp(middle - (seconds / 2), 0, data.Duration - seconds);
        ViewStart = start;
        ViewEnd = start + seconds;
    }

    [RelayCommand]
    private void ApplyRange()
    {
        if (ChartData is not { } data)
        {
            return;
        }

        if (ParseTime(FromText) is { } from && ParseTime(ToText) is { } to && to > from)
        {
            var span = Math.Max(BitrateSeriesPolicy.MinimumSpan, Math.Min(data.Duration, to - from));
            var start = Math.Clamp(from, 0, data.Duration - span);
            ViewStart = start;
            ViewEnd = start + span;
            return;
        }

        _toasts.Show(ToastKind.Warning, Strings.Bitrate_Title, Strings.Bitrate_RangeInvalid);
    }

    [RelayCommand]
    private async Task RequestFramesAsync(FrameRange? range)
    {
        if (range is null || ChartData is not { CanReadFrames: true } data || data.ReadingFrames || _files is not [{ Profile: { } profile } file])
        {
            return;
        }

        var reading = new BitrateChartData(data.Primary, data.Other, data.Dim, data.CanReadFrames) { LiveFrames = data.LiveFrames, ReadingFrames = true };
        ChartData = reading;
        try
        {
            var first = data.Primary.Video.FramesBefore((int)Math.Floor(range.From)) + 1;
            var command = new ReadBitrateFramesCommand(file.Target.Path, profile.MeasuredSizeBytes, profile.MeasuredLastWriteUtc, profile.VideoStreamIndex,
                profile.StartSeconds, Math.Floor(range.From), Math.Ceiling(range.To), first);
            var window = await _runner.RunAsync<ReadBitrateFramesHandler, FrameWindow?>(h => Task.Run(() => h.HandleAsync(command, CancellationToken.None))).ConfigureAwait(true);
            if (ChartData == reading)
            {
                ChartData = new BitrateChartData(data.Primary, data.Other, data.Dim, window is not null) { LiveFrames = window ?? data.LiveFrames };
                UpdateFigures();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Reading the frames of {From}–{To} s failed", range.From, range.To);
            if (ChartData == reading)
            {
                ChartData = new BitrateChartData(data.Primary, data.Other, data.Dim, false) { LiveFrames = data.LiveFrames };
            }
        }
    }

    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        if (ChartData is not { } data)
        {
            return;
        }

        try
        {
            var (from, to) = (ViewStart, ViewEnd > ViewStart ? ViewEnd : data.Duration);
            var frames = to - from <= 600 ? data.FramesFor(from, to) : null;
            var step = frames is null ? Math.Max(1, BitrateSeriesPolicy.BucketSizes.FirstOrDefault(b => (to - from) / b <= 20000, 600)) : LoudnessScale.StepSeconds;
            var points = frames is not null ? BitrateSeriesPolicy.FramePoints(frames, from, to, data.Primary.Video.FrameRate) : BitrateSeriesPolicy.Rate(data.Primary.Video, from, to, step);
            var others = data.Other is { } o && ShowOther ? BitrateSeriesPolicy.Rate(o.Video, from, to, frames is null ? step : 1) : [];
            var loud = data.Primary.Loudness is { } m ? BitrateSeriesPolicy.Loudness(m, from, to, step) : [];
            var rows = points.Select(p => new BitrateCsvRow(p.Start, p.End, frames is null ? null : p.Number, p.Value, p.Low, p.High, p.IsKey,
                loud.FirstOrDefault(l => p.Start >= l.Start - 1e-9 && p.Start < l.End)?.Lufs,
                others.FirstOrDefault(x => p.Start >= x.Start - 1e-9 && p.Start < x.End)?.Value)).ToList();
            var title = _files.FirstOrDefault()?.Target.Title ?? data.Primary.Name;
            var path = await _runner.RunAsync<ExportBitrateCsvHandler, string>(h => Task.Run(() => h.Handle(new ExportBitrateCsvCommand(title, frames is not null, rows, Application.Analysis.Dataset.CsvFormat.ForCulture(CultureInfo.CurrentCulture))))).ConfigureAwait(true);
            _toasts.Show(ToastKind.Success, Strings.Bitrate_Export, string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_ExportDone, path));
            _dialogs.OpenInExplorer(path);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exporting the bitrate graph failed");
            _toasts.Show(ToastKind.Error, Strings.Bitrate_Export, ex.Message);
        }
    }

    private async Task GrabPictureAsync()
    {
        var at = HoverTime;
        var profile = PrimaryProfile;
        var file = _compare?.Encode ?? (_files.Count == 1 ? _files[0] : null);
        if (double.IsNaN(at) || profile is null || file is not { State: BitrateState.Current })
        {
            return;
        }

        var request = ++_pictureRequest;
        try
        {
            var path = await _runner.RunAsync<GrabBitratePictureHandler, string?>(h => Task.Run(() =>
                h.HandleAsync(new BitratePictureRequest(file.Target.Path, profile.VideoStreamIndex, Math.Round(at, 1), profile.StartSeconds, profile.IsHdr, 320), CancellationToken.None))).ConfigureAwait(true);
            if (request != _pictureRequest || path is null || double.IsNaN(HoverTime))
            {
                return;
            }

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            Picture = image;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "No picture at {At} s", at);
        }
    }

    private void Enqueue(IEnumerable<BitrateJob> jobs)
    {
        var list = jobs.ToList();
        if (list.Count > 0)
        {
            _line.Enqueue(list);
            UpdateLine();
        }
    }

    private static string TrackLabel(AudioTrackInfo track)
    {
        var name = string.IsNullOrWhiteSpace(track.Language) || track.Language == "und"
            ? string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_TrackN, track.AudioIndex + 1)
            : track.Language;
        var parts = new List<string> { name };
        if (!string.IsNullOrWhiteSpace(track.Title))
        {
            parts.Add(track.Title);
        }

        // The format and layout as the rest of the app names them (E-AC-3 5.1, TrueHD 7.1), not FFmpeg's upper-cased codec id.
        parts.Add($"{CodecNames.Source(track.Codec)} {CodecNames.Layout(track.Channels)}");
        if (track.IsDefault)
        {
            parts.Add(Strings.Bitrate_TrackDefault);
        }

        if (!track.IsMeasured)
        {
            parts.Add(Strings.Bitrate_TrackNotMeasured);
        }

        return string.Join(" · ", parts);
    }

    private static string Estimate(long bytes) => BitrateChart.FormatTime(Math.Max(5, (bytes / 200e6) + 3), hours: false);

    private static string SmallSize(long bytes) => bytes >= 1L << 20
        ? (bytes / (double)(1L << 20)).ToString("0.0 'MB'", CultureInfo.CurrentCulture)
        : (bytes / 1024.0).ToString("0 'KB'", CultureInfo.CurrentCulture);

    private static string LocalTime(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    private static double? ParseTime(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        double total = 0;
        foreach (var part in text.Trim().Replace(',', '.').Split(':'))
        {
            if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value < 0)
            {
                return null;
            }

            total = (total * 60) + value;
        }

        return total;
    }
}
