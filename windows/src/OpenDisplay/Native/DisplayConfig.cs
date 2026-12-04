using System.Runtime.InteropServices;
using Microsoft.Win32;
using OpenDisplay.Core;

namespace OpenDisplay.Native;

/// <summary>One display Windows knows about: an active path, or an inactive built-in panel.</summary>
public sealed record WinDisplay(
    string Id,                 // stable: the monitor's device instance (e.g. "AUS27A1#5&1a2b&0&UID4353")
    string Name,
    bool IsBuiltIn,
    bool IsActive,
    string GdiName,            // \\.\DISPLAY1 (empty while inactive)
    Luid AdapterId,
    uint SourceId,
    string DevicePath,         // \\?\DISPLAY#... used by colour management
    Edid? Edid);

/// <summary>Windows 11's Dynamic refresh rate for a display that can use it: whether it's on, and the rate it goes up to.</summary>
public readonly record struct DynamicRefresh(bool On, int UpToHz);

[StructLayout(LayoutKind.Sequential)]
public struct Luid
{
    public uint LowPart;
    public int HighPart;
}

/// <summary>
/// Display configuration through the documented Win32 calls (QueryDisplayConfig,
/// SetDisplayConfig, ChangeDisplaySettingsEx) plus the display-scale calls Settings uses.
/// </summary>
public static class DisplayConfig
{
    // MARK: Structures (wingdi.h)

    [StructLayout(LayoutKind.Sequential)]
    private struct PathSourceInfo { public Luid adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rational { public uint Numerator; public uint Denominator; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathTargetInfo
    {
        public Luid adapterId; public uint id; public uint modeInfoIdx; public uint outputTechnology; public uint rotation;
        public uint scaling; public Rational refreshRate; public uint scanLineOrdering; public int targetAvailable; public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathInfo { public PathSourceInfo sourceInfo; public PathTargetInfo targetInfo; public uint flags; }

    /// <summary>DISPLAYCONFIG_MODE_INFO. For a target mode, the video signal starts at byte 16; its vSyncFreq is the rate the display is driven at.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct ModeInfo
    {
        [FieldOffset(0)] public uint infoType;
        [FieldOffset(4)] public uint id;
        [FieldOffset(8)] public Luid adapterId;
        [FieldOffset(32)] public Rational vSyncFreq;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header { public int type; public uint size; public Luid adapterId; public uint id; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SourceName
    {
        public Header header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TargetName
    {
        public Header header; public uint flags; public uint outputTechnology; public ushort edidManufactureId;
        public ushort edidProductCodeId; public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
    }

    /// <summary>The display scale, relative to the recommended step (undocumented, used by Settings).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct GetScale { public Header header; public int min; public int cur; public int max; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SetScale { public Header header; public int rel; }

    /// <summary>DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2 (Windows 11 24H2 and later).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct AdvancedColorInfo2 { public Header header; public uint value; public uint colorEncoding; public uint bitsPerColorChannel; public uint activeColorMode; }

    /// <summary>DISPLAYCONFIG_SET_WCG_STATE: Windows' automatic colour management switch.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct SetWcgState { public Header header; public uint value; }

    private const uint QdcAllPaths = 1, QdcOnlyActive = 2;
    private const uint PathActive = 1;
    private const int GetSourceName = 1, GetTargetName = 2, GetAdvancedColorInfo2 = 15, SetWcg = 17;
    private const int GetDpi = -3, SetDpi = -4;
    private const uint SdcTopologyExtend = 0x4, SdcTopologyExternal = 0x8, SdcApply = 0x80;
    private const uint TechInternal = 0x80000000, TechLvds = 6, TechDisplayPortEmbedded = 11, TechUdiEmbedded = 13;

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] PathInfo[] paths, ref uint numModes, [Out] ModeInfo[] modes, IntPtr topology);
    [DllImport("user32.dll")] private static extern int SetDisplayConfig(uint numPaths, IntPtr paths, uint numModes, IntPtr modes, uint flags);
    [DllImport("user32.dll", EntryPoint = "SetDisplayConfig")] private static extern int SetDisplayConfig(uint numPaths, [In] PathInfo[] paths, uint numModes, [In] ModeInfo[] modes, uint flags);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int Get(ref SourceName r);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int Get(ref TargetName r);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int Get(ref GetScale r);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int Get(ref AdvancedColorInfo2 r);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigSetDeviceInfo")] private static extern int Set(ref SetScale r);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigSetDeviceInfo")] private static extern int Set(ref SetWcgState r);

