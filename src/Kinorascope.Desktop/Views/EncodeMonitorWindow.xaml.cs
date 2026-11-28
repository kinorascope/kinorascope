using Kinorascope.Desktop.ViewModels;

namespace Kinorascope.Desktop.Views;

/// <summary>The encode monitor: live details of the running encode and its log (follows the end of the log when ticked).</summary>
public partial class EncodeMonitorWindow
{
    private readonly EncodeMonitorViewModel _model;

    /// <summary>Initializes a new instance of the <see cref="EncodeMonitorWindow"/> class.</summary>
    /// <param name="model">The view model.</param>
    public EncodeMonitorWindow(EncodeMonitorViewModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
        DataContext = model;
        InitializeComponent();
        model.LogAppended += OnLogAppended;
        Loaded += (_, _) => Log.ScrollToEnd();
        Closed += (_, _) =>
        {
            model.LogAppended -= OnLogAppended;
            model.Dispose();
        };
    }

    private void OnLogAppended(object? sender, EventArgs e)
    {
        if (_model.Follow)
        {
            Dispatcher.InvokeAsync(Log.ScrollToEnd, System.Windows.Threading.DispatcherPriority.Background);
        }
    }
}
