using System.Collections.Concurrent;
using System.Management;
using System.Runtime.InteropServices;

namespace OpenDisplay.Native;

/// <summary>
/// Display brightness, 0…1. A monitor is asked over DDC/CI (its VCP brightness control, 0x10);
/// the built-in panel goes through WMI, the same way Windows' own brightness slider does.
/// Every call talks to the hardware and can take tens of milliseconds, so none of it may run on
/// the UI thread. Nothing here throws: a display that doesn't answer reads as null.
/// </summary>
public static class Brightness
{
    /// <summary>The brightness now, or null when the display has none Open Display can change.</summary>
    public static double? Read(WinDisplay d)
    {
        if (!d.IsActive || d.GdiName.Length == 0) return null;
        try
        {
            lock (Gate(d)) return d.IsBuiltIn ? ReadPanel(d) : ReadMonitor(d);
        }
        catch (Exception e)
        {
            Log.Write($"brightness {d.Name}: {e.Message}");
            return null;
        }
    }

    /// <summary>Sets the brightness. False when the display didn't take it.</summary>
    public static bool Write(WinDisplay d, double level)
    {
        if (!d.IsActive || d.GdiName.Length == 0) return false;
        level = Math.Clamp(level, 0, 1);
        try
        {
            lock (Gate(d)) return d.IsBuiltIn ? WritePanel(d, level) : WriteMonitor(d, level);
        }
        catch (Exception e)
        {
            Log.Write($"set brightness {d.Name}: {e.Message}");
            return false;
        }
    }

    /// <summary>One conversation at a time with each display: DDC/CI can't take two at once.</summary>
    private static readonly ConcurrentDictionary<string, object> Gates = new();

    private static object Gate(WinDisplay d) => Gates.GetOrAdd(d.Id, _ => new object());

    // MARK: Monitors (DDC/CI through dxva2)

    private const byte VcpBrightness = 0x10;

    /// <summary>Each monitor's top brightness value, so a change doesn't have to ask for it first.</summary>
    private static readonly ConcurrentDictionary<string, uint> MaxValue = new();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor
    {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int cbSize;
        public Rect32 rcMonitor;
        public Rect32 rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfoEx info);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool DestroyPhysicalMonitors(uint count, PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr monitor, byte code, out uint type, out uint current, out uint maximum);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool SetVCPFeature(IntPtr monitor, byte code, uint value);

    /// <summary>The HMONITOR whose device is the display's GDI source (\\.\DISPLAY1).</summary>
    private static IntPtr FindMonitor(string gdiName)
    {
        IntPtr found = IntPtr.Zero;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new MonitorInfoEx { cbSize = Marshal.SizeOf<MonitorInfoEx>(), szDevice = "" };
            if (!GetMonitorInfoW(monitor, ref info) || !string.Equals(info.szDevice, gdiName, StringComparison.OrdinalIgnoreCase))
                return true;
            found = monitor;
            return false;                                  // found it: stop
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>The physical monitors showing a display (more than one only while mirrored). Close them with <see cref="Close"/>.</summary>
    private static PhysicalMonitor[] Open(WinDisplay d)
    {
        var monitor = FindMonitor(d.GdiName);
        if (monitor == IntPtr.Zero || !GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out uint count) || count == 0) return [];
        var monitors = new PhysicalMonitor[count];
        return GetPhysicalMonitorsFromHMONITOR(monitor, count, monitors) ? monitors : [];
    }

    private static void Close(PhysicalMonitor[] monitors)
    {
        if (monitors.Length > 0) DestroyPhysicalMonitors((uint)monitors.Length, monitors);
    }

    /// <summary>(current, maximum) of the monitor's brightness control. Monitors miss a message now and then, so it asks twice.</summary>
    private static (uint Current, uint Max)? Query(IntPtr handle)
    {
        for (int attempt = 0; attempt < 2; attempt++)
            if (GetVCPFeatureAndVCPFeatureReply(handle, VcpBrightness, out _, out uint current, out uint max) && max > 0)
                return (current, max);
        return null;
    }

