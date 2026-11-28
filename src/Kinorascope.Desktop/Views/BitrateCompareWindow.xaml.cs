using Kinorascope.Desktop.ViewModels;

namespace Kinorascope.Desktop.Views;

/// <summary>The bitrate &amp; sound of an encode and its original — owned by the main window, not modal.</summary>
public partial class BitrateCompareWindow
{
    /// <summary>Initializes a new instance of the <see cref="BitrateCompareWindow"/> class.</summary>
    /// <param name="model">The graph.</param>
    /// <param name="title">The window's title.</param>
    public BitrateCompareWindow(BitrateViewModel model, string title)
    {
        InitializeComponent();
        Title = title;
        Bar.Title = title;
        Graph.DataContext = model;
        Closed += (_, _) => model.SetActive(false);
    }
}
