using System.Windows;
using System.Windows.Controls;

namespace Kinorascope.Desktop.Controls;

/// <summary>
/// The dashboard's card grid: twelve columns; each card takes <see cref="SpanProperty"/> of them and the cards flow left to
/// right, a card that does not fit starting the next row; the cards of a row are as tall as its tallest card. A gap separates the
/// cards. At a narrow width (under <see cref="NarrowWidth"/>) a card takes at least half the row.
/// </summary>
public sealed class DashboardPanel : Panel
{
    /// <summary>The number of columns.</summary>
    public const int Columns = 12;

    /// <summary>Below this width a card takes at least half a row.</summary>
    public const double NarrowWidth = 900;

    /// <summary>Identifies the attached <c>Span</c> property (columns of a card, 1–12).</summary>
    public static readonly DependencyProperty SpanProperty = DependencyProperty.RegisterAttached(
        "Span", typeof(int), typeof(DashboardPanel), new FrameworkPropertyMetadata(4, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    /// <summary>Identifies the <see cref="Gap"/> property.</summary>
    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
        nameof(Gap), typeof(double), typeof(DashboardPanel), new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>Gets or sets the space between the cards.</summary>
    public double Gap
    {
        get => (double)GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    /// <summary>Gets a card's span.</summary>
    /// <param name="element">The card.</param>
    /// <returns>The columns.</returns>
    public static int GetSpan(DependencyObject element) => (int)(element ?? throw new ArgumentNullException(nameof(element))).GetValue(SpanProperty);

    /// <summary>Sets a card's span.</summary>
    /// <param name="element">The card.</param>
    /// <param name="value">The columns.</param>
    public static void SetSpan(DependencyObject element, int value) => (element ?? throw new ArgumentNullException(nameof(element))).SetValue(SpanProperty, value);

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 1200 : availableSize.Width;
        var height = 0.0;
        foreach (var row in Rows(width))
        {
            var rowHeight = 0.0;
            foreach (var (child, _, childWidth) in row)
            {
                child.Measure(new Size(childWidth, double.PositiveInfinity));
                rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            }

            height += rowHeight + Gap;
        }

        return new Size(width, Math.Max(0, height - Gap));
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        var y = 0.0;
        foreach (var row in Rows(finalSize.Width))
        {
            var rowHeight = row.Max(cell => cell.Child.DesiredSize.Height);
            foreach (var (child, x, childWidth) in row)
            {
                child.Arrange(new Rect(x, y, childWidth, rowHeight));
            }

            y += rowHeight + Gap;
        }

        return finalSize;
    }

    private List<List<(UIElement Child, double X, double Width)>> Rows(double width)
    {
        var column = (width - (Gap * (Columns - 1))) / Columns;
        var rows = new List<List<(UIElement, double, double)>>();
        var current = new List<(UIElement, double, double)>();
        var used = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                continue;
            }

            var span = Math.Clamp(GetSpan(child), 1, Columns);
            if (width < NarrowWidth)
            {
                span = Math.Max(span, Columns / 2);
            }

            if (used + span > Columns && current.Count > 0)
            {
                rows.Add(current);
                current = [];
                used = 0;
            }

            var x = used * (column + Gap);
            current.Add((child, x, Math.Max(0, (span * column) + ((span - 1) * Gap))));
            used += span;
        }

        if (current.Count > 0)
        {
            rows.Add(current);
        }

        return rows;
    }
}
