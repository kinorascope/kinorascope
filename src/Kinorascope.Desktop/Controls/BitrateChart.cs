using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.Themes;
using Kinorascope.Domain.Bitrate;

namespace Kinorascope.Desktop.Controls;

/// <summary>One file drawn by the <see cref="BitrateChart"/>.</summary>
/// <param name="Name">Its name in the legend and the tooltip.</param>
/// <param name="Video">Its video.</param>
/// <param name="Loudness">The momentary loudness of the track shown, if measured.</param>
/// <param name="WholeLoudness">The track's whole-file loudness, if measured.</param>
/// <param name="SoundEnd">Where the track's sound ends, if measured.</param>
public sealed record BitrateChartLine(string Name, BitrateSeries Video, IReadOnlyList<byte>? Loudness, double? WholeLoudness, double? SoundEnd);

/// <summary>What the <see cref="BitrateChart"/> draws: the file, maybe a second one (the earlier file / the original, dashed), and the frames read for a view.</summary>
/// <param name="primary">The file.</param>
/// <param name="other">The second file, if any.</param>
/// <param name="dim">Whether the graph is greyed (outdated).</param>
/// <param name="canReadFrames">Whether single frames of the file can be read for a view (a profile kept per second of a file still as measured).</param>
public sealed class BitrateChartData(BitrateChartLine primary, BitrateChartLine? other, bool dim, bool canReadFrames)
{
    /// <summary>Gets the file.</summary>
    public BitrateChartLine Primary { get; } = primary;

    /// <summary>Gets the second file.</summary>
    public BitrateChartLine? Other { get; } = other;

    /// <summary>Gets a value indicating whether the graph is greyed.</summary>
    public bool Dim { get; } = dim;

    /// <summary>Gets a value indicating whether frames can be read for a view.</summary>
    public bool CanReadFrames { get; } = canReadFrames;

    /// <summary>Gets the length shown.</summary>
    public double Duration => Math.Max(Primary.Video.Duration, Other?.Video.Duration ?? 0);

    /// <summary>Gets or sets the frames read for the view (a profile kept per second).</summary>
    public FrameWindow? LiveFrames { get; set; }

    /// <summary>Gets or sets a value indicating whether frames are being read.</summary>
    public bool ReadingFrames { get; set; }

    /// <summary>Returns the frames of the primary file for a range, when known.</summary>
    /// <param name="from">Range start.</param>
    /// <param name="to">Range end.</param>
    /// <returns>The frames, or <see langword="null"/>.</returns>
    public FrameWindow? FramesFor(double from, double to) =>
        Primary.Video.Frames ?? (LiveFrames is { } live && live.Covers(Math.Max(0, from), Math.Min(Duration, to)) ? live : null);
}

/// <summary>A range of seconds the chart wants the frames of.</summary>
/// <param name="From">Start.</param>
/// <param name="To">End.</param>
public sealed record FrameRange(double From, double To);

/// <summary>
/// The bitrate &amp; sound chart: a whole-file overview with the view window, the video bitrate above and the
/// loudness below on one time axis (never two Y axes), drawn at a level that keeps ≥ 3 px per point (<see cref="BitrateSeriesPolicy.Level"/>):
/// averages with the band of the lowest to highest second, single frames as bars with the key frames marked; a second file dashed. Wheel
/// zooms at the pointer, drag moves, Shift + drag zooms into a range, double-click shows the whole file; ← → + − Home. One crosshair and
/// one tooltip for both charts (with <see cref="Picture"/> when the page grabbed one). Colours from <see cref="ChartPalette"/>.
/// </summary>
public sealed class BitrateChart : FrameworkElement
{
    /// <summary>The theme's chart colours.</summary>
    public static readonly DependencyProperty PaletteProperty = DependencyProperty.Register(
        nameof(Palette), typeof(ChartPalette), typeof(BitrateChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((BitrateChart)d)._pens = null));

    /// <summary>What is drawn.</summary>
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(
        nameof(Data), typeof(BitrateChartData), typeof(BitrateChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((BitrateChart)d).OnDataChanged()));

