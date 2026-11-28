using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Kinorascope.Desktop.Controls;

/// <summary>Where the notification-area icon is when the pointer rests on it.</summary>
/// <param name="Icon">The icon's rectangle in screen pixels (or a small square around the pointer).</param>
/// <param name="Reported">The place Windows sent with <c>NIN_POPUPOPEN</c> (kept for the log).</param>
/// <param name="Source">Where <paramref name="Icon"/> comes from: <c>icon</c>, <c>pointer</c> or <c>message</c>.</param>
public sealed record NotifyAreaAnchor(Rect Icon, Point Reported, string Source);

/// <summary>
/// The app's icon in the notification area, on <c>Shell_NotifyIcon</c> with <c>NOTIFYICON_VERSION_4</c> and without
/// <c>NIF_SHOWTIP</c>: Windows then shows no tooltip of its own (at most 127 characters) but tells when the pointer rests on the icon
/// (<c>NIN_POPUPOPEN</c>) and leaves it (<c>NIN_POPUPCLOSE</c>), so the app shows its own panel. The tooltip text stays set for screen
/// readers. A hidden top-level window takes the icon's messages and <c>TaskbarCreated</c> (the icon is added again after Explorer
/// restarts). WPF-UI's tray icon could not tell the hover.
/// </summary>
public sealed class NotifyAreaIcon : IDisposable
{
    private const int CallbackMessage = 0x8001; // WM_APP + 1
    private const uint IconId = 1;
    private readonly HwndSource _window;
    private readonly int _taskbarCreated;
    private IntPtr _icon;
    private string _toolTip = string.Empty;
    private bool _added;
    private bool _richPopup = true;

    /// <summary>Initializes a new instance of the <see cref="NotifyAreaIcon"/> class and shows the icon.</summary>
    /// <param name="icon">The <c>.ico</c> file (a pack resource stream); the entry nearest the small-icon size is used.</param>
    /// <param name="toolTip">The tooltip text (for screen readers; at most 127 characters are kept).</param>
    public NotifyAreaIcon(Stream icon, string toolTip)
    {
        ArgumentNullException.ThrowIfNull(icon);
        _taskbarCreated = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        _window = new HwndSource(new HwndSourceParameters("KinorascopeNotifyArea")
        {
            Width = 0,
            Height = 0,
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP, never shown
            ExtendedWindowStyle = 0x00000080, // WS_EX_TOOLWINDOW: no taskbar button
        });
        _window.AddHook(OnMessage);
        _icon = IconFile.Load(icon, NativeMethods.SmallIconSize());
        _toolTip = Cut(toolTip);
        Add();
    }

    /// <summary>Raised on a left click or a double click, or when the icon is chosen with the keyboard.</summary>
    public event EventHandler? Activated;

    /// <summary>Raised when the shortcut menu is asked for (right click, or the keyboard's menu key and its Shift shortcut).</summary>
    public event EventHandler? MenuRequested;

    /// <summary>Raised when the pointer rests on the icon: the panel opens next to the icon (screen pixels).</summary>
    public event EventHandler<NotifyAreaAnchor>? PopupOpening;

    /// <summary>Raised when the pointer leaves the icon: the panel closes.</summary>
    public event EventHandler? PopupClosing;

    /// <summary>Gets or sets the tooltip text (for screen readers; at most 127 characters are kept).</summary>
    public string ToolTip
    {
        get => _toolTip;
        set
        {
            var text = Cut(value);
            if (text == _toolTip)
            {
                return;
            }

            _toolTip = text;
            if (_added)
            {
                var data = Data(NativeMethods.NifTip | ShowTipFlag);
                NativeMethods.Shell_NotifyIcon(NativeMethods.NimModify, ref data);
            }
        }
    }

    /// <summary>Gets the hidden window that takes the icon's messages (made the foreground window before a menu opens).</summary>
    public IntPtr Handle => _window.Handle;

