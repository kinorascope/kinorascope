using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Kinorascope.Desktop.ViewModels;

namespace Kinorascope.Desktop.Views;

/// <summary>Review page: one-key decisions. Keys go to the view model unless the note box or a list has the focus.</summary>
public partial class ReviewView
{
    /// <summary>Initializes a new instance of the <see cref="ReviewView"/> class.</summary>
    public ReviewView() => InitializeComponent();

    private void OnLoaded(object sender, RoutedEventArgs e) => Focus();

    private void OnQueueClosed(object? sender, EventArgs e) => Focus();

    private void OnFilmstripClicked(object sender, MouseButtonEventArgs e) => Focus();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not ReviewViewModel viewModel || Keyboard.Modifiers != ModifierKeys.None)
        {
            return;
        }

        // Typing goes to the note box and the queue list (also its open drop-down); everything else is a review key.
        if (Keyboard.FocusedElement is TextBoxBase or ComboBox or ComboBoxItem)
        {
            // Typing a note: Enter or Escape hands the keys back to the review.
            if (e.Key is Key.Enter or Key.Escape)
            {
                Focus();
                e.Handled = true;
            }

            return;
        }

        var key = e.Key switch
        {
            Key.C => "C",
            Key.O => "O",
            Key.R => "R",
            Key.I => "I",
            Key.F => "F",
            Key.S => "S",
            Key.Z => "Z",
            Key.Left => "Left",
            Key.Right => "Right",
            Key.Up => "Up",
            Key.Down => "Down",
            _ => null,
        };
        if (key is not null && viewModel.HandleKey(key, e.IsRepeat))
        {
            e.Handled = true;
        }
    }
}
