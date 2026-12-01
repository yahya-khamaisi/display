using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace OpenDisplay.Native;

/// <summary>
/// The notification-area icon, through Shell_NotifyIcon on a hidden window of its own.
/// The same window hears the broadcasts Open Display cares about: display changes,
/// waking from sleep, the taskbar theme changing and Explorer restarting.
/// It lives on the UI thread, whose message loop delivers its messages.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    public enum Command { Open = 1, Settings = 2, Quit = 3 }

    /// <summary>Left click, or Enter/Space on the focused icon. Carries where it happened.</summary>
    public event Action<Point32>? Selected;
    public event Action<Command>? MenuChosen;
    public event Action? DisplaysChanged;
    public event Action? SessionEnding;

    private const uint IconId = 1;
    private const uint CallbackMessage = 0x8000 + 1;          // WM_APP + 1
    private const uint WmNull = 0x0000, WmEndSession = 0x0016, WmSettingChange = 0x001A,
                       WmContextMenu = 0x007B, WmDisplayChange = 0x007E, WmPowerBroadcast = 0x0218,
                       NinSelect = 0x0400, NinKeySelect = 0x0401;
    private const int PbtResumeAutomatic = 0x12, SpiSetWorkArea = 0x2F;
    private const uint NimAdd = 0, NimModify = 1, NimDelete = 2, NimSetVersion = 4, NotifyIconVersion4 = 4;
    private const uint NifMessage = 0x1, NifIcon = 0x2, NifTip = 0x4, NifShowTip = 0x80;

    private readonly WndProc _proc;                           // kept alive: Windows holds a pointer to it
    private readonly IntPtr _hwnd;
    private readonly uint _taskbarCreated;
    private readonly string _tip;
    private IntPtr _icon;
    private bool _lightTaskbar;
    private bool _disposed;

    /// <summary>Where the last click on the icon happened, for when the icon's own rectangle isn't known.</summary>
    public Point32 LastClick { get; private set; }

    public TrayIcon(string tip)
    {
        _tip = tip;
        _proc = OnMessage;
        var instance = GetModuleHandleW(null);
        var cls = new WndClassEx
        {
            cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = instance,
            lpszClassName = "OpenDisplay.Tray",
        };
        RegisterClassExW(ref cls);
        // A hidden top-level tool window, not a message-only one: those miss broadcasts.
        _hwnd = CreateWindowExW(0x80 /* WS_EX_TOOLWINDOW */, "OpenDisplay.Tray", "Open Display", 0x80000000 /* WS_POPUP */,
                                0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        AllowDarkMenus();
        LoadIcon();
        Add();
    }

    // MARK: The icon

    private NotifyIconData Data(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
        hWnd = _hwnd,
        uID = IconId,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = _tip,
        szInfo = "",
        szInfoTitle = "",
    };

    private void Add()
    {
        var data = Data(NifMessage | NifIcon | NifTip | NifShowTip);
        Shell_NotifyIconW(NimDelete, ref data);               // in case Explorer still has an old one
        if (!Shell_NotifyIconW(NimAdd, ref data)) Log.Write("tray: couldn't add the icon");
        data.uVersion = NotifyIconVersion4;
        Shell_NotifyIconW(NimSetVersion, ref data);
    }

    /// <summary>A white glyph on a dark taskbar, a black one on a light taskbar, at the taskbar's size.</summary>
    private void LoadIcon()
    {
        _lightTaskbar = TaskbarIsLight();
        var file = Path.Combine(AppContext.BaseDirectory, "Assets", _lightTaskbar ? "TrayBlack.ico" : "TrayWhite.ico");
        int size = GetSystemMetricsForDpi(49 /* SM_CXSMICON */, GetDpiForWindow(_hwnd));
        if (size <= 0) size = 16;
        var icon = LoadImageW(IntPtr.Zero, file, 1 /* IMAGE_ICON */, size, size, 0x10 /* LR_LOADFROMFILE */);
        if (icon == IntPtr.Zero) { Log.Write($"tray: couldn't load {file}"); return; }
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        _icon = icon;
    }

    private void UpdateIcon()
    {
        LoadIcon();
        var data = Data(NifIcon);
        Shell_NotifyIconW(NimModify, ref data);
    }

    private static bool TaskbarIsLight()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("SystemUsesLightTheme") is int v && v != 0;
    }

    /// <summary>The middle of the icon on screen, or the last click when Windows won't say (icon in the overflow).</summary>
    public Point32 Anchor()
    {
        var id = new NotifyIconIdentifier { cbSize = (uint)Marshal.SizeOf<NotifyIconIdentifier>(), hWnd = _hwnd, uID = IconId };
        if (Shell_NotifyIconGetRect(ref id, out var r) == 0 && r.Right > r.Left)
            return new Point32 { X = (r.Left + r.Right) / 2, Y = (r.Top + r.Bottom) / 2 };
        return LastClick is { X: 0, Y: 0 } ? Win32.Cursor() : LastClick;
    }

    // MARK: Messages

    private IntPtr OnMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == CallbackMessage)
            {
                // NOTIFYICON_VERSION_4: the event is in the low word of lParam, the point in wParam.
                uint ev = (uint)(lParam.ToInt64() & 0xFFFF);
                var at = new Point32 { X = (short)(wParam.ToInt64() & 0xFFFF), Y = (short)((wParam.ToInt64() >> 16) & 0xFFFF) };
                switch (ev)
                {
                    case NinSelect:
                    case NinKeySelect:
                        LastClick = at;
                        Selected?.Invoke(at);
                        break;
                    case WmContextMenu:
                        LastClick = at;
                        ShowMenu(at);
                        break;
                }
                return IntPtr.Zero;
            }
            if (msg == _taskbarCreated && _taskbarCreated != 0)
            {
                // Explorer restarted: the icon is gone until it's added again.
                UpdateIcon();
                Add();
                return IntPtr.Zero;
            }
            switch (msg)
            {
                case WmDisplayChange:
                    DisplaysChanged?.Invoke();
                    break;
                case WmPowerBroadcast when wParam.ToInt64() == PbtResumeAutomatic:
                    DisplaysChanged?.Invoke();
                    break;
                case WmSettingChange:
                    if (wParam.ToInt64() == SpiSetWorkArea) DisplaysChanged?.Invoke();
                    else if (lParam != IntPtr.Zero && Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet" && TaskbarIsLight() != _lightTaskbar)
                        UpdateIcon();
                    break;
                case WmEndSession when wParam != IntPtr.Zero:
                    SessionEnding?.Invoke();
                    break;
            }
        }
        catch (Exception e)
        {
            // Never let an exception cross back into Windows' message dispatch.
            Log.Write($"tray: {e}");
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void ShowMenu(Point32 at)
    {
        var menu = CreatePopupMenu();
        AppendMenuW(menu, 0, (UIntPtr)(uint)Command.Open, "Open Display");
        AppendMenuW(menu, 0, (UIntPtr)(uint)Command.Settings, "Settings");
        AppendMenuW(menu, 0x800 /* MF_SEPARATOR */, UIntPtr.Zero, null);
        AppendMenuW(menu, 0, (UIntPtr)(uint)Command.Quit, "Quit Open Display");
        SetMenuDefaultItem(menu, (uint)Command.Open, 0);
        // The menu only closes on an outside click if its window is in front.
        SetForegroundWindow(_hwnd);
        int chosen = TrackPopupMenuEx(menu, 0x100 /* TPM_RETURNCMD */ | 0x80 /* TPM_NONOTIFY */ | 0x2 /* TPM_RIGHTBUTTON */,
                                      at.X, at.Y, _hwnd, IntPtr.Zero);
        PostMessageW(_hwnd, WmNull, IntPtr.Zero, IntPtr.Zero);
        DestroyMenu(menu);
        if (chosen > 0) MenuChosen?.Invoke((Command)chosen);
    }

    /// <summary>
    /// Lets the right-click menu follow dark mode, as Explorer's own menus do. The call has no
    /// public name (uxtheme ordinal 135, Windows 10 1903 and later), so it's tried and skipped on failure.
    /// </summary>
    private static void AllowDarkMenus()
    {
        if (Environment.OSVersion.Version.Build < 18362) return;
        try
        {
            SetPreferredAppMode(1 /* AllowDark */);
            FlushMenuThemes();
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var data = Data(0);
        Shell_NotifyIconW(NimDelete, ref data);
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        DestroyWindow(_hwnd);
    }

    // MARK: Win32

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;                                  // shares its place with uTimeout
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NotifyIconIdentifier
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public Guid guidItem;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WndClassEx cls);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h,
                                                 IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImageW(IntPtr instance, string name, uint type, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr id, string? text);
    [DllImport("user32.dll")] private static extern bool SetMenuDefaultItem(IntPtr menu, uint item, uint byPosition);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint message, ref NotifyIconData data);
    [DllImport("shell32.dll")] private static extern int Shell_NotifyIconGetRect(ref NotifyIconIdentifier id, out Rect32 rect);
    [DllImport("uxtheme.dll", EntryPoint = "#135")] private static extern int SetPreferredAppMode(int mode);
    [DllImport("uxtheme.dll", EntryPoint = "#136")] private static extern void FlushMenuThemes();
}
