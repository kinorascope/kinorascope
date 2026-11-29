namespace Kinorascope.Desktop.Views;

/// <summary>Dashboard page.</summary>
public partial class DashboardView
{
    /// <summary>Initializes a new instance of the <see cref="DashboardView"/> class.</summary>
    public DashboardView() => InitializeComponent();
}

/// <summary>Libraries page.</summary>
public partial class LibrariesView
{
    /// <summary>Initializes a new instance of the <see cref="LibrariesView"/> class.</summary>
    public LibrariesView() => InitializeComponent();
}

/// <summary>
/// Item detail page. Its keys: ← → the frames, ↑ ↓ the films of the list it was opened
/// from, Page Up / Page Down the tabs, Esc back to the list — unless the note box or a drop-down has the focus.
/// </summary>
public partial class ItemDetailView
{
    /// <summary>Initializes a new instance of the <see cref="ItemDetailView"/> class.</summary>
    public ItemDetailView() => InitializeComponent();

    private void OnLoaded(object sender, System.Windows.RoutedEventArgs e) => Focus();

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (DataContext is not ViewModels.ItemDetailViewModel model || System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None)
        {
            return;
        }

        // Typing goes to the note box and the drop-downs; Esc hands the keys back to the page.
        if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or System.Windows.Controls.ComboBox or System.Windows.Controls.ComboBoxItem)
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                Focus();
                e.Handled = true;
            }

            return;
        }

        // The bitrate graph moves its view with ← → once it has the keys (a click on it): the frames stay where they are.
        if (e.Key is System.Windows.Input.Key.Left or System.Windows.Input.Key.Right && System.Windows.Input.Keyboard.FocusedElement is Controls.BitrateChart)
        {
            return;
        }

        e.Handled = e.Key switch
        {
            System.Windows.Input.Key.Left => model.StepFrame(-1),
            System.Windows.Input.Key.Right => model.StepFrame(+1),
            System.Windows.Input.Key.Up => model.StepFilm(-1),
            System.Windows.Input.Key.Down => model.StepFilm(+1),
            System.Windows.Input.Key.PageUp => StepTab(-1),
            System.Windows.Input.Key.PageDown => StepTab(+1),
            System.Windows.Input.Key.Escape => Back(model),
            _ => false,
        };
    }

    private bool StepTab(int step)
    {
        var next = Tabs.SelectedIndex + step;
        if (next < 0 || next >= Tabs.Items.Count)
        {
            return true;
        }

        Tabs.SelectedIndex = next;
        Focus();
        return true;
    }

    private static bool Back(ViewModels.ItemDetailViewModel model)
    {
        model.BackCommand.Execute(null);
        return true;
    }
}

/// <summary>Settings page.</summary>
public partial class SettingsView
{
    /// <summary>Initializes a new instance of the <see cref="SettingsView"/> class.</summary>
    public SettingsView() => InitializeComponent();
}

/// <summary>Claude usage page.</summary>
public partial class ClaudeUsageView
{
    /// <summary>Initializes a new instance of the <see cref="ClaudeUsageView"/> class.</summary>
    public ClaudeUsageView() => InitializeComponent();
}

/// <summary>Analysis page (jobs).</summary>
public partial class AnalysisView
{
    /// <summary>Initializes a new instance of the <see cref="AnalysisView"/> class.</summary>
    public AnalysisView() => InitializeComponent();
}

/// <summary>Completeness page (series completeness).</summary>
public partial class CompletenessView
{
    /// <summary>Initializes a new instance of the <see cref="CompletenessView"/> class.</summary>
    public CompletenessView() => InitializeComponent();
}

/// <summary>Health page.</summary>
public partial class HealthView
{
    /// <summary>Initializes a new instance of the <see cref="HealthView"/> class.</summary>
    public HealthView() => InitializeComponent();
}

/// <summary>Film series page.</summary>
public partial class FilmSeriesView
{
    /// <summary>Initializes a new instance of the <see cref="FilmSeriesView"/> class.</summary>
    public FilmSeriesView() => InitializeComponent();
}

/// <summary>Duplicates page.</summary>
public partial class DuplicatesView
{
    /// <summary>Initializes a new instance of the <see cref="DuplicatesView"/> class.</summary>
    public DuplicatesView() => InitializeComponent();
}

/// <summary>The bitrate &amp; sound graph panel: its view model listens to the measurement line only while it is on screen.</summary>
public partial class BitrateGraphView
{
    /// <summary>Initializes a new instance of the <see cref="BitrateGraphView"/> class.</summary>
    public BitrateGraphView() => InitializeComponent();

    private void OnLoaded(object sender, System.Windows.RoutedEventArgs e) => (DataContext as ViewModels.BitrateViewModel)?.SetActive(true);

    private void OnUnloaded(object sender, System.Windows.RoutedEventArgs e) => (DataContext as ViewModels.BitrateViewModel)?.SetActive(false);

    private void OnDataContextChanged(object sender, System.Windows.DependencyPropertyChangedEventArgs e)
    {
        (e.OldValue as ViewModels.BitrateViewModel)?.SetActive(false);
        if (IsLoaded)
        {
            (e.NewValue as ViewModels.BitrateViewModel)?.SetActive(true);
        }
    }
}

/// <summary>Page Bitrate.</summary>
public partial class BitrateView
{
    /// <summary>Initializes a new instance of the <see cref="BitrateView"/> class.</summary>
    public BitrateView() => InitializeComponent();
}
