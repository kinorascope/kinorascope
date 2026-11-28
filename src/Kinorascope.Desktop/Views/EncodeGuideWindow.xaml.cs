using Kinorascope.Desktop.ViewModels;

namespace Kinorascope.Desktop.Views;

/// <summary>The settings guide of the Encode page (charts of this film, what matters most, how quality is measured).</summary>
public partial class EncodeGuideWindow
{
    /// <summary>Initializes a new instance of the <see cref="EncodeGuideWindow"/> class.</summary>
    /// <param name="model">The view model.</param>
    public EncodeGuideWindow(EncodeGuideViewModel model)
    {
        DataContext = model;
        InitializeComponent();
    }
}
