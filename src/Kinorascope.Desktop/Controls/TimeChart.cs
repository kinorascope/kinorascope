using System.Collections;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

using Kinorascope.Desktop.Themes;

namespace Kinorascope.Desktop.Controls;

/// <summary>One value of a <see cref="TimeSeries"/>.</summary>
/// <param name="At">When (local time).</param>
/// <param name="Value">The value in the chart's unit.</param>
/// <param name="Detail">More about the value for the tooltip (e.g. <c>1,767 items</c>), or <see langword="null"/>.</param>
public sealed record TimePoint(DateTime At, double Value, string? Detail = null);

/// <summary>One line of a <see cref="TimeChart"/>.</summary>
/// <param name="Name">Its name (legend, direct label, tooltip).</param>
/// <param name="Slot">Its categorical colour slot (0-based, fixed per entity — never by rank).</param>
/// <param name="Points">Its values, oldest first.</param>
public sealed record TimeSeries(string Name, int Slot, IReadOnlyList<TimePoint> Points);

/// <summary>
/// A line chart over dates: one Y axis that always holds
/// zero, 2 px lines with markers at every record (2 px surface ring), the reference palette's categorical slots in fixed order,
/// a legend for two or more lines and the last value as a direct label at each line's end (up to four lines), a recessive grid,
/// and a vertical crosshair on hover whose tooltip lists every line at that record. Light theme only (as the app); the tables
/// next to it carry the same numbers.
/// </summary>
public sealed class TimeChart : FrameworkElement
{
    /// <summary>Identifies the <see cref="Palette"/> property — a resource reference to the theme's chart colours.</summary>
    public static readonly DependencyProperty PaletteProperty = DependencyProperty.Register(
        nameof(Palette), typeof(ChartPalette), typeof(TimeChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((TimeChart)d)._pens = null));