    private static Header H<T>(int type, Luid adapter, uint id) where T : struct =>
        new() { type = type, size = (uint)Marshal.SizeOf<T>(), adapterId = adapter, id = id };

    private static PathInfo[] Paths(uint flags) => Query(flags)?.Paths ?? [];

    private static (PathInfo[] Paths, ModeInfo[] Modes)? Query(uint flags)
    {
        if (GetDisplayConfigBufferSizes(flags, out var n, out var m) != 0) return null;
        var paths = new PathInfo[n];
        var modes = new ModeInfo[m];
        if (QueryDisplayConfig(flags, ref n, paths, ref m, modes, IntPtr.Zero) != 0) return null;
        return (paths[..(int)n], modes[..(int)m]);
    }

    /// <summary>Laptop panels connect over eDP, LVDS or (rarely) UDI, or the driver just says "internal".</summary>
    private static bool IsInternal(uint tech) =>
        tech == TechInternal || tech == TechLvds || tech == TechDisplayPortEmbedded || tech == TechUdiEmbedded;

    // MARK: Displays

    /// <summary>Active displays, plus the built-in panel while it's switched off.</summary>
    public static List<WinDisplay> List()
    {
        var result = new List<WinDisplay>();
        foreach (var p in Paths(QdcOnlyActive)) result.Add(Describe(p, active: true));
        if (!result.Any(d => d.IsBuiltIn))
        {
            // An available but inactive internal target is the switched-off built-in panel.
            var off = Paths(QdcAllPaths).FirstOrDefault(p => (p.flags & PathActive) == 0 && p.targetInfo.targetAvailable != 0
                                                              && IsInternal(p.targetInfo.outputTechnology));
            if (off.targetInfo.targetAvailable != 0) result.Add(Describe(off, active: false));
        }
        return result;
    }

    private static WinDisplay Describe(PathInfo p, bool active)
    {
        var target = new TargetName { header = H<TargetName>(GetTargetName, p.targetInfo.adapterId, p.targetInfo.id) };
        Get(ref target);
        var source = new SourceName { header = H<SourceName>(GetSourceName, p.sourceInfo.adapterId, p.sourceInfo.id) };
        string gdi = active && Get(ref source) == 0 ? source.viewGdiDeviceName : "";
        bool builtIn = IsInternal(target.outputTechnology) || IsInternal(p.targetInfo.outputTechnology);
        var edid = ReadEdid(target.monitorDevicePath);
        string name = !string.IsNullOrWhiteSpace(target.monitorFriendlyDeviceName) ? target.monitorFriendlyDeviceName
            : edid?.Name ?? (builtIn ? "Built-in display" : "Display");
        return new WinDisplay(InstanceId(target.monitorDevicePath) ?? $"{p.targetInfo.adapterId.LowPart}-{p.targetInfo.id}",
                              name, builtIn, active, gdi, p.sourceInfo.adapterId, p.sourceInfo.id, target.monitorDevicePath, edid);
    }

    /// <summary>"\\?\DISPLAY#AUS27A1#5&amp;1a2b&amp;0&amp;UID4353#{guid}" → "AUS27A1#5&amp;1a2b&amp;0&amp;UID4353".</summary>
    private static string? InstanceId(string devicePath)
    {
        var parts = devicePath.Split('#');
        return parts.Length >= 3 ? $"{parts[1]}#{parts[2]}" : null;
    }

    private static Edid? ReadEdid(string devicePath)
    {
        var parts = devicePath.Split('#');
        if (parts.Length < 3) return null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{parts[1]}\{parts[2]}\Device Parameters");
            return key?.GetValue("EDID") is byte[] bytes ? Edid.Parse(bytes) : null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    // MARK: Built-in display

    /// <summary>Like Win+P: "Second screen only" turns the built-in off, "Extend" brings it back.</summary>
    public static bool SetBuiltInEnabled(bool on) =>
        SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, SdcApply | (on ? SdcTopologyExtend : SdcTopologyExternal)) == 0;

    // MARK: Scale

    /// <summary>(current %, recommended %, allowed %) or null when Windows doesn't report it.</summary>
    public static (int Current, int Recommended, IReadOnlyList<int> Allowed)? GetScaleInfo(WinDisplay d)
    {
        var req = new GetScale { header = H<GetScale>(GetDpi, d.AdapterId, d.SourceId) };
        if (Get(ref req) != 0) return null;
        int rec = -req.min;
        var steps = ModeModel.ScaleSteps;
        int Clamp(int i) => Math.Clamp(i, 0, steps.Length - 1);
        if (rec < 0 || rec >= steps.Length) return null;
        return (steps[Clamp(rec + req.cur)], steps[rec], ModeModel.AllowedScales(steps[rec], rec - Clamp(rec + req.min), Clamp(rec + req.max) - rec));
    }

