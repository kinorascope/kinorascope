using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kinorascope.Application.Transcoding;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Common;

namespace Kinorascope.Desktop.ViewModels;

/// <summary>How the compare view shows the two frames.</summary>
public enum CompareMode
{
    /// <summary>Original left of the divider, encoded right; the divider is dragged.</summary>
    Wipe = 0,

    /// <summary>Both frames next to each other with synced zoom and position.</summary>
    SideBySide = 1,

    /// <summary>One frame at a time; Space switches.</summary>
    Toggle = 2,

    /// <summary>The amplified difference (×4).</summary>
    Difference = 3,
}

/// <summary>Zoom of the compare view.</summary>
public enum CompareZoom
{
    /// <summary>Fit the window.</summary>
    Fit = 0,

    /// <summary>1:1 pixels.</summary>
    Actual = 1,

    /// <summary>200 %.</summary>
    Double = 2,

    /// <summary>400 %.</summary>
    Quadruple = 3,

    /// <summary>Set with the mouse wheel.</summary>
    Free = 4,
}

/// <summary>
/// The compare window: the same frame of the original and the encode — wipe, side by side, toggle or difference —
/// with mouse zoom and pan shared by both pictures and frame stepping. Opened for a test segment try (with the per-frame VMAF graph
/// that jumps to the worst frames) or for a finished encode (the whole film: the slider runs through the film).
/// </summary>
public sealed partial class CompareViewModel : ObservableObject
{
    /// <summary>Width of the VMAF graph in device-independent pixels.</summary>
    public const double GraphWidth = 900;

    /// <summary>Height of the VMAF graph.</summary>
    public const double GraphHeight = 70;

    private readonly SegmentTry? _try;
    private readonly FilmCompare? _film;
    private readonly UseCaseRunner _runner;
    private readonly ToastService _toasts;
    private CancellationTokenSource? _loading;

    /// <summary>Initializes a new instance of the <see cref="CompareViewModel"/> class for a test segment try.</summary>
    /// <param name="segmentTry">The try.</param>
    /// <param name="title">Film title.</param>
    /// <param name="runner">Use-case runner.</param>
    /// <param name="toasts">Toasts.</param>
    public CompareViewModel(SegmentTry segmentTry, string title, UseCaseRunner runner, ToastService toasts)
    {
        ArgumentNullException.ThrowIfNull(segmentTry);
        _try = segmentTry;
        _runner = runner;
        _toasts = toasts;
        Title = string.Format(CultureInfo.CurrentCulture, Strings.Compare_Title, title, segmentTry.Number);
        FrameCount = segmentTry.FrameCount;
        FrameRate = segmentTry.Length.TotalSeconds > 0 ? segmentTry.FrameCount / segmentTry.Length.TotalSeconds : 24;
        GraphPoints = BuildGraph(segmentTry.FrameVmaf);
        NoteText = segmentTry.IsHdr ? Strings.Compare_HdrNote : null;
        FrameIndex = WorstFrame();
    }

    /// <summary>Initializes a new instance of the <see cref="CompareViewModel"/> class for a finished encode (the whole film).</summary>
    /// <param name="film">The opened compare.</param>
    /// <param name="runner">Use-case runner.</param>
    /// <param name="toasts">Toasts.</param>
    public CompareViewModel(FilmCompare film, UseCaseRunner runner, ToastService toasts)
    {
        ArgumentNullException.ThrowIfNull(film);
        _film = film;
        _runner = runner;
        _toasts = toasts;
        Title = string.Format(CultureInfo.CurrentCulture, Strings.Compare_FilmTitle, film.Title);
        FrameCount = film.FrameCount;
        FrameRate = film.FrameRate > 0 ? film.FrameRate : 24;
        GraphPoints = BuildGraph([]);
        var notes = new List<string>();
        if (film.IsHdr)
        {
            notes.Add(Strings.Compare_FilmHdrNote);
        }

        if (!film.IsFrameExact)
        {
            notes.Add(Strings.Compare_NotFrameExact);
        }

        NoteText = notes.Count > 0 ? string.Join(" ", notes) : null;

        // A tenth into the film: the first frames are often black.
        FrameIndex = (int)Math.Min(MaxFrame, film.FrameCount / 10);
    }

    /// <summary>Gets the window title.</summary>
    public string Title { get; }

    /// <summary>Gets the number of frames that can be compared.</summary>
    public long FrameCount { get; }

    /// <summary>Gets the frame rate (frame stepping by seconds, the time shown).</summary>
    public double FrameRate { get; }

    /// <summary>Gets the last frame index.</summary>
    public int MaxFrame => (int)Math.Clamp(FrameCount - 1, 0, int.MaxValue);

    /// <summary>Gets the slider's large step: ten seconds of film.</summary>
    public int TenSeconds => Math.Max(1, (int)Math.Round(FrameRate * 10));

    /// <summary>Gets a value indicating whether the whole film is compared (seconds steps instead of the VMAF graph).</summary>
    public bool IsFilm => _film is not null;

