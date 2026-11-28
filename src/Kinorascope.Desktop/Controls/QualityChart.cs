using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

using Kinorascope.Desktop.Themes;

namespace Kinorascope.Desktop.Controls;

/// <summary>
/// Which series a chart point belongs to (fixed colour order — never cycled). The colour names the encoder: two CRF scales are two
/// curves, never one line.
/// </summary>
public enum ChartSeries
{
    /// <summary>Series 1 (blue): the x265 (or Quick Sync) CRF search.</summary>
    Search = 0,

    /// <summary>Series 2 (orange): the AV1 CRF search.</summary>
    SearchAv1 = 1,

    /// <summary>Series 3 (aqua): test segments.</summary>
    Tries = 2,
}

/// <summary>One point of a <see cref="QualityChart"/>.</summary>
/// <param name="X">X value (file size in GB, or encode time in hours).</param>
/// <param name="Y">Y value (VMAF).</param>
/// <param name="Label">Short direct label (e.g. <c>CRF 24</c>), shown next to the point.</param>
/// <param name="Series">Series (colour).</param>
/// <param name="Tooltip">Hover text with every value.</param>
/// <param name="Bubble">Relative bubble size 0–1 (third variable), or 0 for a plain marker.</param>
/// <param name="IsHighlighted">Whether the point is the suggestion (drawn larger with a dark ring).</param>
/// <param name="IsOtherSpeed">Whether the point is the same CRF at another speed (a hollow ring in its encoder's colour, not on the curve).</param>
public sealed record ChartPoint(double X, double Y, string Label, ChartSeries Series, string Tooltip, double Bubble = 0, bool IsHighlighted = false, bool IsOtherSpeed = false);

/// <summary>
/// A small scatter / bubble chart for the encode trade-offs: one X axis, one Y
/// axis (never two scales), an optional horizontal target line, at most three series in the reference palette's first three slots
/// (validated all-pairs for scatter forms — a fourth slot failed the normal-vision floor, so other speeds are hollow rings in their
/// encoder's colour), 2 px surface rings on the markers, selective direct labels, recessive grid, a legend and a hover tooltip per
/// point. Light theme only (as the app). The table next to it carries the same numbers.
/// </summary>
public sealed class QualityChart : FrameworkElement
{
    /// <summary>Identifies the <see cref="Palette"/> property — a resource reference to the theme's chart colours.</summary>
    public static readonly DependencyProperty PaletteProperty = DependencyProperty.Register(
        nameof(Palette), typeof(ChartPalette), typeof(QualityChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((QualityChart)d)._pens = null));