    public static bool SetScalePercent(WinDisplay d, int percent)
    {
        var info = GetScaleInfo(d);
        int target = Array.IndexOf(ModeModel.ScaleSteps, percent);
        int rec = info is null ? -1 : Array.IndexOf(ModeModel.ScaleSteps, info.Value.Recommended);
        if (target < 0 || rec < 0) return false;
        var req = new SetScale { header = H<SetScale>(SetDpi, d.AdapterId, d.SourceId), rel = target - rec };
        return Set(ref req) == 0;
    }

    // MARK: Automatic colour management (Windows 11 24H2+)

    /// <summary>(supported, on) for Windows' automatic colour management, or null on older Windows.</summary>
    public static (bool Supported, bool On)? GetAutoColor(WinDisplay d)
    {
        var req = new AdvancedColorInfo2 { header = H<AdvancedColorInfo2>(GetAdvancedColorInfo2, d.AdapterId, TargetId(d)) };
        if (Get(ref req) != 0) return null;
        bool supported = (req.value & (1u << 6)) != 0;   // wideColorSupported
        bool on = (req.value & (1u << 7)) != 0;          // wideColorUserEnabled
        return (supported, on);
    }

    public static bool SetAutoColor(WinDisplay d, bool on)
    {
        var req = new SetWcgState { header = H<SetWcgState>(SetWcg, d.AdapterId, TargetId(d)), value = on ? 1u : 0u };
        return Set(ref req) == 0;
    }

    /// <summary>Advanced-colour calls take the target id, which the active path pairs with the source.</summary>
    private static uint TargetId(WinDisplay d) =>
        Paths(QdcOnlyActive).Where(p => SamePath(p, d)).Select(p => p.targetInfo.id).FirstOrDefault();

    // MARK: Dynamic refresh rate (Windows 11)

    // Documented in wingdi.h and winuser.h; older SDKs don't have them.
    private const uint QdcVirtualModeAware = 0x10, QdcVirtualRefreshRateAware = 0x40;
    private const uint SdcUseSuppliedDisplayConfig = 0x20, SdcValidate = 0x40, SdcSaveToDatabase = 0x200,
                       SdcVirtualModeAware = 0x8000, SdcVirtualRefreshRateAware = 0x20000;
    private const uint PathSupportVirtualMode = 0x8, PathBoostRefreshRate = 0x10;
    private const uint ModeTarget = 2;
    /// <summary>Windows offers Dynamic refresh rate from 120 Hz, and goes down to 60 Hz.</summary>
    private const int DynamicFromHz = 120, DynamicLowHz = 60;

    private static bool SamePath(PathInfo p, WinDisplay d) =>
        p.sourceInfo.id == d.SourceId && p.sourceInfo.adapterId.LowPart == d.AdapterId.LowPart
        && p.sourceInfo.adapterId.HighPart == d.AdapterId.HighPart;

    /// <summary>
    /// Dynamic refresh rate for a display, or null when it can't use it: Windows 10, a rate under
    /// 120 Hz, or a display or driver that turns it down. Asks Windows to check the change
    /// (SDC_VALIDATE) without making it.
    /// </summary>
    public static DynamicRefresh? GetDynamicRefresh(WinDisplay d)
    {
        if (!d.IsActive || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return null;
        if (Query(QdcOnlyActive | QdcVirtualModeAware | QdcVirtualRefreshRateAware) is not { } config) return null;
        int i = Array.FindIndex(config.Paths, p => SamePath(p, d));
        if (i < 0 || DrivenAt(config, i) is not { } driven) return null;
        int hz = Hz(driven);
        if (hz < DynamicFromHz) return null;
        bool on = (config.Paths[i].flags & PathBoostRefreshRate) != 0;
        if (!on && SetBoost(config, i, true, driven, SdcValidate) != 0) return null;
        return new DynamicRefresh(on, hz);
    }

    /// <summary>Turns Dynamic refresh rate on or off, as Windows Settings' switch does. The display keeps its mode.</summary>
    public static bool SetDynamicRefresh(WinDisplay d, bool on)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return false;
        if (Query(QdcOnlyActive | QdcVirtualModeAware | QdcVirtualRefreshRateAware) is not { } config) return false;
        int i = Array.FindIndex(config.Paths, p => SamePath(p, d));
        if (i < 0 || DrivenAt(config, i) is not { } driven) return false;
        if (SetBoost(config, i, on, driven, SdcValidate) != 0) return false;
        return SetBoost(config, i, on, driven, SdcApply | SdcSaveToDatabase) == 0;
    }

