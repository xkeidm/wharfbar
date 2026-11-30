using System.Runtime.InteropServices;
using System.Text;
using WharfBeing.Services;

namespace WharfBeing.Native;

/// <summary>
/// Own tray icon through Shell_NotifyIcon + a message-only window. WPF-UI has no NotifyIcon, and
/// this avoids an extra package: one icon, three click events, balloon notifications, and the
/// TaskbarCreated re-add after an Explorer restart.
/// </summary>
internal sealed class TrayIconHost : IDisposable
{
    private const int WmApp = 0x8000;
    private const int CallbackMessage = WmApp + 1;
    private const int WmContextMenu = 0x007B;
    private const int WmNull = 0x0000;

    private const uint NimAdd = 0;
    private const uint NimModify = 1;
    private const uint NimDelete = 2;
    private const uint NimSetVersion = 4;

    private const uint NifMessage = 0x01;
    private const uint NifIcon = 0x02;
    private const uint NifTip = 0x04;
    private const uint NifInfo = 0x10;
    private const uint NifShowTip = 0x80;

    private const uint NiifInfo = 0x01;
    private const uint NiifWarning = 0x02;
    private const uint NiifError = 0x03;
    private const uint NiifNoSound = 0x10;

    private const int NinSelect = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int Size;
        public IntPtr Hwnd;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public IntPtr HIcon;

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
        public Guid ItemGuid;
        public IntPtr BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClass
    {
        public uint Style;
        public IntPtr WndProc;
        public int ClsExtra;
        public int WndExtra;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr Background;
        public string? MenuName;
        public string? ClassName;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint message, ref NotifyIconData data);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern ushort RegisterClassW(ref WndClass wndClass);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(
        uint exStyle,
        string className,
        string? windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        IntPtr parent,
        IntPtr menu,
        IntPtr instance,
        IntPtr param);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string name);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string file, int index, out IntPtr large, out IntPtr small, uint count);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private readonly WndProcDelegate _wndProc;
    private readonly uint _taskbarCreatedMessage;
    private readonly string _className;
    private readonly uint _id = 1;
    private IntPtr _hwnd;
    private IntPtr _iconSmall;
    private IntPtr _iconLarge;
    private bool _added;
    private string _tip = "WharfBeing";

    internal event Action? LeftClick;
    internal event Action? DoubleClick;
    internal event Action<CursorPoint>? RightClick;

    internal readonly record struct CursorPoint(int X, int Y);

    internal TrayIconHost(string tooltip)
    {
        _tip = tooltip;
        _className = $"WharfBeing.Tray.{Guid.NewGuid():N}";
        _wndProc = WindowProc;
        _taskbarCreatedMessage = RegisterWindowMessageW("TaskbarCreated");

        // The main module handle (single-file safe); Marshal.GetHINSTANCE(Module) returns -1 for
        // assemblies embedded in a single-file bundle.
        IntPtr instance = GetModuleHandleW(null);
        var wc = new WndClass
        {
            ClassName = _className,
            WndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            Instance = instance,
        };

        if (RegisterClassW(ref wc) == 0)
        {
            CrashLog.WriteLine("tray: RegisterClass failed " + Marshal.GetLastWin32Error());
        }

        _hwnd = CreateWindowExW(0, _className, "WharfBeing", 0, 0, 0, 0, 0, new IntPtr(-3), IntPtr.Zero, wc.Instance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero)
        {
            CrashLog.WriteLine("tray: CreateWindowEx failed " + Marshal.GetLastWin32Error());
            return;
        }

        string exe = Environment.ProcessPath ?? string.Empty;
        if (!string.IsNullOrEmpty(exe))
        {
            _ = ExtractIconExW(exe, 0, out _iconLarge, out _iconSmall, 1);
        }

        Add();
    }

    internal IntPtr Handle => _hwnd;

    internal bool IsAdded => _added;

    internal void Add()
    {
        if (_hwnd == IntPtr.Zero || _added)
        {
            return;
        }

        var data = CreateData();
        data.Flags = NifMessage | NifIcon | NifTip | NifShowTip;
        data.HIcon = _iconSmall != IntPtr.Zero ? _iconSmall : _iconLarge;
        data.CallbackMessage = CallbackMessage;
        data.Tip = Truncate(_tip, 127);

        if (Shell_NotifyIconW(NimAdd, ref data))
        {
            _added = true;
            var version = CreateData();
            version.TimeoutOrVersion = 4;
            _ = Shell_NotifyIconW(NimSetVersion, ref version);
        }
    }

    internal void Readd()
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        _added = false;
        Add();
    }

    internal void SetTooltip(string text)
    {
        _tip = text;
        if (!_added)
        {
            return;
        }

        var data = CreateData();
        data.Flags = NifTip | NifShowTip;
        data.Tip = Truncate(text, 127);
        _ = Shell_NotifyIconW(NimModify, ref data);
    }

    internal void ShowBalloon(string title, string body, bool warning = false)
    {
        if (!_added)
        {
            Add();
            if (!_added)
            {
                return;
            }
        }

        var data = CreateData();
        data.Flags = NifInfo;
        data.InfoTitle = Truncate(title, 63);
        data.Info = Truncate(body, 255);
        data.InfoFlags = warning ? NiifWarning : NiifInfo;
        _ = Shell_NotifyIconW(NimModify, ref data);
    }

    private NotifyIconData CreateData() => new()
    {
        Size = Marshal.SizeOf<NotifyIconData>(),
        Hwnd = _hwnd,
        Id = _id,
        Tip = string.Empty,
        Info = string.Empty,
        InfoTitle = string.Empty,
    };

    private IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == _taskbarCreatedMessage && _taskbarCreatedMessage != 0)
        {
            _added = false;
            Add();
            return IntPtr.Zero;
        }

        if (msg == CallbackMessage)
        {
            // NOTIFYICON_VERSION_4 packs the event into the low word and the icon id into the high word.
            uint evt = (uint)((long)lParam & 0xFFFF);
            switch (evt)
            {
                case 0x0201: // WM_LBUTTONDOWN keeps the shell from eating the click
                case 0x0202: // WM_LBUTTONUP
                case NinSelect:
                    LeftClick?.Invoke();
                    return IntPtr.Zero;
                case 0x0203: // WM_LBUTTONDBLCLK
                    DoubleClick?.Invoke();
                    return IntPtr.Zero;
                case 0x0204: // WM_RBUTTONDOWN
                case 0x0205: // WM_RBUTTONUP
                case WmContextMenu:
                    _ = GetCursorPos(out Point point);
                    if (!GetCursorPos(out point))
                    {
                        point = default;
                    }

                    // Required so a WPF ContextMenu placed at the cursor dismisses on outside click.
                    _ = SetForegroundWindow(hWnd);
                    RightClick?.Invoke(new CursorPoint(point.X, point.Y));
                    return IntPtr.Zero;
            }

            return IntPtr.Zero;
        }

        if (msg == WmNull)
        {
            return IntPtr.Zero;
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private static string Truncate(string value, int max)
        => string.IsNullOrEmpty(value) ? string.Empty : value.Length <= max ? value : value[..max];

    public void Dispose()
    {
        if (_added)
        {
            var data = CreateData();
            _ = Shell_NotifyIconW(NimDelete, ref data);
            _added = false;
        }

        if (_hwnd != IntPtr.Zero)
        {
            _ = DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }

        if (_iconSmall != IntPtr.Zero)
        {
            _ = DestroyIcon(_iconSmall);
            _iconSmall = IntPtr.Zero;
        }

        if (_iconLarge != IntPtr.Zero)
        {
            _ = DestroyIcon(_iconLarge);
            _iconLarge = IntPtr.Zero;
        }
    }
}
