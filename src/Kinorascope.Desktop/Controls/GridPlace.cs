using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Kinorascope.Desktop.Controls;

/// <summary>
/// Keeps a list's place while its page is away: a page's
/// view is built anew each time it is shown, so the grid forgets its sort and scrolls to the top. <c>SortKey</c> remembers a grid's
/// sort and its scroll position for this session and puts them back when the grid is shown again — the selected row where it was on
/// the screen, also when rows came or went above it (the user: "Basic was in the middle, back it was at the bottom"); the sort also
/// when its rows are reloaded. <c>KeepSelectionInView</c> scrolls the selected row back into view when a list without a kept place is
/// shown again or its rows are reloaded.
/// </summary>
public static class GridPlace
{
    /// <summary>Identifies the attached <c>SortKey</c> property (the name the grid's sort and place are kept under).</summary>
    public static readonly DependencyProperty SortKeyProperty = DependencyProperty.RegisterAttached(
        "SortKey", typeof(string), typeof(GridPlace), new PropertyMetadata(null, OnSortKeyChanged));

    /// <summary>Identifies the attached <c>KeepSelectionInView</c> property.</summary>
    public static readonly DependencyProperty KeepSelectionInViewProperty = DependencyProperty.RegisterAttached(
        "KeepSelectionInView", typeof(bool), typeof(GridPlace), new PropertyMetadata(false, OnKeepSelectionInViewChanged));

    private static readonly Dictionary<string, (string Member, ListSortDirection Direction)> Sorts = new(StringComparer.Ordinal);

    private static readonly Dictionary<string, Place> Places = new(StringComparer.Ordinal);

    /// <summary>The grids shown again whose kept place is not back yet: their first scrolls and selections must not overwrite it.</summary>
    private static readonly HashSet<DataGrid> Restoring = [];

    /// <summary>Gets the key a grid's sort and place are kept under.</summary>
    /// <param name="element">The grid.</param>
    /// <returns>The key, or <see langword="null"/>.</returns>
    public static string? GetSortKey(DependencyObject element) => (string?)(element ?? throw new ArgumentNullException(nameof(element))).GetValue(SortKeyProperty);

    /// <summary>Sets the key a grid's sort and place are kept under.</summary>
    /// <param name="element">The grid.</param>
    /// <param name="value">The key.</param>
    public static void SetSortKey(DependencyObject element, string? value) => (element ?? throw new ArgumentNullException(nameof(element))).SetValue(SortKeyProperty, value);

    /// <summary>Gets whether the selected row is scrolled back into view when the list is shown again.</summary>
    /// <param name="element">The list.</param>
    /// <returns>The value.</returns>
    public static bool GetKeepSelectionInView(DependencyObject element) => (bool)(element ?? throw new ArgumentNullException(nameof(element))).GetValue(KeepSelectionInViewProperty);

    /// <summary>Sets whether the selected row is scrolled back into view when the list is shown again.</summary>
    /// <param name="element">The list.</param>
    /// <param name="value">The value.</param>
    public static void SetKeepSelectionInView(DependencyObject element, bool value) => (element ?? throw new ArgumentNullException(nameof(element))).SetValue(KeepSelectionInViewProperty, value);