    private uint ShowTipFlag => _richPopup ? 0 : NativeMethods.NifShowTip;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_added)
        {
            var data = Data(0);
            NativeMethods.Shell_NotifyIcon(NativeMethods.NimDelete, ref data);
            _added = false;
        }

        if (_icon != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_icon);
            _icon = IntPtr.Zero;
        }

        _window.RemoveHook(OnMessage);
        _window.Dispose();
    }

    /// <summary>
    /// Where the icon is: its rectangle as the notification area reports it (<c>Shell_NotifyIconGetRect</c>), otherwise a small square
    /// around the pointer — the place sent with <c>NIN_POPUPOPEN</c> put the panel at the top of the screen on a real PC
    /// (2026-11-22), so it is only kept for the log.
    /// </summary>
    /// <param name="reported">The place sent with the message.</param>
    /// <returns>The anchor.</returns>
    private NotifyAreaAnchor Anchor(Point reported)
    {
        var identifier = new NativeMethods.NotifyIconIdentifier
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.NotifyIconIdentifier>(),
            Window = _window.Handle,
            Id = IconId,
        };
        if (NativeMethods.Shell_NotifyIconGetRect(ref identifier, out var rect) == 0 && rect.Right > rect.Left && rect.Bottom > rect.Top)
        {
            return new NotifyAreaAnchor(new Rect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top), reported, "icon");
        }

        return NativeMethods.GetCursorPos(out var pointer)
            ? new NotifyAreaAnchor(new Rect(pointer.X - 8, pointer.Y - 8, 16, 16), reported, "pointer")
            : new NotifyAreaAnchor(new Rect(reported.X - 8, reported.Y - 8, 16, 16), reported, "message");
    }

    private static string Cut(string? text) => text is null ? string.Empty : text.Length > 127 ? text[..127] : text;

    private void Add()
    {
        var data = Data(NativeMethods.NifMessage | NativeMethods.NifIcon | NativeMethods.NifTip | ShowTipFlag);
        _added = NativeMethods.Shell_NotifyIcon(NativeMethods.NimAdd, ref data);
        if (!_added)
        {
            return;
        }

        data.TimeoutOrVersion = NativeMethods.NotifyIconVersion4;
        if (!NativeMethods.Shell_NotifyIcon(NativeMethods.NimSetVersion, ref data))
        {
            // Without version 4 there is no hover message: Windows' own tooltip is shown instead.
            _richPopup = false;
            data = Data(NativeMethods.NifTip | NativeMethods.NifShowTip);
            NativeMethods.Shell_NotifyIcon(NativeMethods.NimModify, ref data);
        }
    }

    private NativeMethods.NotifyIconData Data(uint flags) => new()
    {
        Size = (uint)Marshal.SizeOf<NativeMethods.NotifyIconData>(),
        Window = _window.Handle,
        Id = IconId,
        Flags = flags,
        CallbackMessage = CallbackMessage,
        Icon = _icon,
        Tip = _toolTip,
    };

    private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == _taskbarCreated && _taskbarCreated != 0)
        {
            // Explorer restarted: the notification area is empty again.
            _added = false;
            Add();
            return IntPtr.Zero;
        }

        if (message != CallbackMessage)
        {
            return IntPtr.Zero;
        }

        handled = true;
        var notification = (int)(lParam.ToInt64() & 0xFFFF);
        switch (notification)
        {
            case NativeMethods.NinPopupOpen:
                var packed = wParam.ToInt64();
                PopupOpening?.Invoke(this, Anchor(new Point((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF))));
                break;
            case NativeMethods.NinPopupClose:
                PopupClosing?.Invoke(this, EventArgs.Empty);
                break;
            case NativeMethods.WmLeftButtonUp:
            case NativeMethods.WmLeftButtonDoubleClick:
            case NativeMethods.NinKeySelect:
                PopupClosing?.Invoke(this, EventArgs.Empty);
                Activated?.Invoke(this, EventArgs.Empty);
                break;
            case NativeMethods.WmContextMenu:
                PopupClosing?.Invoke(this, EventArgs.Empty);
                NativeMethods.SetForegroundWindow(_window.Handle);
                MenuRequested?.Invoke(this, EventArgs.Empty);
                break;
        }

        return IntPtr.Zero;
    }

    /// <summary>Reads an <c>.ico</c> file and makes an icon of the entry nearest a size.</summary>
    private static class IconFile
    {
        public static IntPtr Load(Stream stream, int size)
        {
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            var bytes = buffer.ToArray();
            var count = BitConverter.ToUInt16(bytes, 4);
            var best = -1;
            var bestWidth = 0;
            var bestBits = 0;
            for (var i = 0; i < count; i++)
            {
                var entry = 6 + (16 * i);
                var width = bytes[entry] == 0 ? 256 : bytes[entry];
                var bits = BitConverter.ToUInt16(bytes, entry + 6);

                // The smallest entry at least as big as the size (the largest when none is), the most colours of a width.
                var better = best < 0
                    || (width >= size && (bestWidth < size || width < bestWidth))
                    || (width < size && bestWidth < size && width > bestWidth)
                    || (width == bestWidth && bits > bestBits);
                if (better)
                {
                    (best, bestWidth, bestBits) = (entry, width, bits);
                }
            }

            if (best < 0)
            {
                return IntPtr.Zero;
            }

            var length = (int)BitConverter.ToUInt32(bytes, best + 8);
            var offset = (int)BitConverter.ToUInt32(bytes, best + 12);
            var image = new byte[length];
            Array.Copy(bytes, offset, image, 0, length);
            return NativeMethods.CreateIconFromResourceEx(image, (uint)length, true, 0x00030000, size, size, 0);
        }
    }

    private static class NativeMethods
    {
        public const uint NimAdd = 0;
        public const uint NimModify = 1;
        public const uint NimDelete = 2;
        public const uint NimSetVersion = 4;
        public const uint NifMessage = 0x01;
        public const uint NifIcon = 0x02;
        public const uint NifTip = 0x04;
        public const uint NifShowTip = 0x80;
        public const uint NotifyIconVersion4 = 4;
        public const int WmContextMenu = 0x007B;
        public const int WmLeftButtonUp = 0x0202;
        public const int WmLeftButtonDoubleClick = 0x0203;
        public const int NinKeySelect = 0x0401;
        public const int NinPopupOpen = 0x0406;
        public const int NinPopupClose = 0x0407;
        private const int SmallIconMetric = 49; // SM_CXSMICON

        public static int SmallIconSize() => GetSystemMetricsForDpi(SmallIconMetric, GetDpiForSystem());

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int RegisterWindowMessage(string message);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyIcon(IntPtr icon);

        [DllImport("user32.dll")]
        public static extern IntPtr CreateIconFromResourceEx(byte[] bits, uint size, [MarshalAs(UnmanagedType.Bool)] bool icon, uint version, int width, int height, uint flags);

        [DllImport("shell32.dll")]
        public static extern int Shell_NotifyIconGetRect(ref NotifyIconIdentifier identifier, out Rect32 rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetCursorPos(out Point32 point);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetricsForDpi(int index, uint dpi);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        [StructLayout(LayoutKind.Sequential)]
        public struct NotifyIconIdentifier
        {
            public uint Size;
            public IntPtr Window;
            public uint Id;
            public Guid Item;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Rect32
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Point32
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct NotifyIconData
        {
            public uint Size;
            public IntPtr Window;
            public uint Id;
            public uint Flags;
            public uint CallbackMessage;
            public IntPtr Icon;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Tip;

            public uint State;
            public uint StateMask;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string Info;

            public uint TimeoutOrVersion;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string InfoTitle;

            public uint InfoFlags;
            public Guid Item;
            public IntPtr BalloonIcon;
        }
    }
}