    /// <summary>The view's start (seconds).</summary>
    public static readonly DependencyProperty ViewStartProperty = DependencyProperty.Register(
        nameof(ViewStart), typeof(double), typeof(BitrateChart), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    /// <summary>The view's end (seconds).</summary>
    public static readonly DependencyProperty ViewEndProperty = DependencyProperty.Register(
        nameof(ViewEnd), typeof(double), typeof(BitrateChart), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    /// <summary>Whether the second file is drawn.</summary>
    public static readonly DependencyProperty ShowOtherProperty = DependencyProperty.Register(
        nameof(ShowOther), typeof(bool), typeof(BitrateChart), new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The moment under the pointer (NaN: none) — the page grabs its picture.</summary>
    public static readonly DependencyProperty HoverTimeProperty = DependencyProperty.Register(
        nameof(HoverTime), typeof(double), typeof(BitrateChart), new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    /// <summary>The picture of the moment under the pointer, shown in the tooltip.</summary>
    public static readonly DependencyProperty PictureProperty = DependencyProperty.Register(
        nameof(Picture), typeof(ImageSource), typeof(BitrateChart), new FrameworkPropertyMetadata(null, (d, _) => ((BitrateChart)d).RefreshTip()));

    /// <summary>Asked with a <see cref="FrameRange"/> when single frames would be drawn but are not known.</summary>
    public static readonly DependencyProperty RequestFramesCommandProperty = DependencyProperty.Register(
        nameof(RequestFramesCommand), typeof(ICommand), typeof(BitrateChart), new FrameworkPropertyMetadata(null));

    private const double Left = 62;
    private const double Right = 16;
    private const double OverviewHeight = 36;
    private const double HeaderHeight = 24;
    private const double Gap = 8;
    private const double AxisHeight = 20;
    private const double LoudnessFloor = -60;
    private static readonly ChartPalette NoPalette = new();
    private static readonly Typeface Font = new("Segoe UI");
    private static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly double[] TimeSteps = [0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600];

    private readonly ToolTip _tip = new() { Placement = PlacementMode.Relative };
    private ChartPens? _pens;
    private Rect _overview;
    private Rect _rate;
    private Rect _loud;
    private Drag? _drag;
    private double? _selectionTo;
    private FrameRange? _requested;
    private Point _pointer;

    /// <summary>Initializes a new instance of the <see cref="BitrateChart"/> class.</summary>
    public BitrateChart()
    {
        Focusable = true;
        FocusVisualStyle = null;
        SnapsToDevicePixels = true;
        _tip.PlacementTarget = this;
        SetResourceReference(PaletteProperty, ThemeKeys.ChartPalette);
    }

    /// <summary>Gets or sets the theme's chart colours.</summary>
    public ChartPalette? Palette
    {
        get => (ChartPalette?)GetValue(PaletteProperty);
        set => SetValue(PaletteProperty, value);
    }

    /// <summary>Gets or sets what is drawn.</summary>
    public BitrateChartData? Data
    {
        get => (BitrateChartData?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    /// <summary>Gets or sets the view's start.</summary>
    public double ViewStart
    {
        get => (double)GetValue(ViewStartProperty);
        set => SetValue(ViewStartProperty, value);
    }

    /// <summary>Gets or sets the view's end.</summary>
    public double ViewEnd
    {
        get => (double)GetValue(ViewEndProperty);
        set => SetValue(ViewEndProperty, value);
    }

    /// <summary>Gets or sets a value indicating whether the second file is drawn.</summary>
    public bool ShowOther
    {
        get => (bool)GetValue(ShowOtherProperty);
        set => SetValue(ShowOtherProperty, value);
    }

    /// <summary>Gets or sets the moment under the pointer.</summary>
    public double HoverTime
    {
        get => (double)GetValue(HoverTimeProperty);
        set => SetValue(HoverTimeProperty, value);
    }

    /// <summary>Gets or sets the picture of the moment under the pointer.</summary>
    public ImageSource? Picture
    {
        get => (ImageSource?)GetValue(PictureProperty);
        set => SetValue(PictureProperty, value);
    }

    /// <summary>Gets or sets the command asked for frames.</summary>
    public ICommand? RequestFramesCommand
    {
        get => (ICommand?)GetValue(RequestFramesCommandProperty);
        set => SetValue(RequestFramesCommandProperty, value);
    }

    private ChartPalette Theme => Palette ?? NoPalette;

    private ChartPens Pens => _pens ??= new ChartPens(Theme);

    /// <summary>Formats a time (pure): h:mm:ss for a long file, m:ss otherwise, tenths when asked.</summary>
    /// <param name="seconds">The time.</param>
    /// <param name="hours">Whether hours are shown.</param>
    /// <param name="tenths">Whether tenths are shown.</param>
    /// <returns>The text.</returns>
    public static string FormatTime(double seconds, bool hours, bool tenths = false)
    {
        seconds = Math.Max(0, seconds);
        var whole = (long)Math.Floor(seconds + (tenths ? 0 : 1e-6));
        var text = hours
            ? string.Create(CultureInfo.InvariantCulture, $"{whole / 3600}:{whole % 3600 / 60:00}:{whole % 60:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{whole / 60}:{whole % 60:00}");
        return tenths ? text + CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator + ((int)Math.Floor((seconds - whole) * 10 + 1e-6)).ToString(CultureInfo.InvariantCulture) : text;
    }

    /// <summary>Formats a bitrate (kbit/s) as Mbps or kbps.</summary>
    /// <param name="kbps">The rate.</param>
    /// <returns>The text.</returns>
    public static string FormatRate(double kbps) => kbps >= 1000
        ? string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_Mbps, kbps / 1000)
        : string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_Kbps, kbps);

    /// <summary>Formats a loudness value.</summary>
    /// <param name="lufs">LUFS, or <see langword="null"/> for silence.</param>
    /// <returns>The text.</returns>
    public static string FormatLoudness(double? lufs) =>
        lufs is { } value && value > LoudnessScale.AbsoluteGate ? string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_Lufs, value).Replace('-', '−') : Strings.Bitrate_Silence;

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 800 : availableSize.Width, double.IsInfinity(availableSize.Height) ? 460 : availableSize.Height);

    /// <inheritdoc />
    protected override void OnRender(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        drawingContext.DrawRectangle(Theme.Surface, null, new Rect(0, 0, ActualWidth, ActualHeight));
        var data = Data;
        if (data is null || data.Duration <= 0 || ActualWidth < 200 || ActualHeight < 200)
        {
            return;
        }

        var (from, to) = View(data);
        var width = Math.Max(20, ActualWidth - Left - Right);
        var rest = Math.Max(120, ActualHeight - OverviewHeight - (2 * HeaderHeight) - (2 * Gap) - AxisHeight - Gap);
        _overview = new Rect(Left, 0, width, OverviewHeight);
        var rateTop = OverviewHeight + Gap + HeaderHeight;
        _rate = new Rect(Left, rateTop, width, rest * 0.62);
        var loudTop = _rate.Bottom + Gap + HeaderHeight;
        _loud = new Rect(Left, loudTop, width, rest * 0.38);

        DrawOverview(drawingContext, data, from, to, dpi);
        var hours = data.Duration >= 3600;
        var level = BitrateSeriesPolicy.Level(to - from, width, data.Primary.Video.FrameRate);
        var frames = level.IsFrames ? data.FramesFor(from, to) : null;
        if (level.IsFrames && frames is null)
        {
            AskForFrames(data, from, to);
            level = new ChartLevel(false, 1);
        }

        if (data.Dim)
        {
            drawingContext.PushOpacity(0.45);
        }

        DrawRate(drawingContext, data, level, frames, from, to, dpi);
        DrawLoudness(drawingContext, data, level, from, to, dpi, hours);
        if (data.Dim)
        {
            drawingContext.Pop();
        }

        // Headers: title, caption, legend.
        var rateCaption = level.IsFrames ? Strings.Bitrate_CaptionFrames
            : frames is null && BitrateSeriesPolicy.Level(to - from, width, data.Primary.Video.FrameRate).IsFrames
                ? (data.ReadingFrames ? Strings.Bitrate_CaptionReading : Strings.Bitrate_CaptionNoFrames)
            : level.BucketSeconds <= 1 ? Strings.Bitrate_CaptionSecond
            : string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_CaptionBucket, Bucket(level.BucketSeconds));
        var loudCaption = level.IsFrames ? Strings.Bitrate_CaptionLoudFrames
            : level.BucketSeconds <= 1 ? Strings.Bitrate_CaptionLoudSecond
            : string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_CaptionLoudBucket, Bucket(level.BucketSeconds));
        DrawHeader(drawingContext, level.IsFrames ? Strings.Bitrate_ChartFrames : Strings.Bitrate_ChartRate, rateCaption, rateTop - HeaderHeight, data, dpi);
        DrawHeader(drawingContext, Strings.Bitrate_ChartLoudness, loudCaption, loudTop - HeaderHeight, data, dpi);

        if (_drag is { Selecting: true } drag && _selectionTo is { } selection)
        {
            var x0 = Math.Clamp(Math.Min(drag.StartX, selection), Left, Left + width);
            var x1 = Math.Clamp(Math.Max(drag.StartX, selection), Left, Left + width);
            var fill = Theme.SeriesBrush(0).Clone();
            fill.Opacity = 0.15;
            fill.Freeze();
            drawingContext.DrawRectangle(fill, null, new Rect(x0, _rate.Top, Math.Max(1, x1 - x0), _loud.Bottom - _rate.Top));
        }
    }