    /// <summary>The control runs from 0 to the monitor's own maximum (often 100); this scales it to 0…1.</summary>
    private static double? ReadMonitor(WinDisplay d)
    {
        var monitors = Open(d);
        try
        {
            foreach (var m in monitors)
            {
                if (Query(m.Handle) is not { } value) continue;
                MaxValue[d.Id] = value.Max;
                return Math.Clamp((double)value.Current / value.Max, 0, 1);
            }
            return null;
        }
        finally
        {
            Close(monitors);
        }
    }

    private static bool WriteMonitor(WinDisplay d, double level)
    {
        var monitors = Open(d);
        try
        {
            bool ok = false;
            foreach (var m in monitors)
            {
                uint max = MaxValue.TryGetValue(d.Id, out var known) ? known : Query(m.Handle)?.Max ?? 0;
                if (max == 0) continue;
                MaxValue[d.Id] = max;
                ok |= SetVCPFeature(m.Handle, VcpBrightness, (uint)Math.Round(level * max));
            }
            return ok;
        }
        finally
        {
            Close(monitors);
        }
    }

    // MARK: The built-in panel (WMI)

    /// <summary>
    /// The WMI instance for the display: its InstanceName ("DISPLAY\BOE0867\4&amp;…&amp;UID8388688_0")
    /// holds the display's id with backslashes. A laptop has one panel, so the first one will do otherwise.
    /// </summary>
    private static T? Pick<T>(IEnumerable<T> instances, WinDisplay d) where T : ManagementBaseObject
    {
        var list = instances.ToList();
        string key = d.Id.Replace('#', '\\');
        return list.FirstOrDefault(o => o["InstanceName"] is string name && name.Contains(key, StringComparison.OrdinalIgnoreCase))
               ?? list.FirstOrDefault();
    }

    private static double? ReadPanel(WinDisplay d)
    {
        using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT InstanceName, CurrentBrightness FROM WmiMonitorBrightness");
        using var results = searcher.Get();
        var panel = Pick(results.Cast<ManagementBaseObject>(), d);
        if (panel?["CurrentBrightness"] is not { } value) return null;
        return Math.Clamp(Convert.ToDouble(value) / 100, 0, 1);
    }

    private static bool WritePanel(WinDisplay d, double level)
    {
        using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
        using var results = searcher.Get();
        if (Pick(results.Cast<ManagementObject>(), d) is not { } panel) return false;
        // WmiSetBrightness(Timeout in seconds, Brightness in percent).
        panel.InvokeMethod("WmiSetBrightness", new object[] { 1u, (byte)Math.Round(level * 100) });
        return true;
    }
}

/// <summary>
/// Sends brightness changes in the background. While a slider drags, values arrive faster than
/// a display takes them; each display gets only the newest one, as soon as it's free.
/// </summary>
public sealed class BrightnessWriter
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (WinDisplay Display, double Level)> _waiting = new();
    private readonly HashSet<string> _sending = new();
    private readonly HashSet<string> _failing = new();

    public void Set(WinDisplay d, double level)
    {
        lock (_gate)
        {
            _waiting[d.Id] = (d, level);
            if (!_sending.Add(d.Id)) return;               // already sending to this display: it picks this up next
        }
        _ = Task.Run(() => Send(d.Id));
    }

    private void Send(string id)
    {
        while (true)
        {
            (WinDisplay Display, double Level) next;
            lock (_gate)
            {
                if (!_waiting.Remove(id, out next))
                {
                    _sending.Remove(id);
                    return;
                }
            }
            bool ok = Brightness.Write(next.Display, next.Level);
            lock (_gate)
            {
                // Logged once when a display stops taking it, not for every step of a drag.
                if (ok) _failing.Remove(id);
                else if (_failing.Add(id)) Log.Write($"set brightness {next.Display.Name}: the display didn't take it");
            }
        }
    }
}