    /// <summary>Gets the modes.</summary>
    public IReadOnlyList<CompareMode> Modes { get; } = Enum.GetValues<CompareMode>();

    /// <summary>Gets the zoom levels.</summary>
    public IReadOnlyList<CompareZoom> Zooms { get; } = Enum.GetValues<CompareZoom>();

    /// <summary>Gets the VMAF graph points.</summary>
    public PointCollection GraphPoints { get; }

    /// <summary>Gets a value indicating whether per-frame VMAF exists.</summary>
    public bool HasGraph => _try is { FrameVmaf.Count: > 1 };

    /// <summary>Gets the note under the slider (HDR frames tonemapped, frames possibly a frame apart).</summary>
    public string? NoteText { get; }

    /// <summary>Gets or sets the frame shown.</summary>
    [ObservableProperty]
    public partial int FrameIndex { get; set; }

    /// <summary>Gets or sets the mode.</summary>
    [ObservableProperty]
    public partial CompareMode Mode { get; set; }

    /// <summary>Gets or sets the zoom.</summary>
    [ObservableProperty]
    public partial CompareZoom Zoom { get; set; }

    /// <summary>Gets or sets the current zoom in percent of the screen's pixels (set by the window).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomText))]
    public partial double ZoomPercent { get; set; } = 100;

    /// <summary>Gets the current zoom as text.</summary>
    public string ZoomText => string.Format(CultureInfo.CurrentCulture, Strings.Compare_ZoomValue, ZoomPercent);

    /// <summary>Gets or sets the divider position (0–1) of the wipe mode.</summary>
    [ObservableProperty]
    public partial double WipePosition { get; set; } = 0.5;

    /// <summary>Gets or sets a value indicating whether the toggle mode shows the encoded frame.</summary>
    [ObservableProperty]
    public partial bool ShowEncoded { get; set; } = true;

    /// <summary>Gets or sets the original frame.</summary>
    [ObservableProperty]
    public partial BitmapSource? ReferenceImage { get; set; }

    /// <summary>Gets or sets the encoded frame.</summary>
    [ObservableProperty]
    public partial BitmapSource? EncodedImage { get; set; }

    /// <summary>Gets or sets the difference image.</summary>
    [ObservableProperty]
    public partial BitmapSource? DifferenceImage { get; set; }