    /// <inheritdoc />
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseWheel(e);
        if (Data is not { } data || !InPlots(e.GetPosition(this)))
        {
            return;
        }

        var (from, to) = View(data);
        var at = Math.Clamp(TimeAt(e.GetPosition(this).X, from, to), from, to);
        var factor = e.Delta > 0 ? 0.8 : 1.25;
        SetView(at - ((at - from) * factor), at + ((to - at) * factor));
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (Data is not { } data)
        {
            return;
        }

        var point = e.GetPosition(this);
        var (from, to) = View(data);
        if (e.ClickCount == 2 && InPlots(point))
        {
            SetView(0, data.Duration);
            e.Handled = true;
            return;
        }

        if (_overview.Contains(point))
        {
            var at = (point.X - _overview.Left) / _overview.Width * data.Duration;
            if (at < from || at > to)
            {
                var half = (to - from) / 2;
                SetView(at - half, at + half);
                (from, to) = View(data);
            }

            _drag = new Drag(point.X, from, to, Overview: true, Selecting: false);
        }
        else if (InPlots(point))
        {
            _drag = new Drag(point.X, from, to, Overview: false, Selecting: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            if (!_drag.Selecting)
            {
                Cursor = Cursors.SizeWE;
            }
        }
        else
        {
            return;
        }

        CaptureMouse();
        HideTip();
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnMouseMove(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseMove(e);
        if (Data is not { } data)
        {
            return;
        }

        var point = e.GetPosition(this);
        _pointer = point;
        if (_drag is { } drag && IsMouseCaptured)
        {
            if (drag.Overview)
            {
                var shift = (point.X - drag.StartX) / _overview.Width * data.Duration;
                SetView(drag.From + shift, drag.To + shift);
            }
            else if (drag.Selecting)
            {
                _selectionTo = point.X;
                InvalidateVisual();
            }
            else
            {
                var shift = (point.X - drag.StartX) / _rate.Width * (drag.To - drag.From);
                SetView(drag.From - shift, drag.To - shift);
            }

            return;
        }

        if (!InPlots(point))
        {
            HideTip();
            return;
        }

        var (from, to) = View(data);
        HoverTime = Math.Clamp(TimeAt(point.X, from, to), 0, data.Duration);
        InvalidateVisual();
        RefreshTip();
    }

    /// <inheritdoc />
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseLeftButtonUp(e);
        if (_drag is { } drag && Data is { } data)
        {
            if (drag.Selecting && _selectionTo is { } selection && Math.Abs(selection - drag.StartX) > 6)
            {
                var a = TimeAt(Math.Min(selection, drag.StartX), drag.From, drag.To);
                var b = TimeAt(Math.Max(selection, drag.StartX), drag.From, drag.To);
                SetView(a, b);
            }
        }

        _drag = null;
        _selectionTo = null;
        Cursor = null;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_drag is null)
        {
            HideTip();
        }
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnKeyDown(e);
        if (Data is not { } data)
        {
            return;
        }