    /// <summary>The lines (<see cref="TimeSeries"/> items).</summary>
    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(
        nameof(Series), typeof(IEnumerable), typeof(TimeChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The Y axis title (with the unit).</summary>
    public static readonly DependencyProperty YTitleProperty = DependencyProperty.Register(
        nameof(YTitle), typeof(string), typeof(TimeChart), new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The number format of a value with its unit (e.g. <c>{0:0.00} TB</c>).</summary>
    public static readonly DependencyProperty ValueFormatProperty = DependencyProperty.Register(
        nameof(ValueFormat), typeof(string), typeof(TimeChart), new FrameworkPropertyMetadata("{0:0.##}", FrameworkPropertyMetadataOptions.AffectsRender));

    // The theme's chart colours (dataviz reference palette — light and dark steps): slots 1–8 in their fixed order, ink, grid.
    private static readonly ChartPalette NoPalette = new();
    private ChartPens? _pens;

    private static readonly Typeface Font = new("Segoe UI");

    /// <summary>Two records of different lines this close belong to the same scan (one sync scans the libraries one after another).</summary>
    private static readonly TimeSpan SameRecord = TimeSpan.FromMinutes(30);

    private readonly ToolTip _tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };
    private readonly List<(double X, DateTime At)> _columns = [];
    private Rect _plot;
    private double? _crosshairX;

    /// <summary>Initializes a new instance of the <see cref="TimeChart"/> class.</summary>
    public TimeChart()
    {
        ToolTip = _tip;
        ToolTipService.SetInitialShowDelay(this, 0);
        ToolTipService.SetIsEnabled(this, false);
        SnapsToDevicePixels = true;
        SetResourceReference(PaletteProperty, ThemeKeys.ChartPalette);
    }

    /// <summary>Gets or sets the chart colours (set to the theme's <see cref="ThemeKeys.ChartPalette"/>; a new theme draws again).</summary>
    public ChartPalette? Palette
    {
        get => (ChartPalette?)GetValue(PaletteProperty);
        set => SetValue(PaletteProperty, value);
    }

    private ChartPalette Theme => Palette ?? NoPalette;

    private ChartPens Pens => _pens ??= new ChartPens(Theme);

    private Brush Surface => Theme.Surface;

    private Brush TextPrimary => Theme.TextPrimary;

    private Brush TextSecondary => Theme.TextSecondary;

    private Pen GridPen => Pens.Grid;

    private Pen AxisPen => Pens.Axis;

    private Pen RingPen => Pens.Ring;

    private Pen ZeroPen => Pens.Zero;

    private Pen CrosshairPen => Pens.Crosshair;


    /// <summary>Gets or sets the lines.</summary>
    public IEnumerable? Series
    {
        get => (IEnumerable?)GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    /// <summary>Gets or sets the Y axis title.</summary>
    public string YTitle
    {
        get => (string)GetValue(YTitleProperty);
        set => SetValue(YTitleProperty, value);
    }

    /// <summary>Gets or sets the value format (e.g. <c>{0:0.00} TB</c>).</summary>
    public string ValueFormat
    {
        get => (string)GetValue(ValueFormatProperty);
        set => SetValue(ValueFormatProperty, value);
    }

    /// <summary>Returns the date ticks of a time range: whole days (or weeks, months) at local midnight, or hours for a short range.</summary>
    /// <param name="from">Start (local).</param>
    /// <param name="to">End (local).</param>
    /// <returns>The ticks inside the range and the step.</returns>
    internal static (IReadOnlyList<DateTime> Ticks, TimeSpan Step) DateTicks(DateTime from, DateTime to)
    {
        var range = to - from;
        TimeSpan[] steps =
        [
            TimeSpan.FromHours(1), TimeSpan.FromHours(3), TimeSpan.FromHours(6), TimeSpan.FromHours(12), TimeSpan.FromDays(1), TimeSpan.FromDays(2),
            TimeSpan.FromDays(7), TimeSpan.FromDays(14), TimeSpan.FromDays(30), TimeSpan.FromDays(61), TimeSpan.FromDays(91), TimeSpan.FromDays(182),
            TimeSpan.FromDays(365),
        ];
        var step = steps.FirstOrDefault(candidate => range / candidate <= 8, steps[^1]);
        var first = step >= TimeSpan.FromDays(1) ? from.Date : from.Date.AddHours(Math.Floor(from.TimeOfDay.TotalHours / step.TotalHours) * step.TotalHours);
        var ticks = new List<DateTime>();
        for (var tick = first; tick <= to; tick = step >= TimeSpan.FromDays(28) ? tick.AddMonths((int)Math.Round(step.TotalDays / 30.4)) : tick + step)
        {
            if (tick >= from)
            {
                ticks.Add(tick);
            }
        }

        return (ticks, step);
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 640 : availableSize.Width, double.IsInfinity(availableSize.Height) ? 280 : availableSize.Height);

    /// <inheritdoc />
    protected override void OnRender(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);
        _columns.Clear();
        var series = Series?.OfType<TimeSeries>().Where(s => s.Points.Count > 0).ToList() ?? [];
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        drawingContext.DrawRectangle(Surface, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (series.Count == 0 || ActualWidth < 160 || ActualHeight < 120)
        {
            return;
        }

        var legendHeight = series.Count >= 2 ? 24 : 0;
        var labelled = series.Count <= 4;
        var labelWidth = labelled ? series.Max(s => Text(Label(s), TextSecondary, 11, dpi).Width) + 10 : 0;
        _plot = new Rect(60, 10 + legendHeight, Math.Max(20, ActualWidth - 60 - 12 - labelWidth), Math.Max(20, ActualHeight - 10 - legendHeight - 30));
        var plot = _plot;

        // Ranges: zero always on the axis; one record in time gets a day on each side.
        var values = series.SelectMany(s => s.Points).Select(p => p.Value).ToList();
        var yTicks = QualityChart.NiceTicks(Math.Min(0, values.Min()), Math.Max(0, values.Max()) * 1.05, 5);
        var from = series.Min(s => s.Points.Min(p => p.At));
        var to = series.Max(s => s.Points.Max(p => p.At));
        if (to - from < TimeSpan.FromHours(2))
        {
            from = from.AddDays(-1);
            to = to.AddDays(1);
        }
        else
        {
            var pad = (to - from) * 0.04;
            from -= pad;
            to += pad;
        }

        double X(DateTime at) => plot.Left + ((at - from) / (to - from) * plot.Width);
        double Y(double value) => plot.Bottom - ((value - yTicks[0]) / (yTicks[^1] - yTicks[0]) * plot.Height);

        // Recessive grid, axis labels, the zero line a little darker.
        var format = QualityChart.TickFormat(yTicks);
        foreach (var tick in yTicks)
        {
            var y = Y(tick);
            drawingContext.DrawLine(Math.Abs(tick) < 1e-9 ? ZeroPen : GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            DrawText(drawingContext, tick.ToString(format, CultureInfo.CurrentCulture), new Point(plot.Left - 6, y), TextSecondary, 11, dpi, HorizontalAlignment.Right, VerticalAlignment.Center);
        }

        var (dateTicks, step) = DateTicks(from, to);
        foreach (var tick in dateTicks)
        {
            var x = X(tick);
            drawingContext.DrawLine(GridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            var label = step < TimeSpan.FromDays(1) ? tick.ToString("g", CultureInfo.CurrentCulture) : tick.ToString("d", CultureInfo.CurrentCulture);
            DrawText(drawingContext, label, new Point(x, plot.Bottom + 5), TextSecondary, 11, dpi, HorizontalAlignment.Center, VerticalAlignment.Top);
        }

        drawingContext.DrawLine(AxisPen, new Point(plot.Left, plot.Bottom), new Point(plot.Right, plot.Bottom));
        drawingContext.PushTransform(new RotateTransform(-90, 12, plot.Top + (plot.Height / 2)));
        DrawText(drawingContext, YTitle, new Point(12, plot.Top + (plot.Height / 2)), TextSecondary, 11.5, dpi, HorizontalAlignment.Center, VerticalAlignment.Center);
        drawingContext.Pop();

        // Crosshair under the lines.
        if (_crosshairX is { } crossX)
        {
            drawingContext.DrawLine(CrosshairPen, new Point(crossX, plot.Top), new Point(crossX, plot.Bottom));
        }

        // Lines (2 px), then markers with a surface ring on top.
        foreach (var line in series)
        {
            var brush = Theme.SeriesBrush(line.Slot);
            var pen = new Pen(brush, 2) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            var points = line.Points.OrderBy(p => p.At).ToList();
            for (var i = 1; i < points.Count; i++)
            {
                drawingContext.DrawLine(pen, new Point(X(points[i - 1].At), Y(points[i - 1].Value)), new Point(X(points[i].At), Y(points[i].Value)));
            }

            foreach (var point in points)
            {
                drawingContext.DrawEllipse(brush, RingPen, new Point(X(point.At), Y(point.Value)), 4, 4);
                _columns.Add((X(point.At), point.At));
            }
        }

        // Direct labels: the last value at each line's end, nudged apart vertically.
        if (labelled)
        {
            var placed = new List<Rect>();
            foreach (var line in series.OrderBy(s => Y(s.Points.MaxBy(p => p.At)!.Value)))
            {
                var last = line.Points.MaxBy(p => p.At)!;
                var text = Text(Label(line), TextSecondary, 11, dpi);
                var box = new Rect(X(last.At) + 8, Y(last.Value) - (text.Height / 2), text.Width, text.Height);
                while (placed.Any(other => other.IntersectsWith(box)))
                {
                    box.Y += 2;
                }

                placed.Add(box);
                drawingContext.DrawText(text, box.TopLeft);
            }
        }

        // Legend (two or more lines): swatch + name in text colour.
        if (legendHeight > 0)
        {
            var x = plot.Left;
            foreach (var line in series.OrderBy(s => s.Slot))
            {
                drawingContext.DrawRoundedRectangle(Theme.SeriesBrush(line.Slot), null, new Rect(x, 6, 14, 3), 1.5, 1.5);
                var text = Text(line.Name, TextPrimary, 11.5, dpi);
                drawingContext.DrawText(text, new Point(x + 19, 7.5 - (text.Height / 2)));
                x += 19 + text.Width + 18;
            }
        }

        string Label(TimeSeries line) => line.Name + " " + string.Format(CultureInfo.CurrentCulture, ValueFormat, line.Points.MaxBy(p => p.At)!.Value);
    }

    /// <inheritdoc />
    protected override void OnMouseMove(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseMove(e);
        var position = e.GetPosition(this);
        if (_columns.Count == 0 || !_plot.Contains(position) && Math.Abs(position.X - _plot.Right) > 12)
        {
            Hide();
            return;
        }

        var nearest = _columns.MinBy(column => Math.Abs(column.X - position.X));
        if (_crosshairX == nearest.X && _tip.IsOpen)
        {
            return;
        }

        _crosshairX = nearest.X;
        _tip.Content = Describe(nearest.At);
        _tip.PlacementTarget = this;
        _tip.IsOpen = true;
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        Hide();
    }

    private void Hide()
    {
        _tip.IsOpen = false;
        if (_crosshairX is not null)
        {
            _crosshairX = null;
            InvalidateVisual();
        }
    }

    /// <summary>Lists every line's value at a record (the line's record nearest to it, within the same scan).</summary>
    private string Describe(DateTime at)
    {
        var text = new StringBuilder(at.ToString("g", CultureInfo.CurrentCulture));
        foreach (var line in (Series?.OfType<TimeSeries>() ?? []).OrderBy(s => s.Slot))
        {
            var point = line.Points.MinBy(p => Math.Abs((p.At - at).Ticks));
            if (point is not null && (point.At - at).Duration() <= SameRecord)
            {
                text.AppendLine().Append(line.Name).Append(": ").Append(string.Format(CultureInfo.CurrentCulture, ValueFormat, point.Value));
                if (point.Detail is { } detail)
                {
                    text.Append(" · ").Append(detail);
                }
            }
        }

        return text.ToString();
    }

    private static FormattedText Text(string text, Brush brush, double size, double dpi) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, size, brush, dpi);

    private static void DrawText(DrawingContext context, string text, Point anchor, Brush brush, double size, double dpi, HorizontalAlignment horizontal, VerticalAlignment vertical)
    {
        var formatted = Text(text, brush, size, dpi);
        var x = horizontal switch
        {
            HorizontalAlignment.Right => anchor.X - formatted.Width,
            HorizontalAlignment.Center => anchor.X - (formatted.Width / 2),
            _ => anchor.X,
        };
        var y = vertical switch
        {
            VerticalAlignment.Bottom => anchor.Y - formatted.Height,
            VerticalAlignment.Center => anchor.Y - (formatted.Height / 2),
            _ => anchor.Y,
        };
        context.DrawText(formatted, new Point(x, y));
    }


}
