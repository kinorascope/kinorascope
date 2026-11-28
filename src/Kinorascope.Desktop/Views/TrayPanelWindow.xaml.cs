using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using Kinorascope.Desktop.ViewModels;

namespace Kinorascope.Desktop.Views;

/// <summary>
/// The panel shown while the pointer rests on the notification-area icon: every piece of work running now (<see cref="TrayStatusViewModel"/>).
/// It never takes the keyboard or a click (no activation, clicks pass through) and is placed next to the icon inside the work area of
/// its screen — above an icon in the lower half of the screen (a taskbar at the bottom), below one in the upper half — in screen pixels,
/// so that a screen of another scale places it right.
/// </summary>
public partial class TrayPanelWindow
{
    private const int Gap = 12;
    private readonly ILogger _logger;
    private Rect _icon;
    private bool _logPlace;
    private bool _loggedOnce;

    /// <summary>Initializes a new instance of the <see cref="TrayPanelWindow"/> class.</summary>
    /// <param name="model">What runs now.</param>
    /// <param name="logger">Logger (where the panel was placed).</param>
    public TrayPanelWindow(TrayStatusViewModel model, ILogger logger)
    {
        _logger = logger;
        DataContext = model;
        InitializeComponent();
        Left = -10_000;
        Top = -10_000;
        SizeChanged += (_, _) => Place();
    }

    /// <summary>Shows the panel next to the icon.</summary>
    /// <param name="icon">The icon's rectangle in screen pixels.</param>
    public void ShowAt(Rect icon)
    {
        _icon = icon;
        _logPlace = true;
        if (DataContext is TrayStatusViewModel model)
        {
            model.Refresh();
        }

        if (!IsVisible)
        {
            Opacity = 0;
            Show();
        }

        // First onto the icon's screen (WPF takes that screen's scale), then placed by the size it has there.
        NativeMethods.Move(new WindowInteropHelper(this).Handle, (int)icon.X, (int)icon.Y);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Place);
    }

    /// <inheritdoc />
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        NativeMethods.NeverActivate(new WindowInteropHelper(this).Handle);
    }

    private void Place()
    {
        if (!IsVisible)
        {
            return;
        }

        var handle = new WindowInteropHelper(this).Handle;
        var (width, height) = NativeMethods.Size(handle);
        var centerX = (int)(_icon.X + (_icon.Width / 2));
        var centerY = (int)(_icon.Y + (_icon.Height / 2));
        var work = NativeMethods.WorkArea(centerX, centerY);
        var x = Math.Clamp(centerX - (width / 2), work.Left + Gap, Math.Max(work.Left + Gap, work.Right - width - Gap));
        var wanted = centerY >= (work.Top + work.Bottom) / 2 ? (int)_icon.Top - height - Gap : (int)_icon.Bottom + Gap;
        var y = Math.Clamp(wanted, work.Top + Gap, Math.Max(work.Top + Gap, work.Bottom - height - Gap));
        NativeMethods.Move(handle, x, y);
        Opacity = 1;
        if (_logPlace)
        {
            // Once per run at Info (the usual log level), every other hover at Debug.
            _logPlace = false;
            _logger.Log(_loggedOnce ? LogLevel.Debug : LogLevel.Information,
                "Tray panel {Width}×{Height} px placed at {X},{Y} for the icon at {IconX},{IconY} ({IconWidth}×{IconHeight}) in the work area {Left},{Top}–{Right},{Bottom}",
                width, height, x, y, _icon.X, _icon.Y, _icon.Width, _icon.Height, work.Left, work.Top, work.Right, work.Bottom);
            _loggedOnce = true;
        }
    }

    private static class NativeMethods
    {
        private const int ExStyleIndex = -20; // GWL_EXSTYLE
        private const long NoActivate = 0x08000000; // WS_EX_NOACTIVATE
        private const long ToolWindow = 0x00000080; // WS_EX_TOOLWINDOW
        private const long Transparent = 0x00000020; // WS_EX_TRANSPARENT: clicks pass through
        private const uint NoSize = 0x0001;
        private const uint NoActivateFlag = 0x0010;
        private const uint MonitorNearest = 2;
        private static readonly IntPtr TopMost = new(-1);

        public static void NeverActivate(IntPtr window) =>
            SetWindowLongPtr(window, ExStyleIndex, new IntPtr(GetWindowLongPtr(window, ExStyleIndex).ToInt64() | NoActivate | ToolWindow | Transparent));

        public static void Move(IntPtr window, int x, int y) => SetWindowPos(window, TopMost, x, y, 0, 0, NoSize | NoActivateFlag);

        public static (int Width, int Height) Size(IntPtr window) =>
            GetWindowRect(window, out var rect) ? (rect.Right - rect.Left, rect.Bottom - rect.Top) : (0, 0);

        public static Rect32 WorkArea(int x, int y)
        {
            var monitor = MonitorFromPoint(new Point32 { X = x, Y = y }, MonitorNearest);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            return GetMonitorInfo(monitor, ref info) ? info.Work : new Rect32 { Right = 1920, Bottom = 1040 };
        }

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr window, out Rect32 rect);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(Point32 point, uint flags);

        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        [StructLayout(LayoutKind.Sequential)]
        public struct Rect32
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Point32
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public Rect32 Monitor;
            public Rect32 Work;
            public uint Flags;
        }
    }
}
