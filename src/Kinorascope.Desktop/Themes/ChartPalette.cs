using System.Collections.ObjectModel;
using System.Windows.Media;

namespace Kinorascope.Desktop.Themes;

/// <summary>
/// The colours of the charts drawn in code (<c>TimeChart</c>, <c>QualityChart</c>, <c>PartsBar</c>) — one object per theme in the palette
/// (<see cref="ThemeKeys.ChartPalette"/>). A chart holds a resource reference to it, so a new theme replaces the object and the chart
/// draws again. The values are the dataviz reference palette's light and dark steps.
/// </summary>
public sealed class ChartPalette
{
    /// <summary>Gets or sets the chart's surface.</summary>
    public Brush Surface { get; set; } = Brushes.Transparent;

    /// <summary>Gets or sets the primary ink (values, the hovered point's text).</summary>
    public Brush TextPrimary { get; set; } = Brushes.Transparent;

    /// <summary>Gets or sets the secondary ink (labels, ticks).</summary>
    public Brush TextSecondary { get; set; } = Brushes.Transparent;

    /// <summary>Gets or sets the hairline grid.</summary>
    public Brush Grid { get; set; } = Brushes.Transparent;

    /// <summary>Gets or sets the axis line.</summary>
    public Brush Axis { get; set; } = Brushes.Transparent;

    /// <summary>Gets or sets the zero line.</summary>
    public Brush Zero { get; set; } = Brushes.Transparent;

    /// <summary>Gets or sets the crosshair and the target line.</summary>
    public Brush Crosshair { get; set; } = Brushes.Transparent;

    /// <summary>Gets or sets the empty track of a bar.</summary>
    public Brush Track { get; set; } = Brushes.Transparent;

    /// <summary>Gets the categorical slots in their fixed order (never cycled past the eighth).</summary>
    public Collection<Brush> Series { get; } = [];

    /// <summary>The brush of a categorical slot.</summary>
    /// <param name="slot">The slot, from 0.</param>
    /// <returns>Its brush (the slots repeat only when a caller asks past the eighth).</returns>
    public Brush SeriesBrush(int slot) => Series.Count == 0 ? TextSecondary : Series[((slot % Series.Count) + Series.Count) % Series.Count];

    /// <summary>A pen of one of the palette's brushes.</summary>
    /// <param name="brush">The brush.</param>
    /// <param name="thickness">The thickness.</param>
    /// <param name="dashes">Dashes, if any.</param>
    /// <returns>A frozen pen.</returns>
    public static Pen Pen(Brush brush, double thickness, double[]? dashes = null)
    {
        var pen = new Pen(brush, thickness);
        if (dashes is not null)
        {
            pen.DashStyle = new DashStyle(dashes, 0);
        }

        if (pen.CanFreeze)
        {
            pen.Freeze();
        }

        return pen;
    }
}