    /// <summary>The points.</summary>
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
        nameof(Points), typeof(IEnumerable), typeof(QualityChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnPointsChanged));

    /// <summary>The target line (Y), or NaN for none.</summary>
    public static readonly DependencyProperty TargetProperty = DependencyProperty.Register(
        nameof(Target), typeof(double), typeof(QualityChart), new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>A vertical limit line (X, e.g. the largest film size worth encoding), or NaN for none.</summary>
    public static readonly DependencyProperty XLimitProperty = DependencyProperty.Register(
        nameof(XLimit), typeof(double), typeof(QualityChart), new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The label of the vertical limit line.</summary>
    public static readonly DependencyProperty XLimitLabelProperty = DependencyProperty.Register(
        nameof(XLimitLabel), typeof(string), typeof(QualityChart), new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The X axis title.</summary>
    public static readonly DependencyProperty XTitleProperty = DependencyProperty.Register(
        nameof(XTitle), typeof(string), typeof(QualityChart), new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The Y axis title.</summary>
    public static readonly DependencyProperty YTitleProperty = DependencyProperty.Register(
        nameof(YTitle), typeof(string), typeof(QualityChart), new FrameworkPropertyMetadata("VMAF", FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The target line's label format (e.g. <c>target {0:0.#}</c>).</summary>
    public static readonly DependencyProperty TargetLabelProperty = DependencyProperty.Register(
        nameof(TargetLabel), typeof(string), typeof(QualityChart), new FrameworkPropertyMetadata("target {0:0.#}", FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Legend texts of the three series and of the other speeds, separated by <c>|</c>.</summary>
    public static readonly DependencyProperty LegendProperty = DependencyProperty.Register(
        nameof(Legend), typeof(string), typeof(QualityChart), new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Whether each search series is joined by a line (its encoder's rate–quality curve).</summary>
    public static readonly DependencyProperty ConnectSearchProperty = DependencyProperty.Register(
        nameof(ConnectSearch), typeof(bool), typeof(QualityChart), new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    // The theme's chart colours (dataviz reference palette — light and dark steps): slots 1–3 (all-pairs safe for a scatter), ink, grid.
    private static readonly ChartPalette NoPalette = new();
    private ChartPens? _pens;

    private static readonly Typeface Font = new("Segoe UI");
    private readonly List<(Point Center, double Radius, ChartPoint Point)> _hits = [];
    private readonly ToolTip _tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };
    private ChartPoint? _hovered;

    /// <summary>Initializes a new instance of the <see cref="QualityChart"/> class.</summary>
    public QualityChart()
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

    private Pen TargetPen => Pens.Target;

    private Pen HighlightPen => Pens.Highlight;


    /// <summary>Gets or sets the points (<see cref="ChartPoint"/> items).</summary>
    public IEnumerable? Points
    {
        get => (IEnumerable?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    /// <summary>Gets or sets the target line (NaN for none).</summary>
    public double Target
    {
        get => (double)GetValue(TargetProperty);
        set => SetValue(TargetProperty, value);
    }

    /// <summary>Gets or sets the vertical limit line (NaN for none).</summary>
    public double XLimit
    {
        get => (double)GetValue(XLimitProperty);
        set => SetValue(XLimitProperty, value);
    }

    /// <summary>Gets or sets the label of the vertical limit line.</summary>
    public string XLimitLabel
    {
        get => (string)GetValue(XLimitLabelProperty);
        set => SetValue(XLimitLabelProperty, value);
    }

    /// <summary>Gets or sets the X axis title.</summary>
    public string XTitle
    {
        get => (string)GetValue(XTitleProperty);
        set => SetValue(XTitleProperty, value);
    }

    /// <summary>Gets or sets the Y axis title.</summary>
    public string YTitle
    {
        get => (string)GetValue(YTitleProperty);
        set => SetValue(YTitleProperty, value);
    }

    /// <summary>Gets or sets the target label format.</summary>
    public string TargetLabel
    {
        get => (string)GetValue(TargetLabelProperty);
        set => SetValue(TargetLabelProperty, value);
    }

    /// <summary>Gets or sets the legend texts (series 1|2|3).</summary>
    public string Legend
    {
        get => (string)GetValue(LegendProperty);
        set => SetValue(LegendProperty, value);
    }

    /// <summary>Gets or sets a value indicating whether the search series is joined by a line.</summary>
    public bool ConnectSearch
    {
        get => (bool)GetValue(ConnectSearchProperty);
        set => SetValue(ConnectSearchProperty, value);
    }

    /// <summary>Returns rounded axis ticks covering a range ("nice numbers").</summary>
    /// <param name="min">Minimum.</param>
    /// <param name="max">Maximum.</param>
    /// <param name="count">Wanted number of intervals.</param>
    /// <returns>The ticks (first ≤ min, last ≥ max).</returns>
    internal static IReadOnlyList<double> NiceTicks(double min, double max, int count)
    {
        if (max <= min)
        {
            max = min + 1;
        }

        var raw = (max - min) / Math.Max(1, count);
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var step = new[] { 1, 2, 2.5, 5, 10 }.Select(f => f * magnitude).First(s => s >= raw);
        var start = Math.Floor(min / step) * step;
        var ticks = new List<double>();
        for (var value = start; value < max + (step * 0.999); value += step)
        {
            ticks.Add(Math.Round(value, 10));
        }

        return ticks;
    }

    /// <summary>Returns the number format that shows every tick of a scale distinctly (as many decimals as the step needs).</summary>
    /// <param name="ticks">The ticks.</param>
    /// <returns>A format such as <c>F0</c> or <c>F2</c>.</returns>
    internal static string TickFormat(IReadOnlyList<double> ticks)
    {
        var step = ticks.Count > 1 ? Math.Abs(ticks[1] - ticks[0]) : 1;
        var decimals = 0;
        while (decimals < 4 && Math.Abs((step * Math.Pow(10, decimals)) - Math.Round(step * Math.Pow(10, decimals))) > 1e-6)
        {
            decimals++;
        }

        return "F" + decimals.ToString(CultureInfo.InvariantCulture);
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 520 : availableSize.Width, double.IsInfinity(availableSize.Height) ? 260 : availableSize.Height);

    /// <inheritdoc />
    protected override void OnRender(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);
        _hits.Clear();
        var points = Points?.OfType<ChartPoint>().Where(p => double.IsFinite(p.X) && double.IsFinite(p.Y)).ToList() ?? [];
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        drawingContext.DrawRectangle(Surface, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (points.Count == 0 || ActualWidth < 120 || ActualHeight < 100)
        {
            return;
        }

        var legend = Legend.Split('|');
        var shownSeries = points.Select(p => p.Series).Distinct().OrderBy(s => s).ToList();
        var otherSpeeds = points.Any(p => p.IsOtherSpeed);
        var legendHeight = shownSeries.Count + (otherSpeeds ? 1 : 0) >= 2 ? 22 : 0;
        var plot = new Rect(52, 12 + legendHeight, Math.Max(10, ActualWidth - 52 - 16), Math.Max(10, ActualHeight - 12 - legendHeight - 44));

        // Ranges with a little room; the target line is always inside.
        var minY = points.Min(p => p.Y);
        var maxY = points.Max(p => p.Y);
        if (!double.IsNaN(Target))
        {
            minY = Math.Min(minY, Target);
            maxY = Math.Max(maxY, Target);
        }

        var yTicks = NiceTicks(Math.Floor(minY - 0.5), Math.Ceiling(maxY + 0.5), 5);
        var minX = points.Min(p => p.X);
        var maxX = points.Max(p => p.X);
        if (double.IsFinite(XLimit))
        {
            minX = Math.Min(minX, XLimit);
            maxX = Math.Max(maxX, XLimit);
        }

        var padX = maxX > minX ? (maxX - minX) * 0.15 : Math.Max(Math.Abs(maxX) * 0.1, 0.01);
        var xTicks = NiceTicks(Math.Max(0, minX - padX), maxX + padX, 5);
        double X(double value) => plot.Left + ((value - xTicks[0]) / (xTicks[^1] - xTicks[0]) * plot.Width);
        double Y(double value) => plot.Bottom - ((value - yTicks[0]) / (yTicks[^1] - yTicks[0]) * plot.Height);

        // Recessive grid and axes.
        foreach (var tick in yTicks)
        {
            var y = Y(tick);
            drawingContext.DrawLine(GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            DrawText(drawingContext, tick.ToString(TickFormat(yTicks), CultureInfo.CurrentCulture), new Point(plot.Left - 6, y), TextSecondary, 11, dpi, HorizontalAlignment.Right, VerticalAlignment.Center);
        }

        foreach (var tick in xTicks)
        {
            var x = X(tick);
            drawingContext.DrawLine(GridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            DrawText(drawingContext, tick.ToString(TickFormat(xTicks), CultureInfo.CurrentCulture), new Point(x, plot.Bottom + 4), TextSecondary, 11, dpi, HorizontalAlignment.Center, VerticalAlignment.Top);
        }

        drawingContext.DrawLine(AxisPen, new Point(plot.Left, plot.Bottom), new Point(plot.Right, plot.Bottom));
        DrawText(drawingContext, XTitle, new Point(plot.Left + (plot.Width / 2), plot.Bottom + 22), TextSecondary, 11.5, dpi, HorizontalAlignment.Center, VerticalAlignment.Top);
        drawingContext.PushTransform(new RotateTransform(-90, 12, plot.Top + (plot.Height / 2)));
        DrawText(drawingContext, YTitle, new Point(12, plot.Top + (plot.Height / 2)), TextSecondary, 11.5, dpi, HorizontalAlignment.Center, VerticalAlignment.Center);
        drawingContext.Pop();

        // Target line with its label.
        if (!double.IsNaN(Target))
        {
            var y = Y(Target);
            drawingContext.DrawLine(TargetPen, new Point(plot.Left, y), new Point(plot.Right, y));
            DrawText(drawingContext, string.Format(CultureInfo.CurrentCulture, TargetLabel, Target), new Point(plot.Right - 2, y - 2), TextSecondary, 11, dpi, HorizontalAlignment.Right, VerticalAlignment.Bottom);
        }

        // The vertical limit (e.g. the largest film worth encoding) with its label on the side that is allowed.
        if (double.IsFinite(XLimit))
        {
            var x = X(XLimit);
            drawingContext.DrawLine(TargetPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            DrawText(drawingContext, XLimitLabel, new Point(x - 4, plot.Top + 2), TextSecondary, 11, dpi, HorizontalAlignment.Right, VerticalAlignment.Top);
        }

        // Each encoder's rate–quality curve (2 px, its own CRF scale — never joined across encoders), then the markers on top.
        if (ConnectSearch)
        {
            foreach (var series in new[] { ChartSeries.Search, ChartSeries.SearchAv1 })
            {
                var curve = points.Where(p => p.Series == series && !p.IsOtherSpeed).OrderBy(p => p.X).ToList();
                var pen = new Pen(Theme.SeriesBrush((int)series), 2) { LineJoin = PenLineJoin.Round };
                for (var i = 1; i < curve.Count; i++)
                {
                    drawingContext.DrawLine(pen, new Point(X(curve[i - 1].X), Y(curve[i - 1].Y)), new Point(X(curve[i].X), Y(curve[i].Y)));
                }
            }
        }

        foreach (var point in points.OrderBy(p => p.IsHighlighted))
        {
            var center = new Point(X(point.X), Y(point.Y));
            var radius = 4.5 + (Math.Clamp(point.Bubble, 0, 1) * 14) + (point.IsHighlighted ? 1.5 : 0);
            var brush = Theme.SeriesBrush((int)point.Series);
            if (point.IsOtherSpeed)
            {
                // Another speed of the same encoder: a hollow ring in its colour.
                drawingContext.DrawEllipse(Surface, new Pen(brush, 2.5), center, radius, radius);
            }
            else
            {
                drawingContext.DrawEllipse(point.Bubble > 0 ? WithOpacity(brush, 0.75) : brush, point.IsHighlighted ? HighlightPen : RingPen, center, radius, radius);
            }

            _hits.Add((center, Math.Max(radius, 8), point));
        }

        // Direct labels (short, in text colour), skipped where they would collide with another label or a marker.
        var placed = _hits.Select(h => new Rect(h.Center.X - h.Radius, h.Center.Y - h.Radius, h.Radius * 2, h.Radius * 2)).ToList();
        foreach (var hit in _hits.OrderByDescending(h => h.Point.IsHighlighted))
        {
            var text = Text(hit.Point.Label, hit.Point.IsHighlighted ? TextPrimary : TextSecondary, 11, dpi, hit.Point.IsHighlighted);
            var own = new Rect(hit.Center.X - hit.Radius, hit.Center.Y - hit.Radius, hit.Radius * 2, hit.Radius * 2);
            Rect? chosen = null;
            foreach (var candidate in new[]
                     {
                         new Rect(hit.Center.X + hit.Radius + 3, hit.Center.Y - text.Height - 1, text.Width, text.Height),
                         new Rect(hit.Center.X + hit.Radius + 3, hit.Center.Y + 1, text.Width, text.Height),
                         new Rect(hit.Center.X - hit.Radius - 3 - text.Width, hit.Center.Y - text.Height - 1, text.Width, text.Height),
                         new Rect(hit.Center.X - hit.Radius - 3 - text.Width, hit.Center.Y + 1, text.Width, text.Height),
                     })
            {
                if (candidate.Left >= plot.Left && candidate.Right <= plot.Right && candidate.Top >= plot.Top - 4 &&
                    !placed.Any(other => other != own && other.IntersectsWith(candidate)))
                {
                    chosen = candidate;
                    break;
                }
            }

            if (chosen is not { } box)
            {
                continue;
            }

            placed.Add(box);
            drawingContext.DrawText(text, box.TopLeft);
        }

        // Legend (≥ 2 entries): swatch + text in text colour; the other speeds as a hollow ring.
        if (legendHeight > 0)
        {
            var x = plot.Left;
            foreach (var series in shownSeries)
            {
                var label = (int)series < legend.Length ? legend[(int)series] : series.ToString();
                drawingContext.DrawEllipse(Theme.SeriesBrush((int)series), null, new Point(x + 5, 10), 5, 5);
                var text = Text(label, TextPrimary, 11.5, dpi);
                drawingContext.DrawText(text, new Point(x + 14, 10 - (text.Height / 2)));
                x += 14 + text.Width + 18;
            }

            if (otherSpeeds)
            {
                drawingContext.DrawEllipse(Surface, new Pen(TextSecondary, 2), new Point(x + 5, 10), 4.5, 4.5);
                var text = Text(legend.Length > 3 ? legend[3] : string.Empty, TextPrimary, 11.5, dpi);
                drawingContext.DrawText(text, new Point(x + 14, 10 - (text.Height / 2)));
            }
        }
    }

    /// <inheritdoc />
    protected override void OnMouseMove(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseMove(e);
        var position = e.GetPosition(this);
        var hit = _hits.Where(h => (h.Center - position).Length <= h.Radius + 4).OrderBy(h => (h.Center - position).Length).Select(h => h.Point).FirstOrDefault();
        if (hit == _hovered)
        {
            return;
        }

        _hovered = hit;
        _tip.IsOpen = false;
        if (hit is not null)
        {
            _tip.Content = hit.Tooltip;
            _tip.PlacementTarget = this;
            _tip.IsOpen = true;
        }
    }

    /// <inheritdoc />
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hovered = null;
        _tip.IsOpen = false;
    }

    private static void OnPointsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var chart = (QualityChart)d;
        if (e.OldValue is INotifyCollectionChanged old)
        {
            old.CollectionChanged -= chart.OnCollectionChanged;
        }

        if (e.NewValue is INotifyCollectionChanged changed)
        {
            changed.CollectionChanged += chart.OnCollectionChanged;
        }
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    private static FormattedText Text(string text, Brush brush, double size, double dpi, bool bold = false) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, bold ? new Typeface(Font.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal) : Font, size, brush, dpi);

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

    private static Brush WithOpacity(Brush brush, double opacity)
    {
        var clone = brush.Clone();
        clone.Opacity = opacity;
        clone.Freeze();
        return clone;
    }


}
