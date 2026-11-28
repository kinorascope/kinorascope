using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Settings;
using Kinorascope.Application.Transcoding;
using Kinorascope.Desktop.Controls;
using Kinorascope.Desktop.Resources;
using Kinorascope.Desktop.ViewModels;

namespace Kinorascope.Desktop.Views;

/// <summary>
/// The shell window (title bar, nav rail with quota widget, raised page host). With
/// <see cref="GeneralSettings.KeepRunningInTray"/> on, closing hides the window to the notification area so that an analysis
/// job keeps running; the tray menu reopens the window or exits the application. Closing the app while an encode runs
/// asks first: keep encoding in the tray, close (the finished parts are kept), or stay; so does closing
/// while <em>Analyse &amp; suggest</em> runs (the suggestions already made are kept).
/// </summary>
public partial class MainWindow
{
    private readonly ISettingsStore _settings;
    private readonly TranscodeQueueRunner _encodes;
    private readonly TranscodeSuggestRunner _suggestions;
    private readonly ILogger<MainWindow> _logger;
    private bool _exitRequested;
    private bool _sessionEnding;
    private bool _encodeCloseConfirmed;
    private bool _asking;
    private DateTime? _namedRunEnd;
    private NotifyAreaIcon? _trayIcon;
    private TrayPanelWindow? _trayPanel;

    /// <summary>Initializes a new instance of the <see cref="MainWindow"/> class.</summary>
    /// <param name="viewModel">The shell view model.</param>
    /// <param name="settings">Settings (tray behaviour).</param>
    /// <param name="encodes">The encode queue (asked before closing during an encode).</param>
    /// <param name="suggestions">The analysis line (asked before closing during an analysis).</param>
    /// <param name="logger">Logger (the tray icon and its panel).</param>
    public MainWindow(ShellViewModel viewModel, ISettingsStore settings, TranscodeQueueRunner encodes, TranscodeSuggestRunner suggestions, ILogger<MainWindow> logger)
    {
        _settings = settings;
        _encodes = encodes;
        _suggestions = suggestions;
        _logger = logger;
        DataContext = viewModel;
        InitializeComponent();
        _encodes.QueueChanged += OnEncodeQueueChanged;

        // Logging off or shutting Windows down must close the app, not hide it (and cannot wait for a question).
        if (System.Windows.Application.Current is { } application)
        {
            application.SessionEnding += (_, _) =>
            {
                _exitRequested = true;
                _sessionEnding = true;
            };
        }
    }

    /// <summary>Shows the window again (tray menu, double click, or a second start of the app).</summary>
    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    /// <summary>
    /// Gives the taskbar the window's icon once more. Explorer asks a new taskbar button for its icon the moment the window first shows —
    /// while the start still keeps this thread busy — and without an answer draws Windows' generic app icon and never asks again (a WPF
    /// window class has no icon to fall back on) — the icon was generic at every start, but right after an Explorer restart or
    /// when the window came back from the tray. Setting the icon again sends WM_SETICON with new handles, and Explorer asks again.
    /// </summary>
    public void RefreshTaskbarIcon()
    {
        var icon = Icon;
        if (icon is null)
        {
            return;
        }

        Icon = null;
        Icon = icon;
    }