        var (from, to) = View(data);
        var span = to - from;
        var middle = (from + to) / 2;
        switch (e.Key)
        {
            case Key.Left:
                SetView(from - (span * 0.1), to - (span * 0.1));
                break;
            case Key.Right:
                SetView(from + (span * 0.1), to + (span * 0.1));
                break;
            case Key.Add or Key.OemPlus:
                SetView(middle - (span * 0.4), middle + (span * 0.4));
                break;
            case Key.Subtract or Key.OemMinus:
                SetView(middle - (span * 0.625), middle + (span * 0.625));
                break;
            case Key.Home:
                SetView(0, data.Duration);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private static string Bucket(double seconds) => seconds >= 60
        ? string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_Minutes, seconds / 60)
        : string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_Seconds, seconds);

    private static FormattedText Text(string text, Brush brush, double size, double dpi, Typeface? face = null) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face ?? Font, size, brush, dpi);

    private static Geometry Polyline(IReadOnlyList<Point> points)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            if (points.Count > 0)
            {
                context.BeginFigure(points[0], false, false);
                context.PolyLineTo([.. points.Skip(1)], true, true);
            }
        }

        geometry.Freeze();
        return geometry;
    }

    private static Geometry Band(IReadOnlyList<Point> top, IReadOnlyList<Point> bottom)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            if (top.Count > 0)
            {
                context.BeginFigure(top[0], true, true);
                context.PolyLineTo([.. top.Skip(1), .. bottom.Reverse()], false, false);
            }
        }

        geometry.Freeze();
        return geometry;
    }

    private (double From, double To) View(BitrateChartData data)
    {
        var from = ViewStart;
        var to = ViewEnd;
        if (!(to > from) || to - from > data.Duration + 1e-6 || from < 0)
        {
            return (0, data.Duration);
        }

        return (from, Math.Min(to, data.Duration));
    }

    private void SetView(double from, double to)
    {
        if (Data is not { } data)
        {
            return;
        }

        var span = Math.Clamp(to - from, Math.Min(BitrateSeriesPolicy.MinimumSpan, data.Duration), data.Duration);
        var start = Math.Clamp(from, 0, Math.Max(0, data.Duration - span));
        ViewStart = start;
        ViewEnd = start + span;
    }

    private bool InPlots(Point point) =>
        point.X >= _rate.Left && point.X <= _rate.Right && point.Y >= _rate.Top && point.Y <= _loud.Bottom;

    private double TimeAt(double x, double from, double to) => from + ((x - _rate.Left) / Math.Max(1, _rate.Width) * (to - from));

    private double X(double time, double from, double to) => _rate.Left + ((time - from) / Math.Max(1e-9, to - from) * _rate.Width);

    private void OnDataChanged()
    {
        _requested = null;
        RefreshTip();
    }

    private void AskForFrames(BitrateChartData data, double from, double to)
    {
        if (!data.CanReadFrames || data.ReadingFrames)
        {
            return;
        }

        var range = new FrameRange(Math.Max(0, Math.Floor(from)), Math.Min(data.Duration, Math.Ceiling(to)));
        if (_requested is { } asked && asked.From <= range.From && asked.To >= range.To)
        {
            return;
        }

        var padded = new FrameRange(Math.Max(0, range.From - Math.Ceiling((to - from) / 2)), Math.Min(data.Duration, range.To + Math.Ceiling((to - from) / 2)));
        if (RequestFramesCommand is { } command && command.CanExecute(padded))
        {
            _requested = padded;
            Dispatcher.BeginInvoke(() => command.Execute(padded));
        }
    }

    private void DrawOverview(DrawingContext context, BitrateChartData data, double from, double to, double dpi)
    {
        var video = data.Primary.Video;
        const int step = 30;
        var points = new List<Point> { new(_overview.Left, _overview.Bottom) };
        double max = 1;
        var values = new List<(double Second, double Bytes)>();
        for (var second = 0; second < video.Seconds; second += step)
        {
            var end = Math.Min(video.Seconds, second + step);
            var bytes = video.BytesBetween(second, end) / (double)Math.Max(1, end - second);
            values.Add((second, bytes));
            max = Math.Max(max, bytes);
        }

        foreach (var (second, bytes) in values)
        {
            points.Add(new Point(_overview.Left + (second / data.Duration * _overview.Width), _overview.Bottom - 2 - (bytes / max * (_overview.Height - 6))));
        }

        points.Add(new Point(_overview.Left + (Math.Min(video.Seconds, data.Duration) / data.Duration * _overview.Width), _overview.Bottom));
        var area = Theme.Axis.Clone();
        area.Opacity = 0.9;
        area.Freeze();
        context.DrawGeometry(area, null, Band(points, []));
        var x0 = _overview.Left + (from / data.Duration * _overview.Width);
        var x1 = _overview.Left + (to / data.Duration * _overview.Width);
        var window = Theme.SeriesBrush(0).Clone();
        window.Opacity = 0.16;
        window.Freeze();
        context.DrawRectangle(window, ChartPalette.Pen(Theme.SeriesBrush(0), 1.5), new Rect(x0, 1, Math.Max(3, x1 - x0), _overview.Height - 2));
        var label = Text(FormatTime(data.Duration, data.Duration >= 3600), Theme.TextSecondary, 10.5, dpi);
        context.DrawText(label, new Point(_overview.Left - 6 - label.Width, (_overview.Height - label.Height) / 2));
    }

    private void DrawTimeGrid(DrawingContext context, Rect plot, double from, double to, bool labels, bool hours, double dpi)
    {
        var span = to - from;
        var step = TimeSteps.FirstOrDefault(s => plot.Width / (span / s) >= 90, TimeSteps[^1]);
        for (var t = Math.Ceiling(from / step) * step; t <= to + 1e-9; t += step)
        {
            var x = X(t, from, to);
            context.DrawLine(Pens.Grid, new Point(x, plot.Top), new Point(x, plot.Bottom));
            if (labels)
            {
                var text = Text(FormatTime(t, hours, step < 1), Theme.TextSecondary, 11, dpi);
                var left = Math.Clamp(x - (text.Width / 2), plot.Left - 20, plot.Right - text.Width + 10);
                context.DrawText(text, new Point(left, plot.Bottom + 4));
            }
        }
    }

    private void DrawYTicks(DrawingContext context, Rect plot, IReadOnlyList<double> ticks, Func<double, double> y, Func<double, string> label, double dpi, double? zero)
    {
        foreach (var tick in ticks)
        {
            var at = y(tick);
            context.DrawLine(zero is { } z && Math.Abs(tick - z) < 1e-9 ? Pens.Axis : Pens.Grid, new Point(plot.Left, at), new Point(plot.Right, at));
            var text = Text(label(tick), Theme.TextSecondary, 11, dpi);
            context.DrawText(text, new Point(plot.Left - 8 - text.Width, at - (text.Height / 2)));
        }
    }

    private void DrawRate(DrawingContext context, BitrateChartData data, ChartLevel level, FrameWindow? frames, double from, double to, double dpi)
    {
        var lines = new List<(BitrateChartLine Line, int Slot, IReadOnlyList<RatePoint> Points)>();
        if (data.Other is { } other && ShowOther)
        {
            lines.Add((other, 1, level.IsFrames
                ? (other.Video.Frames is { } otherFrames ? BitrateSeriesPolicy.FramePoints(otherFrames, from, to, other.Video.FrameRate) : [])
                : BitrateSeriesPolicy.Rate(other.Video, from, to, level.BucketSeconds)));
        }

        lines.Add((data.Primary, 0, level.IsFrames
            ? BitrateSeriesPolicy.FramePoints(frames!, from, to, data.Primary.Video.FrameRate)
            : BitrateSeriesPolicy.Rate(data.Primary.Video, from, to, level.BucketSeconds)));

        // Frames: every bar counts (a key frame is what the zoom is for). Buckets: only what is drawn, rare peaks of the band cut at the
        // top and marked (BitrateSeriesPolicy.AxisReach).
        var drawsBand = !level.IsFrames && level.BucketSeconds > 1;
        var reach = level.IsFrames
            ? Math.Max(1, lines.SelectMany(l => l.Points).Select(p => Math.Max(p.Value, l0(p))).DefaultIfEmpty(0).Max() * 1.08)
            : Math.Max(100, BitrateSeriesPolicy.AxisReach(
                lines.SelectMany(l => l.Points).Select(p => p.Value),
                drawsBand ? lines.Where(l => l.Slot == 0).SelectMany(l => l.Points).Select(p => p.High) : [],
                data.Primary.Video.AverageKbps));
        var ticks = QualityChart.NiceTicks(0, reach, 5);
        var top = ticks[^1];
        double Y(double value) => _rate.Bottom - (value / top * _rate.Height);
        var format = QualityChart.TickFormat(level.IsFrames ? ticks : [.. ticks.Select(t => t / 1000)]);
        DrawYTicks(context, _rate, ticks, Y, tick => (level.IsFrames ? tick : tick / 1000).ToString(format, CultureInfo.CurrentCulture), dpi, 0);
        DrawTimeGrid(context, _rate, from, to, labels: false, hours: data.Duration >= 3600, dpi);
        context.PushClip(new RectangleGeometry(new Rect(_rate.Left, _rate.Top - 14, _rate.Width, _rate.Height + 14)));
        foreach (var (line, slot, points) in lines)
        {
            var brush = Theme.SeriesBrush(slot);
            if (points.Count == 0)
            {
                continue;
            }

            if (level.IsFrames)
            {
                if (slot == 0)
                {
                    foreach (var point in points)
                    {
                        var x = X(point.Start, from, to);
                        var w = Math.Max(1, X(point.End, from, to) - x - 1.5);
                        var y = Y(point.Value);
                        context.DrawRoundedRectangle(brush, null, new Rect(x + 0.75, y, w, Math.Max(0.5, _rate.Bottom - y)), Math.Min(2, w / 2), Math.Min(2, w / 2));
                        if (point.IsKey)
                        {
                            var cx = x + 0.75 + (w / 2);
                            var marker = new StreamGeometry();
                            using (var g = marker.Open())
                            {
                                g.BeginFigure(new Point(cx - 5, y - 3), true, true);
                                g.PolyLineTo([new Point(cx + 5, y - 3), new Point(cx, y - 11)], false, false);
                            }

                            marker.Freeze();
                            context.DrawGeometry(Theme.TextPrimary, null, marker);
                        }
                    }
                }
                else
                {
                    var steps = new List<Point>();
                    foreach (var point in points)
                    {
                        steps.Add(new Point(X(point.Start, from, to), Y(point.Value)));
                        steps.Add(new Point(X(point.End, from, to), Y(point.Value)));
                    }

                    context.DrawGeometry(null, ChartPalette.Pen(brush, 2, [3, 2]), Polyline(steps));
                }

                continue;
            }

            Point Mid(RatePoint p, double value) => new(X((p.Start + Math.Min(p.End, line.Video.Duration)) / 2, from, to), Y(value));
            if (slot == 0 && level.BucketSeconds > 1)
            {
                var band = brush.Clone();
                band.Opacity = 0.2;
                band.Freeze();
                context.DrawGeometry(band, null, Band([.. points.Select(p => Mid(p, Math.Min(p.High, top)))], [.. points.Select(p => Mid(p, Math.Min(p.Low, top)))]));
                MarkCutPeaks(context, points, top, p => Mid(p, top).X, brush);
            }

            var pen = slot == 0 ? ChartPalette.Pen(brush, 2) : ChartPalette.Pen(brush, 2, [3, 2]);
            context.DrawGeometry(null, pen, Polyline([.. points.Select(p => Mid(p, p.Value))]));
        }

        DrawPartStarts(context, data, _rate, from, to, dpi, labels: true);
        context.Pop();
        if (!level.IsFrames)
        {
            ReferenceLine(context, _rate, Y(data.Primary.Video.AverageKbps),
                string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_FileAverage, FormatRate(data.Primary.Video.AverageKbps)), dpi);
        }

        Crosshair(context, _rate, from, to);

        static double l0(RatePoint p) => p.High;
    }

    /// <summary>
    /// Marks the band's peaks cut at the top of the axis: a small ▲ at the top edge over the highest second of every run of cut buckets (the
    /// tooltip names its value).
    /// </summary>
    private void MarkCutPeaks(DrawingContext context, IReadOnlyList<RatePoint> points, double top, Func<RatePoint, double> x, Brush brush)
    {
        RatePoint? peak = null;
        for (var i = 0; i <= points.Count; i++)
        {
            var point = i < points.Count ? points[i] : null;
            if (point is not null && point.High > top)
            {
                peak = peak is null || point.High > peak.High ? point : peak;
                continue;
            }

            if (peak is not null)
            {
                var cx = x(peak);
                var marker = new StreamGeometry();
                using (var g = marker.Open())
                {
                    g.BeginFigure(new Point(cx - 4.5, _rate.Top + 7), true, true);
                    g.PolyLineTo([new Point(cx + 4.5, _rate.Top + 7), new Point(cx, _rate.Top - 1)], false, false);
                }

                marker.Freeze();
                context.DrawGeometry(brush, null, marker);
                peak = null;
            }
        }
    }

    private void DrawLoudness(DrawingContext context, BitrateChartData data, ChartLevel level, double from, double to, double dpi, bool hours)
    {
        double Y(double? lufs) => _loud.Top + ((0 - Math.Clamp(lufs ?? LoudnessFloor, LoudnessFloor, 0)) / -LoudnessFloor * _loud.Height);
        DrawYTicks(context, _loud, [-60, -45, -30, -15, 0], v => Y(v), v => v == 0 ? "0" : "−" + Math.Abs(v).ToString(CultureInfo.CurrentCulture), dpi, LoudnessFloor);
        DrawTimeGrid(context, _loud, from, to, labels: true, hours, dpi);
        context.PushClip(new RectangleGeometry(_loud));
        var step = level.IsFrames ? LoudnessScale.StepSeconds : level.BucketSeconds;
        var primary = data.Primary;
        if (primary.SoundEnd is { } end && primary.Video.Duration - end > 5 && to > end)
        {
            var x0 = Math.Max(_loud.Left, X(end, from, to));
            var tint = Theme.Grid.Clone();
            tint.Opacity = 0.7;
            tint.Freeze();
            context.DrawRectangle(tint, null, new Rect(x0, _loud.Top, Math.Max(0, _loud.Right - x0), _loud.Height));
            var label = Text(string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_NoSoundAfter, FormatTime(end, hours)), Theme.TextSecondary, 11.5, dpi);
            if (_loud.Right - x0 > label.Width + 12)
            {
                context.DrawText(label, new Point(x0 + 8, _loud.Top + 6));
            }
        }

        var lines = new List<(BitrateChartLine Line, int Slot)>();
        if (data.Other is { Loudness: not null } other && ShowOther)
        {
            lines.Add((other, 1));
        }

        if (primary.Loudness is not null)
        {
            lines.Add((primary, 0));
        }

        foreach (var (line, slot) in lines)
        {
            var points = BitrateSeriesPolicy.Loudness(line.Loudness!, from, to, step);
            if (points.Count == 0)
            {
                continue;
            }

            var brush = Theme.SeriesBrush(slot);
            Point Mid(LoudnessPoint p, double? value) => new(X((p.Start + p.End) / 2, from, to), Y(value));
            if (slot == 0 && step >= 1)
            {
                var band = brush.Clone();
                band.Opacity = 0.2;
                band.Freeze();
                context.DrawGeometry(band, null, Band([.. points.Select(p => Mid(p, p.High))], [.. points.Select(p => Mid(p, p.Low))]));
            }

            var pen = slot == 0 ? ChartPalette.Pen(brush, 2) : ChartPalette.Pen(brush, 2, [3, 2]);
            context.DrawGeometry(null, pen, Polyline([.. points.Select(p => Mid(p, p.Lufs))]));
        }

        DrawPartStarts(context, data, _loud, from, to, dpi, labels: false);
        context.Pop();
        if (primary.WholeLoudness is { } whole)
        {
            ReferenceLine(context, _loud, Y(whole), string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_WholeLoudness, FormatLoudness(whole)), dpi);
        }

        Crosshair(context, _loud, from, to);
    }

    private void DrawPartStarts(DrawingContext context, BitrateChartData data, Rect plot, double from, double to, double dpi, bool labels)
    {
        var starts = data.Primary.Video.PartStarts;
        for (var i = 1; i < starts.Count; i++)
        {
            if (starts[i] < from || starts[i] > to)
            {
                continue;
            }

            var x = X(starts[i], from, to);
            context.DrawLine(Pens.Target, new Point(x, plot.Top), new Point(x, plot.Bottom));
            if (labels)
            {
                context.DrawText(Text(string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_PartStart, i + 1), Theme.TextSecondary, 11, dpi), new Point(x + 4, plot.Top + 2));
            }
        }
    }

    private void ReferenceLine(DrawingContext context, Rect plot, double y, string label, double dpi)
    {
        if (y < plot.Top || y > plot.Bottom)
        {
            return;
        }

        context.DrawLine(ChartPalette.Pen(Theme.TextSecondary, 1.2, [5, 4]), new Point(plot.Left, y), new Point(plot.Right, y));
        var text = Text(label, Theme.TextSecondary, 11, dpi);
        var box = new Rect(plot.Right - text.Width - 8, y - text.Height - 2, text.Width + 6, text.Height);
        var back = Theme.Surface.Clone();
        back.Opacity = 0.85;
        back.Freeze();
        context.DrawRectangle(back, null, box);
        context.DrawText(text, new Point(box.Left + 3, box.Top));
    }

    private void Crosshair(DrawingContext context, Rect plot, double from, double to)
    {
        if (double.IsNaN(HoverTime) || _drag is not null || HoverTime < from || HoverTime > to)
        {
            return;
        }

        var x = X(HoverTime, from, to);
        context.DrawLine(Pens.Crosshair, new Point(x, plot.Top), new Point(x, plot.Bottom));
    }

    private void DrawHeader(DrawingContext context, string title, string caption, double top, BitrateChartData data, double dpi)
    {
        var heading = Text(title, Theme.TextPrimary, 13, dpi, Bold);
        context.DrawText(heading, new Point(Left, top + 3));
        var note = Text(caption, Theme.TextSecondary, 11.5, dpi);
        var legend = data.Other is not null && ShowOther ? 240 : 0;
        note.MaxTextWidth = Math.Max(40, ActualWidth - Left - heading.Width - 16 - Right - legend);
        note.MaxLineCount = 1;
        note.Trimming = TextTrimming.CharacterEllipsis;
        context.DrawText(note, new Point(Left + heading.Width + 12, top + 4.5));
        if (data.Other is null || !ShowOther)
        {
            return;
        }

        var x = ActualWidth - Right;
        foreach (var (name, slot) in new[] { (data.Other.Name, 1), (data.Primary.Name, 0) })
        {
            var text = Text(name, Theme.TextSecondary, 11.5, dpi);
            x -= text.Width;
            context.DrawText(text, new Point(x, top + 4.5));
            x -= 22;
            var y = top + 4.5 + (text.Height / 2);
            context.DrawLine(slot == 0 ? ChartPalette.Pen(Theme.SeriesBrush(0), 2) : ChartPalette.Pen(Theme.SeriesBrush(1), 2, [3, 2]), new Point(x, y), new Point(x + 16, y));
            x -= 14;
        }
    }

    private void RefreshTip()
    {
        if (Data is not { } data || double.IsNaN(HoverTime) || _drag is not null || !IsMouseOver)
        {
            _tip.IsOpen = false;
            return;
        }

        var (from, to) = View(data);
        var level = BitrateSeriesPolicy.Level(to - from, Math.Max(20, _rate.Width), data.Primary.Video.FrameRate);
        var frames = level.IsFrames ? data.FramesFor(from, to) : null;
        if (level.IsFrames && frames is null)
        {
            level = new ChartLevel(false, 1);
        }

        var hours = data.Duration >= 3600;
        var t = HoverTime;
        var panel = new StackPanel { MaxWidth = 340 };
        string when;
        if (level.IsFrames)
        {
            var index = Math.Max(0, BitrateSeriesPolicy.LowerBound(frames!.Times, t + 1e-9) - 1);
            when = index < frames.Count
                ? FormatTime(frames.Times[index], hours, tenths: true) + " · " + string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_TipFrame, frames.FirstNumber + index)
                  + (frames.Keys[index] ? " · " + Strings.Bitrate_TipKey : string.Empty)
                : FormatTime(t, hours, tenths: true);
        }
        else
        {
            var start = Math.Floor(t / level.BucketSeconds) * level.BucketSeconds;
            when = level.BucketSeconds <= 1 ? FormatTime(start, hours) : FormatTime(start, hours) + " – " + FormatTime(Math.Min(data.Duration, start + level.BucketSeconds), hours);
        }

        panel.Children.Add(new TextBlock { Text = when, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        var two = data.Other is not null && ShowOther;
        foreach (var (line, isPrimary) in two ? new[] { (data.Primary, true), (data.Other!, false) } : [(data.Primary, true)])
        {
            var prefix = two ? line.Name + ": " : string.Empty;
            string rate;
            if (level.IsFrames)
            {
                var source = isPrimary ? frames : line.Video.Frames;
                var index = source is null ? -1 : BitrateSeriesPolicy.LowerBound(source.Times, t + 1e-9) - 1;
                rate = source is not null && index >= 0 && index < source.Count ? string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_Kb, source.Sizes[index] / 1024.0) : "—";
            }
            else
            {
                var point = BitrateSeriesPolicy.Rate(line.Video, t, t + 1e-6, level.BucketSeconds).FirstOrDefault();
                rate = point is null ? "—"
                    : level.BucketSeconds <= 1 ? FormatRate(point.Value)
                    : string.Format(CultureInfo.CurrentCulture, Strings.Bitrate_TipAverage, FormatRate(point.Value), FormatRate(point.Low), FormatRate(point.High));
            }

            panel.Children.Add(new TextBlock { Text = prefix + rate });
            if (line.Loudness is { } loudness)
            {
                var step = level.IsFrames ? LoudnessScale.StepSeconds : level.BucketSeconds;
                var point = BitrateSeriesPolicy.Loudness(loudness, t, t + 1e-6, step).FirstOrDefault(p => t >= p.Start - 1e-9 && t < p.End + 1e-9);
                panel.Children.Add(new TextBlock { Text = prefix + FormatLoudness(point?.Lufs) });
            }
        }

        if (Picture is { } picture)
        {
            panel.Children.Add(new Image { Source = picture, Width = 320, Margin = new Thickness(0, 6, 0, 0), Stretch = Stretch.Uniform });
        }

        _tip.Content = panel;
        _tip.HorizontalOffset = _pointer.X + 18;
        _tip.VerticalOffset = _pointer.Y + 18;
        _tip.IsOpen = true;
    }

    private void HideTip()
    {
        _tip.IsOpen = false;
        if (!double.IsNaN(HoverTime))
        {
            HoverTime = double.NaN;
            InvalidateVisual();
        }
    }

    private sealed record Drag(double StartX, double From, double To, bool Overview, bool Selecting);
}
