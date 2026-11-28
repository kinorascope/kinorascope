using System.Windows.Media;

namespace Kinorascope.Desktop.Themes;

/// <summary>The pens a chart draws with, made once from a <see cref="ChartPalette"/> (a new palette, new pens).</summary>
/// <param name="palette">The palette.</param>
public sealed class ChartPens(ChartPalette palette)
{
    /// <summary>Gets the hairline grid.</summary>
    public Pen Grid { get; } = ChartPalette.Pen(palette.Grid, 1);

    /// <summary>Gets the axis line.</summary>
    public Pen Axis { get; } = ChartPalette.Pen(palette.Axis, 1);

    /// <summary>Gets the zero line.</summary>
    public Pen Zero { get; } = ChartPalette.Pen(palette.Zero, 1);

    /// <summary>Gets the crosshair (dashed).</summary>
    public Pen Crosshair { get; } = ChartPalette.Pen(palette.Crosshair, 1, [3, 3]);

    /// <summary>Gets the target and limit lines (dashed).</summary>
    public Pen Target { get; } = ChartPalette.Pen(palette.Crosshair, 1.5, [4, 3]);

    /// <summary>Gets the surface ring around a marker.</summary>
    public Pen Ring { get; } = ChartPalette.Pen(palette.Surface, 2);

    /// <summary>Gets the ring of the highlighted marker.</summary>
    public Pen Highlight { get; } = ChartPalette.Pen(palette.TextPrimary, 2);
}
