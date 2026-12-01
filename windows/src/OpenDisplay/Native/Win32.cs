using System.Runtime.InteropServices;

namespace OpenDisplay.Native;

[StructLayout(LayoutKind.Sequential)]
public struct Point32 { public int X; public int Y; }

[StructLayout(LayoutKind.Sequential)]
public struct Rect32 { public int Left; public int Top; public int Right; public int Bottom; }

/// <summary>The handful of user32, shcore and dwmapi calls the panel window needs.</summary>
public static class Win32
{
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point32 p);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point32 p, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private const uint MonitorDefaultToNearest = 2;
    private const int EffectiveDpi = 0;
    private const int DwmWindowCornerPreference = 33, DwmCornerRound = 2;

    /// <summary>The scale of the monitor at a screen point: 1.25 at 125%.</summary>
    public static double ScaleAt(int x, int y)
    {
        var monitor = MonitorFromPoint(new Point32 { X = x, Y = y }, MonitorDefaultToNearest);
        return GetDpiForMonitor(monitor, EffectiveDpi, out var dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1.0;
    }

    public static Point32 Cursor() => GetCursorPos(out var p) ? p : default;

    /// <summary>Windows 11 rounds a frameless window's corners only when asked. Windows 10 ignores it.</summary>
    public static void RoundCorners(IntPtr hwnd)
    {
        int round = DwmCornerRound;
        DwmSetWindowAttribute(hwnd, DwmWindowCornerPreference, ref round, sizeof(int));
    }
}

/// <summary>A small log in %LOCALAPPDATA%\Open Display\log.txt, for finding out what went wrong on someone's PC.</summary>
public static class Log
{
    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Open Display");

    private static readonly object Gate = new();

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                var path = Path.Combine(Folder, "log.txt");
                // Keep it small: start over once it passes 512 KB.
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Delete(path);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
