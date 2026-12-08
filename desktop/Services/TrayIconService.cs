using System.Runtime.InteropServices;

namespace WebGallery.Admin.Services;

/// <summary>
/// Zero-dependency native Win32 System Tray icon (Shell_NotifyIconW + comctl32 SetWindowSubclass)
/// with live status tooltip, Explorer restart recovery (TaskbarCreated), and native popup menu.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const uint WM_APP = 0x8000;
    private const uint WM_TRAYICON = WM_APP + 101;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_CONTEXTMENU = 0x007B;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;

    private const uint MF_STRING = 0x00000000;
    private const uint MF_SEPARATOR = 0x00000800;
    private const uint MF_GRAYED = 0x00000001;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_NONOTIFY = 0x0080;

    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x00000010;
    private const uint LR_DEFAULTSIZE = 0x00000040;

    private const uint CMD_OPEN_ADMIN = 1001;
    private const uint CMD_OPEN_GALLERY = 1002;
    private const uint CMD_TOGGLE_SERVER = 1003;
    private const uint CMD_RESTART_SERVER = 1004;
    private const uint CMD_EXIT = 1005;

    public static readonly uint ShowExistingWindowMessage = RegisterWindowMessage("WebGalleryAdmin_ShowExistingWindow");
    private static readonly uint TaskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

    private readonly IntPtr _hwnd;
    private readonly SubclassProc _subclassProc;
    private IntPtr _hIcon;
    private bool _added;
    private bool _disposed;
    private string _tooltip = "Web Gallery";

    public Func<bool> IsServerRunning { get; set; } = () => false;
    public event Action? OpenAdminRequested;
    public event Action? OpenGalleryRequested;
    public event Action? ToggleServerRequested;
    public event Action? RestartServerRequested;
    public event Action? ExitRequested;

    public TrayIconService(IntPtr hwnd, string iconPath)
    {
        _hwnd = hwnd;
        _subclassProc = WindowSubclassProc;

        if (File.Exists(iconPath))
            _hIcon = LoadImage(IntPtr.Zero, iconPath, IMAGE_ICON, 32, 32, LR_LOADFROMFILE);
        if (_hIcon == IntPtr.Zero)
            _hIcon = LoadIcon(IntPtr.Zero, new IntPtr(32512)); // IDI_APPLICATION fallback

        SetWindowSubclass(_hwnd, _subclassProc, new UIntPtr(1), UIntPtr.Zero);
        AddOrUpdate(add: true);
    }

    public void UpdateTooltip(string text)
    {
        _tooltip = text.Length > 120 ? text[..120] : text;
        if (_added && !_disposed)
            AddOrUpdate(add: false);
    }

    private void AddOrUpdate(bool add)
    {
        var data = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_TRAYICON,
            hIcon = _hIcon,
            szTip = _tooltip,
        };

        if (Shell_NotifyIcon(add ? NIM_ADD : NIM_MODIFY, ref data))
            _added = true;
    }

    private IntPtr WindowSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, UIntPtr dwRefData)
    {
        if (uMsg == ShowExistingWindowMessage && ShowExistingWindowMessage != 0)
        {
            OpenAdminRequested?.Invoke();
            return IntPtr.Zero;
        }

        if (uMsg == TaskbarCreatedMessage && TaskbarCreatedMessage != 0)
        {
            AddOrUpdate(add: true);
            return IntPtr.Zero;
        }

        if (uMsg == WM_TRAYICON)
        {
            var evt = (uint)(lParam.ToInt64() & 0xFFFF);
            if (evt is WM_LBUTTONUP or WM_LBUTTONDBLCLK)
            {
                OpenAdminRequested?.Invoke();
                return IntPtr.Zero;
            }
            if (evt is WM_RBUTTONUP or WM_CONTEXTMENU)
            {
                ShowContextMenu();
                return IntPtr.Zero;
            }
        }

        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            var running = IsServerRunning();
            AppendMenu(menu, MF_STRING, CMD_OPEN_ADMIN, "Open Web Gallery Admin");
            AppendMenu(menu, MF_STRING | (running ? 0u : MF_GRAYED), CMD_OPEN_GALLERY, "Open Gallery in Browser");
            AppendMenu(menu, MF_SEPARATOR, 0, null);
            AppendMenu(menu, MF_STRING, CMD_TOGGLE_SERVER, running ? "Stop Server" : "Start Server");
            AppendMenu(menu, MF_STRING | (running ? 0u : MF_GRAYED), CMD_RESTART_SERVER, "Restart Server");
            AppendMenu(menu, MF_SEPARATOR, 0, null);
            AppendMenu(menu, MF_STRING, CMD_EXIT, "Exit Web Gallery");
            SetMenuDefaultItem(menu, CMD_OPEN_ADMIN, 0);

            GetCursorPos(out var pt);
            SetForegroundWindow(_hwnd);
            var cmd = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY, pt.X, pt.Y, _hwnd, IntPtr.Zero);
            PostMessage(_hwnd, 0, IntPtr.Zero, IntPtr.Zero); // dismiss cleanly

            switch (cmd)
            {
                case CMD_OPEN_ADMIN: OpenAdminRequested?.Invoke(); break;
                case CMD_OPEN_GALLERY: OpenGalleryRequested?.Invoke(); break;
                case CMD_TOGGLE_SERVER: ToggleServerRequested?.Invoke(); break;
                case CMD_RESTART_SERVER: RestartServerRequested?.Invoke(); break;
                case CMD_EXIT: ExitRequested?.Invoke(); break;
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public static void BroadcastShowExistingWindow()
    {
        if (ShowExistingWindowMessage != 0)
            PostMessage(new IntPtr(0xFFFF), ShowExistingWindowMessage, IntPtr.Zero, IntPtr.Zero);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_added)
        {
            var data = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _hwnd,
                uID = 1,
            };
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _added = false;
        }

        RemoveWindowSubclass(_hwnd, _subclassProc, new UIntPtr(1));
        if (_hIcon != IntPtr.Zero)
        {
            DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }
    }

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, UIntPtr dwRefData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass, UIntPtr dwRefData);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImage(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, uint uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern bool SetMenuDefaultItem(IntPtr hMenu, uint uItem, uint fByPos);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
