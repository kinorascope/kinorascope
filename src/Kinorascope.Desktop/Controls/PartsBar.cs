using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Kinorascope.Application.Transcoding;
using Kinorascope.Desktop.Resources;

using Kinorascope.Desktop.Themes;

namespace Kinorascope.Desktop.Controls;

/// <summary>
/// The film's progress bar divided into its parts: one
/// segment per part, as wide as the part is long, with a 2 px gap between segments — a finished part filled, a running part filled
/// as far as it is (the rest tinted, so the parts running at once stand out), a waiting part empty. Hovering a segment names the
/// part and its frames. Light theme only (as the app); the numbers are in the text beside it.
/// </summary>
public sealed class PartsBar : FrameworkElement
{
    /// <summary>Identifies the <see cref="Palette"/> property — a resource reference to the theme's chart colours.</summary>
    public static readonly DependencyProperty PaletteProperty = DependencyProperty.Register(
        nameof(Palette), typeof(ChartPalette), typeof(PartsBar), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The parts (<see cref="PartProgress"/> items, in part order).</summary>
    public static readonly DependencyProperty PartsProperty = DependencyProperty.Register(
        nameof(Parts), typeof(IEnumerable), typeof(PartsBar), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double Gap = 2;
    private const double Radius = 2;

    // The app's accent (WPF-UI) for the filled share, the theme's chart track for the empty one.
    private static readonly ChartPalette NoPalette = new();

    private readonly ToolTip _tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };
    private readonly List<(Rect Box, PartProgress Part)> _segments = [];
    private int _count;

    /// <summary>Initializes a new instance of the <see cref="PartsBar"/> class.</summary>
    public PartsBar()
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

    private Brush Track => (Palette ?? NoPalette).Track;

    private Brush Fallback => (Palette ?? NoPalette).SeriesBrush(0);

    /// <summary>Gets or sets the parts.</summary>
    public IEnumerable? Parts
    {
        get => (IEnumerable?)GetValue(PartsProperty);
        set => SetValue(PartsProperty, value);
    }

    /// <summary>Lays the parts out side by side: widths in proportion to their frames, a gap between two parts.</summary>
    /// <param name="parts">The parts.</param>
    /// <param name="width">The bar's width.</param>
    /// <returns>Each part's left edge and width.</returns>
    internal static IReadOnlyList<(double Left, double Width)> Layout(IReadOnlyList<PartProgress> parts, double width)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var frames = parts.Sum(part => Math.Max(1, part.Frames));
        var room = Math.Max(0, width - (Gap * Math.Max(0, parts.Count - 1)));
        var boxes = new List<(double Left, double Width)>(parts.Count);
        var left = 0.0;
        foreach (var part in parts)
        {
            var each = frames > 0 ? room * Math.Max(1, part.Frames) / frames : 0;
            boxes.Add((left, each));
            left += each + Gap;
        }

        return boxes;
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width, double.IsInfinity(availableSize.Height) ? 10 : Math.Min(10, availableSize.Height));

    /// <inheritdoc />
    protected override void OnRender(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);
        _segments.Clear();
        var parts = Parts?.OfType<PartProgress>().ToList() ?? [];
        _count = parts.Count;
        if (parts.Count == 0 || ActualWidth <= 0)
        {
            return;
        }

        var accent = TryFindResource("AccentFillColorDefaultBrush") as Brush ?? Fallback;
        var tint = accent.Clone();
        tint.Opacity = 0.3;
        tint.Freeze();
        var height = ActualHeight;
        var boxes = Layout(parts, ActualWidth);
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            var box = new Rect(boxes[i].Left, 0, Math.Max(1, boxes[i].Width), height);
            _segments.Add((box, part));
            switch (part.State)
            {
                case PartRunState.Finished:
                    drawingContext.DrawRoundedRectangle(accent, null, box, Radius, Radius);
                    break;
                case PartRunState.Running:
                    drawingContext.DrawRoundedRectangle(tint, null, box, Radius, Radius);
                    if (part.Share > 0)
                    {
                        drawingContext.DrawRoundedRectangle(accent, null, new Rect(box.X, 0, Math.Max(1, box.Width * part.Share), height), Radius, Radius);
                    }

                    break;
                default:
                    drawingContext.DrawRoundedRectangle(Track, null, box, Radius, Radius);
                    break;
            }
        }
    }

    /// <inheritdoc />
    protected override void OnMouseMove(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseMove(e);
        var x = e.GetPosition(this).X;
        var hit = _segments.FirstOrDefault(segment => x >= segment.Box.Left - (Gap / 2) && x <= segment.Box.Right + (Gap / 2));
        if (hit.Part is not { } part)
        {
            ToolTipService.SetIsEnabled(this, false);
            _tip.IsOpen = false;
            return;
        }

        _tip.Content = part.State switch
        {
            PartRunState.Finished => string.Format(CultureInfo.CurrentCulture, Strings.Monitor_SegmentDone, part.Number, _count, part.Frames),
            PartRunState.Running => string.Format(CultureInfo.CurrentCulture, Strings.Monitor_SegmentRunning, part.Number, _count, 100 * part.Share, part.FramesDone, part.Frames),
            _ => string.Format(CultureInfo.CurrentCulture, Strings.Monitor_SegmentWaiting, part.Number, _count, part.Frames),
        };
        ToolTipService.SetIsEnabled(this, true);
        _tip.IsOpen = true;
    }

    /// <inheritdoc />
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _tip.IsOpen = false;
        ToolTipService.SetIsEnabled(this, false);
    }

}