    /// <inheritdoc />
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        CreateTrayIcon();
    }

    /// <inheritdoc />
    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is ShellViewModel shell)
        {
            shell.Tray.PropertyChanged -= OnTrayTextChanged;
        }

        _trayIcon?.Dispose();
        _trayIcon = null;
        _trayPanel?.Close();
        _trayPanel = null;
        base.OnClosed(e);
    }

    /// <inheritdoc />
    protected override void OnClosing(CancelEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!_exitRequested && _settings.Current.General.KeepRunningInTray)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        if (!_sessionEnding && !_encodeCloseConfirmed && (_encodes.Snapshot.IsEncoding || _suggestions.Snapshot.IsRunning))
        {
            e.Cancel = true;
            _exitRequested = false;
            if (!_asking)
            {
                // Asked after this Closing event: WPF refuses to show a window (the hidden one, after Exit from the tray) while it closes.
                _asking = true;
                Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => _ = ConfirmCloseDuringEncodeAsync());
            }

            return;
        }

        base.OnClosing(e);
    }

    /// <summary>
    /// Asks before an encode or an analysis of <em>Analyse &amp; suggest</em> is stopped by closing the app: keep it running in the tray,
    /// close, or stay.
    /// </summary>
    private async Task ConfirmCloseDuringEncodeAsync()
    {
        _asking = true;
        try
        {
            ShowFromTray();
            var snapshot = _encodes.Snapshot;
            var analysis = _suggestions.Snapshot;
            var analysing = analysis.Current?.Title ?? analysis.States.FirstOrDefault(state => state.Stage == SuggestRunStage.Waiting)?.Title;
            string title;
            string text;
            string keep;
            if (snapshot.IsEncoding)
            {
                var diagnostics = snapshot.Diagnostics;
                var remaining = snapshot.Remaining is { } left ? Format.Duration(left) : "–";
                title = Strings.Exit_EncodingTitle;
                keep = Strings.Exit_KeepInTray;
                text = diagnostics?.OnePieceReason is { } reason
                    ? string.Format(CultureInfo.CurrentCulture, Strings.Exit_EncodingOnePiece, snapshot.CurrentTitle, snapshot.Percent ?? 0, remaining, reason)
                    : string.Format(CultureInfo.CurrentCulture, Strings.Exit_EncodingParts, snapshot.CurrentTitle, snapshot.Percent ?? 0, remaining,
                        diagnostics is { Parts: > 0 } d ? 100.0 * (d.Part - 1) / d.Parts : 0);
                if (analysing is not null)
                {
                    text += string.Format(CultureInfo.CurrentCulture, Strings.Exit_EncodingAlsoAnalysing, analysing);
                }
            }
            else
            {
                title = Strings.Exit_AnalysingTitle;
                keep = Strings.Exit_KeepAnalysingInTray;
                text = string.Format(CultureInfo.CurrentCulture, Strings.Exit_AnalysingText, analysing, analysis.Waiting - (analysis.Current is null ? 1 : 0));
            }

            var dialog = new Wpf.Ui.Controls.MessageBox
            {
                Title = title,
                Content = text,
                PrimaryButtonText = keep,
                PrimaryButtonAppearance = Wpf.Ui.Controls.ControlAppearance.Primary,
                SecondaryButtonText = Strings.Exit_CloseAnyway,
                CloseButtonText = Strings.Common_Cancel,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                MinWidth = 520,
            };
            var answer = await dialog.ShowDialogAsync().ConfigureAwait(true);
            if (answer == Wpf.Ui.Controls.MessageBoxResult.Primary)
            {
                Hide();
            }
            else if (answer == Wpf.Ui.Controls.MessageBoxResult.Secondary)
            {
                _encodeCloseConfirmed = true;
                _exitRequested = true;
                Close();
            }
        }
        finally
        {
            _asking = false;
        }
    }

    private void OnEncodeQueueChanged(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() => _ = NameNotVerifiedEncodesAsync());

    /// <summary>
    /// When a run of the queue ended with encodes that did not pass the check, names them: the originals must stay. The window
    /// comes out of the notification area without taking the keyboard from whatever the user is doing, and its taskbar button flashes; the
    /// message stays until it is closed. A maximized window in the notification area stays there — Windows cannot show a maximized window
    /// without giving it the keyboard (WPF refuses it: the message never came after the queue of 2026-11-28) — and the message comes alone
    /// with its own flashing taskbar button.
    /// </summary>
    private async Task NameNotVerifiedEncodesAsync()
    {
        if (_exitRequested || _encodes.LastRun is not { EndedUtc: { } ended, NotVerified.Count: > 0 } run || ended == _namedRunEnd)
        {
            return;
        }

        _namedRunEnd = ended;
        var owned = ShowWithoutKeyboard();
        var dialog = new Wpf.Ui.Controls.MessageBox
        {
            Title = Strings.Encode_NotVerifiedTitle,
            Content = string.Format(CultureInfo.CurrentCulture, Strings.Encode_NotVerifiedText, string.Join(Environment.NewLine, run.NotVerified.Select(title => "•  " + title))),
            CloseButtonText = Strings.Common_Close,
            Owner = owned ? this : null,
            ShowInTaskbar = !owned,
            ShowActivated = false,
            WindowStartupLocation = owned ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            MinWidth = 520,
        };
        if (!owned)
        {
            dialog.SourceInitialized += (_, _) => NativeMethods.Flash(new WindowInteropHelper(dialog).Handle);
        }

        try
        {
            await dialog.ShowDialogAsync().ConfigureAwait(true);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The message naming the encodes that did not pass the check could not be shown: {Films}", string.Join(" | ", run.NotVerified));
        }
    }

    /// <summary>Shows the window without taking the keyboard and flashes its taskbar button — unless it is maximized and hidden.</summary>
    /// <returns><see langword="true"/> when the window is on screen (the message can be its own).</returns>
    private bool ShowWithoutKeyboard()
    {
        if (!IsVisible)
        {
            if (WindowState == WindowState.Maximized)
            {
                return false;
            }

            ShowActivated = false;
            try
            {
                Show();
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex, "The window could not be shown without taking the keyboard");
                return false;
            }
            finally
            {
                ShowActivated = true;
            }
        }

        var handle = new WindowInteropHelper(this).Handle;
        if (WindowState == WindowState.Minimized)
        {
            NativeMethods.ShowWithoutActivating(handle);
        }

        NativeMethods.Flash(handle);
        return true;
    }

    private void OnTrayOpen(object sender, RoutedEventArgs e) => ShowFromTray();

    /// <summary>
    /// The notification-area icon: a click opens the window, the right button its menu, and resting the pointer on it shows the panel of
    /// what runs now (instead of Windows' tooltip of 127 characters).
    /// </summary>
    private void CreateTrayIcon()
    {
        if (_trayIcon is not null || DataContext is not ShellViewModel shell)
        {
            return;
        }

        var icon = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"))?.Stream;
        if (icon is null)
        {
            return;
        }

        using (icon)
        {
            _trayIcon = new NotifyAreaIcon(icon, shell.Tray.Text);
        }

        _trayPanel = new TrayPanelWindow(shell.Tray, _logger);
        shell.Tray.PropertyChanged += OnTrayTextChanged;
        _trayIcon.Activated += (_, _) => ShowFromTray();
        _trayIcon.PopupOpening += (_, anchor) =>
        {
            _logger.LogDebug("Tray icon hovered: the icon from {Source}, the message reported {X},{Y}", anchor.Source, anchor.Reported.X, anchor.Reported.Y);
            _trayPanel?.ShowAt(anchor.Icon);
        };
        _trayIcon.PopupClosing += (_, _) => _trayPanel?.Hide();
        _trayIcon.MenuRequested += (_, _) =>
        {
            var menu = (System.Windows.Controls.ContextMenu)FindResource("TrayMenu");
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            menu.IsOpen = true;
        };
    }

    private void OnTrayTextChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TrayStatusViewModel.Text) && sender is TrayStatusViewModel tray && _trayIcon is not null)
        {
            _trayIcon.ToolTip = tray.Text;
        }
    }

    private static class NativeMethods
    {
        private const int ShowNoActivate = 4;
        private const uint FlashTray = 2;
        private const uint FlashUntilForeground = 12;

        /// <summary>Restores a minimized window without giving it the keyboard.</summary>
        /// <param name="window">The window.</param>
        public static void ShowWithoutActivating(IntPtr window) => ShowWindow(window, ShowNoActivate);

        /// <summary>Flashes the window's taskbar button until the user comes to it.</summary>
        /// <param name="window">The window.</param>
        public static void Flash(IntPtr window)
        {
            var info = new FlashInfo
            {
                Size = (uint)Marshal.SizeOf<FlashInfo>(),
                Window = window,
                Flags = FlashTray | FlashUntilForeground,
            };
            FlashWindowEx(ref info);
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FlashWindowEx(ref FlashInfo info);

        [StructLayout(LayoutKind.Sequential)]
        private struct FlashInfo
        {
            public uint Size;
            public IntPtr Window;
            public uint Flags;
            public uint Count;
            public uint Timeout;
        }
    }

    private void OnTrayExit(object sender, RoutedEventArgs e)
    {
        _exitRequested = true;
        Close();
    }
}