    /// <summary>Gets or sets the info line (frame, time, VMAF of the frame).</summary>
    [ObservableProperty]
    public partial string InfoText { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether a frame is being extracted.</summary>
    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    /// <summary>Gets the frame-cursor x position on the graph.</summary>
    public double CursorX => FrameCount > 1 ? FrameIndex * GraphWidth / (FrameCount - 1) : 0;

    /// <summary>Gets the image width in pixels (0 before the first frame).</summary>
    public double ImageWidth => ReferenceImage?.PixelWidth ?? 0;

    /// <summary>Gets the image height in pixels.</summary>
    public double ImageHeight => ReferenceImage?.PixelHeight ?? 0;

    /// <summary>Gets the clip of the encoded frame on top of the original (wipe and toggle modes).</summary>
    public Geometry EncodedClip
    {
        get
        {
            var width = ImageWidth;
            var height = ImageHeight;
            return Mode switch
            {
                CompareMode.Toggle => new RectangleGeometry(ShowEncoded ? new Rect(0, 0, width, height) : Rect.Empty),
                CompareMode.Wipe => new RectangleGeometry(new Rect(width * WipePosition, 0, Math.Max(0, width * (1 - WipePosition)), height)),
                _ => new RectangleGeometry(new Rect(0, 0, width, height)),
            };
        }
    }

    /// <summary>Gets the divider x position in image pixels.</summary>
    public double DividerX => ImageWidth * WipePosition;

    /// <summary>Gets the zoom factor of the fixed zoom levels in screen pixels per image pixel (Fit and Free are set by the window).</summary>
    public double ZoomFactor => Zoom switch
    {
        CompareZoom.Double => 2,
        CompareZoom.Quadruple => 4,
        _ => 1,
    };

    /// <summary>Loads the first frame.</summary>
    /// <returns>A task.</returns>
    public Task InitializeAsync() => ReferenceImage is null && !IsLoading ? LoadAsync() : Task.CompletedTask;

    /// <summary>Moves to the frame under a point of the VMAF graph.</summary>
    /// <param name="x">Horizontal position on the graph.</param>
    public void JumpToGraph(double x) => FrameIndex = (int)Math.Round(Math.Clamp(x / GraphWidth, 0, 1) * MaxFrame);

    [RelayCommand]
    private void Previous() => Step(-1);

    [RelayCommand]
    private void Next() => Step(1);

    [RelayCommand]
    private void SecondBack() => Step(-(int)Math.Round(FrameRate));

    [RelayCommand]
    private void SecondForward() => Step((int)Math.Round(FrameRate));

    [RelayCommand]
    private void Back() => Step(-TenSeconds);

    [RelayCommand]
    private void Forward() => Step(TenSeconds);

    [RelayCommand]
    private void Worst() => FrameIndex = WorstFrame(exceptNear: FrameIndex);

    [RelayCommand]
    private void ToggleFrame() => ShowEncoded = !ShowEncoded;

    partial void OnFrameIndexChanged(int value)
    {
        OnPropertyChanged(nameof(CursorX));
        _ = LoadAsync();
    }

    partial void OnModeChanged(CompareMode value)
    {
        OnPropertyChanged(nameof(EncodedClip));
        if (value == CompareMode.Difference && DifferenceImage is null)
        {
            _ = LoadAsync();
        }
    }

    partial void OnZoomChanged(CompareZoom value) => OnPropertyChanged(nameof(ZoomFactor));

    partial void OnWipePositionChanged(double value)
    {
        OnPropertyChanged(nameof(EncodedClip));
        OnPropertyChanged(nameof(DividerX));
    }

    partial void OnShowEncodedChanged(bool value) => OnPropertyChanged(nameof(EncodedClip));

    private void Step(int frames) => FrameIndex = Math.Clamp(FrameIndex + frames, 0, MaxFrame);

    private int WorstFrame(int? exceptNear = null)
    {
        var values = _try?.FrameVmaf ?? [];
        if (values.Count == 0)
        {
            return exceptNear ?? 0;
        }

        // The next worst frame that is not right next to the current one (repeated clicks walk through the worst places).
        var order = values.Select((vmaf, index) => (vmaf, index)).OrderBy(pair => pair.vmaf);
        foreach (var (_, index) in order)
        {
            if (exceptNear is not { } current || Math.Abs(index - current) > 12)
            {
                return index;
            }
        }

        return 0;
    }

    private async Task LoadAsync()
    {
        _loading?.Cancel();
        var cancellation = new CancellationTokenSource();
        _loading = cancellation;
        var index = FrameIndex;
        var withDifference = Mode == CompareMode.Difference;
        IsLoading = true;
        try
        {
            var frames = await ExtractAsync(index, withDifference, cancellation.Token).ConfigureAwait(true);
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            if (frames.IsFailure)
            {
                _toasts.Show(ToastKind.Warning, Title, frames.Error!.Message);
                return;
            }

            ReferenceImage = Load(frames.Value.ReferenceImage);
            EncodedImage = Load(frames.Value.EncodedImage);
            DifferenceImage = frames.Value.DifferenceImage is { } difference ? Load(difference) : null;
            OnPropertyChanged(nameof(ImageWidth));
            OnPropertyChanged(nameof(ImageHeight));
            OnPropertyChanged(nameof(EncodedClip));
            OnPropertyChanged(nameof(DividerX));
            InfoText = Info(index);
        }
        catch (OperationCanceledException)
        {
            // A newer frame was requested.
        }
        finally
        {
            if (ReferenceEquals(_loading, cancellation))
            {
                IsLoading = false;
            }
        }
    }

    private Task<Result<CompareFrames>> ExtractAsync(int index, bool withDifference, CancellationToken cancellationToken)
    {
        if (_film is { } film)
        {
            return _runner.RunAsync<GetFilmCompareFramesHandler, Result<CompareFrames>>(
                handler => Task.Run(() => handler.HandleAsync(film, index, withDifference, cancellationToken), cancellationToken));
        }

        var segmentTry = _try!;
        return _runner.RunAsync<GetCompareFramesHandler, Result<CompareFrames>>(
            handler => Task.Run(() => handler.HandleAsync(segmentTry, index, withDifference, cancellationToken), cancellationToken));
    }

    private string Info(int index)
    {
        if (_film is { } film)
        {
            return string.Format(CultureInfo.CurrentCulture, Strings.Compare_FilmInfo, index + 1, FrameCount, Clock(film.TimeOf(index)));
        }

        var segmentTry = _try!;
        var time = segmentTry.Start + TimeSpan.FromSeconds(index / FrameRate);
        var vmaf = index < segmentTry.FrameVmaf.Count ? segmentTry.FrameVmaf[index].ToString("0.0", CultureInfo.CurrentCulture) : "–";
        return string.Format(CultureInfo.CurrentCulture, Strings.Compare_Info, index + 1, FrameCount, Clock(time), vmaf);
    }

    private static string Clock(TimeSpan time) => time.ToString(@"h\:mm\:ss\.fff", CultureInfo.CurrentCulture);

    private static BitmapImage Load(string path)
    {
        // OnLoad: the PNG is not kept open (the segment and compare folders are cleaned later).
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(path);
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static PointCollection BuildGraph(IReadOnlyList<double> values)
    {
        var points = new PointCollection();
        if (values.Count >= 2)
        {
            // Scaled from the lowest value (at least 60) to 100, so the dips are visible.
            var floor = Math.Min(60, Math.Floor(values.Min() / 10) * 10);
            for (var i = 0; i < values.Count; i++)
            {
                var x = i * GraphWidth / (values.Count - 1);
                var y = GraphHeight - ((Math.Clamp(values[i], floor, 100) - floor) / (100 - floor) * GraphHeight);
                points.Add(new Point(x, y));
            }
        }

        points.Freeze();
        return points;
    }
}
