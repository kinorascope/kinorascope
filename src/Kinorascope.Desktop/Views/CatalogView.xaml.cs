using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Input;
using Kinorascope.Application.Catalog;
using Kinorascope.Desktop.Controls;
using Kinorascope.Desktop.ViewModels;

namespace Kinorascope.Desktop.Views;

/// <summary>
/// Catalogue grid. Code-behind only forwards the multi-selection and double-click and, back from a film, selects it again and scrolls
/// to it (pure view concerns).
/// </summary>
public partial class CatalogView
{
    /// <summary>Initializes a new instance of the <see cref="CatalogView"/> class.</summary>
    public CatalogView()
    {
        InitializeComponent();
        Loaded += (_, _) => ShowPlace();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is CatalogViewModel old)
            {
                old.PropertyChanged -= OnModelChanged;
            }

            if (e.NewValue is CatalogViewModel model)
            {
                model.PropertyChanged += OnModelChanged;
            }
        };
        Unloaded += (_, _) =>
        {
            if (DataContext is CatalogViewModel model)
            {
                model.PropertyChanged -= OnModelChanged;
            }
        };
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The rows came back under the grid (a reload after a change): the place is shown on the new rows.
        if (e.PropertyName == nameof(CatalogViewModel.Rows) && IsLoaded)
        {
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.DataBind, ShowPlace);
        }
    }

    private void ShowPlace()
    {
        if (DataContext is not CatalogViewModel model || model.PlaceIds.Count == 0)
        {
            return;
        }

        var rows = model.PlaceIds.Select(id => model.Rows.FirstOrDefault(row => row.Id == id)).OfType<CatalogRow>().ToList();
        if (rows.Count == 0)
        {
            return;
        }

        Grid.SelectedItems.Clear();
        foreach (var row in rows)
        {
            Grid.SelectedItems.Add(row);
        }

        Grid.CurrentItem = rows[0];
        GridPlace.RestorePlaceLater(Grid);
        model.PlaceShown();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is CatalogViewModel viewModel)
        {
            viewModel.SelectedRows = Grid.SelectedItems.OfType<CatalogRow>().ToList();
        }
    }

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is CatalogViewModel viewModel && Grid.SelectedItem is CatalogRow row)
        {
            viewModel.OpenDetailCommand.Execute(row);
        }
    }
}