    /// <summary>Scrolls an item into view once the list is laid out.</summary>
    /// <param name="list">The list (a data grid or a list box).</param>
    /// <param name="item">The item.</param>
    public static void ScrollIntoViewLater(Selector list, object? item)
    {
        ArgumentNullException.ThrowIfNull(list);
        if (item is null)
        {
            return;
        }

        list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => ScrollIntoView(list, item));
    }

    /// <summary>
    /// Puts a grid back where it was when it was last shown, once it is laid out: the kept scroll position, moved by the rows that came
    /// or went above the selected row, so that row is where it was on the screen; without a kept place the selected row is scrolled
    /// into view.
    /// </summary>
    /// <param name="grid">The grid (with a <c>SortKey</c>).</param>
    public static void RestorePlaceLater(DataGrid grid)
    {
        ArgumentNullException.ThrowIfNull(grid);
        grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => RestorePlace(grid));
    }

    /// <summary>
    /// Returns the scroll position that puts the selected row where it was: the kept offset, moved by the rows that came or went above
    /// it (one row = the kept extent ÷ the kept rows — in rows or in pixels, whichever the grid scrolls by); without the selected row
    /// the kept offset only while the rows are as many as they were.
    /// </summary>
    /// <param name="offset">The kept offset.</param>
    /// <param name="index">The selected row's index then, or -1.</param>
    /// <param name="unit">One row in scroll units then.</param>
    /// <param name="count">The rows then.</param>
    /// <param name="indexNow">The selected row's index now, or -1.</param>
    /// <param name="countNow">The rows now.</param>
    /// <returns>The offset, or <see langword="null"/> when the kept place no longer fits.</returns>
    internal static double? PlaceOffset(double offset, int index, double unit, int count, int indexNow, int countNow) =>
        index >= 0 && indexNow >= 0 ? Math.Max(0, offset + ((indexNow - index) * unit))
        : countNow == count ? offset
        : null;

    private static void ScrollIntoView(Selector list, object item)
    {
        switch (list)
        {
            case DataGrid grid:
                grid.ScrollIntoView(item);
                break;
            case ListBox box:
                box.ScrollIntoView(item);
                break;
        }
    }

    private static void OnSortKeyChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not DataGrid grid)
        {
            return;
        }

        var itemsSource = DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(DataGrid));
        void Reapply(object? sender, EventArgs args) => grid.Dispatcher.BeginInvoke(DispatcherPriority.DataBind, () =>
        {
            ApplySort(grid);
            if (GetKeepSelectionInView(grid))
            {
                ScrollIntoViewLater(grid, grid.SelectedItem);
            }
        });

        void Keep(object sender, RoutedEventArgs args) => KeepPlace(grid);

        // The place is kept while the grid is used, not as it goes away: by then the page's data context is already the next page's
        // (a content presenter switches it before it removes the old view) and the grid has no rows (the place of a real page was lost that way).
        void Loaded(object sender, RoutedEventArgs args)
        {
            itemsSource.AddValueChanged(grid, Reapply);
            Restoring.Add(grid);
            grid.AddHandler(ScrollViewer.ScrollChangedEvent, (RoutedEventHandler)Keep);
            grid.AddHandler(Selector.SelectionChangedEvent, (RoutedEventHandler)Keep);
            ApplySort(grid);
            RestorePlaceLater(grid);
        }

        void Unloaded(object sender, RoutedEventArgs args)
        {
            itemsSource.RemoveValueChanged(grid, Reapply);
            grid.RemoveHandler(ScrollViewer.ScrollChangedEvent, (RoutedEventHandler)Keep);
            grid.RemoveHandler(Selector.SelectionChangedEvent, (RoutedEventHandler)Keep);
            Restoring.Remove(grid);
        }

        grid.Loaded -= Loaded;
        grid.Unloaded -= Unloaded;
        grid.Sorting -= OnSorting;
        if (e.NewValue is string)
        {
            grid.Loaded += Loaded;
            grid.Unloaded += Unloaded;
            grid.Sorting += OnSorting;
        }
    }

    private static void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        if (sender is DataGrid grid && GetSortKey(grid) is { } key && (e.Column.SortMemberPath ?? string.Empty) is { Length: > 0 } member)
        {
            // The grid's own rule: ascending first, then they alternate.
            Sorts[key] = (member, e.Column.SortDirection != ListSortDirection.Ascending ? ListSortDirection.Ascending : ListSortDirection.Descending);
        }
    }

    private static void ApplySort(DataGrid grid)
    {
        if (GetSortKey(grid) is not { } key || !Sorts.TryGetValue(key, out var sort) || grid.ItemsSource is null)
        {
            return;
        }

        var column = grid.Columns.FirstOrDefault(c => string.Equals(c.SortMemberPath, sort.Member, StringComparison.Ordinal));
        if (column is null)
        {
            return;
        }

        foreach (var other in grid.Columns.Where(c => c != column))
        {
            other.SortDirection = null;
        }

        column.SortDirection = sort.Direction;
        var descriptions = grid.Items.SortDescriptions;
        if (descriptions.Count != 1 || descriptions[0].PropertyName != sort.Member || descriptions[0].Direction != sort.Direction)
        {
            descriptions.Clear();
            descriptions.Add(new SortDescription(sort.Member, sort.Direction));
        }
    }

    /// <summary>Keeps where the grid is scrolled and which row is selected (on every scroll and selection while it has rows).</summary>
    /// <param name="grid">The grid.</param>
    private static void KeepPlace(DataGrid grid)
    {
        if (Restoring.Contains(grid) || GetSortKey(grid) is not { } key || grid.Items.Count == 0 || ViewerOf(grid) is not { } viewer)
        {
            return;
        }

        var index = grid.SelectedItem is { } selected ? grid.Items.IndexOf(selected) : -1;
        Places[key] = new Place(viewer.VerticalOffset, index, viewer.ExtentHeight / grid.Items.Count, grid.Items.Count);
    }

    private static void RestorePlace(DataGrid grid)
    {
        try
        {
            var index = grid.SelectedItem is { } selected ? grid.Items.IndexOf(selected) : -1;
            if (GetSortKey(grid) is { } key && Places.TryGetValue(key, out var place) && ViewerOf(grid) is { } viewer &&
                PlaceOffset(place.Offset, place.Index, place.Unit, place.Count, index, grid.Items.Count) is { } offset)
            {
                grid.UpdateLayout();
                viewer.ScrollToVerticalOffset(offset);
                return;
            }

            if (grid.SelectedItem is { } item)
            {
                ScrollIntoView(grid, item);
            }
        }
        finally
        {
            // From here on every scroll and selection is the user's again and is kept.
            Restoring.Remove(grid);
        }
    }

    private static ScrollViewer? ViewerOf(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer viewer)
            {
                return viewer;
            }

            if (ViewerOf(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    private static void OnKeepSelectionInViewChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not Selector list)
        {
            return;
        }

        // A grid with a kept place is put back by its place (RestorePlaceLater); the others scroll the selected row into view.
        void Loaded(object sender, RoutedEventArgs args)
        {
            if (list is not DataGrid grid || GetSortKey(grid) is null)
            {
                ScrollIntoViewLater(list, list.SelectedItem);
            }
        }

        list.Loaded -= Loaded;
        if (e.NewValue is true)
        {
            list.Loaded += Loaded;
        }
    }

    /// <summary>Where a grid was: its scroll offset, the selected row's index, one row in scroll units and the rows then.</summary>
    /// <param name="Offset">The vertical offset.</param>
    /// <param name="Index">The selected row's index, or -1.</param>
    /// <param name="Unit">One row in scroll units.</param>
    /// <param name="Count">The rows.</param>
    private sealed record Place(double Offset, int Index, double Unit, int Count);
}
