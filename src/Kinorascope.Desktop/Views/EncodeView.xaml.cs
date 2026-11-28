using System.Windows;
using Kinorascope.Desktop.ViewModels;

namespace Kinorascope.Desktop.Views;

/// <summary>Encode page: files and folders dropped from Explorer onto the queue are queued.</summary>
public partial class EncodeView
{
    /// <summary>Initializes a new instance of the <see cref="EncodeView"/> class.</summary>
    public EncodeView() => InitializeComponent();

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        // Only the paths are read; the files themselves are never moved or changed (Rule #1).
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && DataContext is EncodeViewModel page)
        {
            _ = page.AddDroppedAsync(paths);
        }

        e.Handled = true;
    }
}