    /// <summary>The rate the display is driven at: its target mode's vSyncFreq.</summary>
    private static Rational? DrivenAt((PathInfo[] Paths, ModeInfo[] Modes) config, int i)
    {
        var p = config.Paths[i];
        // With virtual modes the index holds two: the desktop image's (low 16 bits) and the target mode's (high 16 bits).
        uint index = (p.flags & PathSupportVirtualMode) != 0 ? p.targetInfo.modeInfoIdx >> 16 : p.targetInfo.modeInfoIdx;
        if (index >= config.Modes.Length || config.Modes[index].infoType != ModeTarget) return null;
        var rate = config.Modes[index].vSyncFreq;
        return rate.Denominator == 0 ? null : rate;
    }

    private static int Hz(Rational r) => (int)Math.Round((double)r.Numerator / r.Denominator);

    /// <summary>
    /// SetDisplayConfig with the path's boost flag set or cleared. While boosting, the path's
    /// refresh rate is the low rate and the target mode keeps the high one.
    /// </summary>
    private static int SetBoost((PathInfo[] Paths, ModeInfo[] Modes) config, int i, bool on, Rational driven, uint how)
    {
        var paths = (PathInfo[])config.Paths.Clone();
        paths[i].flags = on ? paths[i].flags | PathBoostRefreshRate : paths[i].flags & ~PathBoostRefreshRate;
        paths[i].targetInfo.refreshRate = on ? new Rational { Numerator = DynamicLowHz, Denominator = 1 } : driven;
        return SetDisplayConfig((uint)paths.Length, paths, (uint)config.Modes.Length, config.Modes,
                                how | SdcUseSuppliedDisplayConfig | SdcVirtualModeAware | SdcVirtualRefreshRateAware);
    }

    // MARK: Modes

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    private const int EnumCurrentSettings = -1;
    private const uint DmPelsWidth = 0x80000, DmPelsHeight = 0x100000, DmDisplayFrequency = 0x400000, CdsUpdateRegistry = 1;
    private const uint DmInterlaced = 0x2;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsW(string device, int mode, ref DevMode dm);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsExW(string device, ref DevMode dm, IntPtr hwnd, uint flags, IntPtr lParam);

    private static DevMode NewDevMode() => new() { dmSize = (ushort)Marshal.SizeOf<DevMode>(), dmDeviceName = "", dmFormName = "" };

    public static (DisplayMode? Current, List<DisplayMode> All) Modes(WinDisplay d)
    {
        var all = new List<DisplayMode>();
        if (d.GdiName.Length == 0) return (null, all);
        var dm = NewDevMode();
        for (int i = 0; EnumDisplaySettingsW(d.GdiName, i, ref dm); i++)
        {
            // Desktop colour depth, real refresh rates, no interlaced TV modes.
            if (dm.dmBitsPerPel >= 24 && dm.dmDisplayFrequency > 1 && (dm.dmDisplayFlags & DmInterlaced) == 0)
                all.Add(new DisplayMode((int)dm.dmPelsWidth, (int)dm.dmPelsHeight, (int)dm.dmDisplayFrequency));
            dm = NewDevMode();
        }
        dm = NewDevMode();
        DisplayMode? current = EnumDisplaySettingsW(d.GdiName, EnumCurrentSettings, ref dm)
            ? new DisplayMode((int)dm.dmPelsWidth, (int)dm.dmPelsHeight, (int)dm.dmDisplayFrequency) : null;
        return (current, all);
    }

    public static bool SetMode(WinDisplay d, DisplayMode mode)
    {
        var dm = NewDevMode();
        if (!EnumDisplaySettingsW(d.GdiName, EnumCurrentSettings, ref dm)) return false;
        dm.dmPelsWidth = (uint)mode.Width;
        dm.dmPelsHeight = (uint)mode.Height;
        dm.dmDisplayFrequency = (uint)mode.RefreshHz;
        dm.dmFields = DmPelsWidth | DmPelsHeight | DmDisplayFrequency;
        return ChangeDisplaySettingsExW(d.GdiName, ref dm, IntPtr.Zero, CdsUpdateRegistry, IntPtr.Zero) == 0;
    }
}
