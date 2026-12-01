using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using OpenDisplay.Core;

namespace OpenDisplay.Native;

/// <summary>
/// Accurate color on Windows: build the same profile macOS builds from the display's EDID,
/// install it, make it the display's default, and turn on Windows' automatic colour
/// management so every app's colours are converted to the display (as ColorSync does).
/// </summary>
public static class ColorProfiles
{
    private const int ScopeCurrentUser = 1;          // WCS_PROFILE_MANAGEMENT_SCOPE_CURRENT_USER
    private const int ClassMonitor = 0x6D6E7472;      // 'mntr'

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool InstallColorProfileW(string? machine, string profilePath);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetColorDirectoryW(string? machine, StringBuilder buffer, ref uint size);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode)]
    private static extern int ColorProfileAddDisplayAssociation(int scope, string profileName, Luid adapterId, uint sourceId,
                                                                bool setAsDefault, bool associateAsAdvancedColor);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode)]
    private static extern int ColorProfileRemoveDisplayAssociation(int scope, string profileName, Luid adapterId, uint sourceId,
                                                                   bool dissociateAdvancedColor);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WcsAssociateColorProfileWithDevice(int scope, string profileName, string deviceName);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WcsDisassociateColorProfileFromDevice(int scope, string profileName, string deviceName);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WcsSetUsePerUserProfiles(string deviceName, int deviceClass, bool usePerUser);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WcsSetDefaultColorProfile(int scope, string deviceName, int type, int subType, uint profileId, string profileName);

    /// <summary>"VG27AQE5A (Open Display)": the profile's name, one per monitor model.</summary>
    public static string DisplayName(WinDisplay d) => $"{Sanitize(d.Edid?.Name ?? d.Name)} (Open Display)";

    public static string FileName(WinDisplay d) => DisplayName(d) + ".icc";

    private static string Sanitize(string s) =>
        string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();

    public static string ColorDirectory()
    {
        uint size = 520;
        var sb = new StringBuilder((int)size);
        return GetColorDirectoryW(null, sb, ref size) ? sb.ToString()
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "spool", "drivers", "color");
    }

    public static bool IsInstalled(WinDisplay d) => File.Exists(Path.Combine(ColorDirectory(), FileName(d)));

    /// <summary>Writes the profile to the app's folder; returns its path.</summary>
    public static string? Write(WinDisplay d)
    {
        if (d.Edid is null) return null;
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Open Display", "Profiles");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, FileName(d));
        File.WriteAllBytes(path, DisplayProfile.Build(d.Edid, d.Edid.Name ?? d.Name));
        return path;
    }

    /// <summary>
    /// Copies a profile into Windows' colour folder. That folder needs administrator rights,
    /// so Open Display runs a copy of itself elevated for this one step (one UAC prompt).
    /// </summary>
    public static bool Install(string profilePath)
    {
        if (InstallColorProfileW(null, profilePath)) return true;
        try
        {
            var exe = Environment.ProcessPath!;
            using var p = Process.Start(new ProcessStartInfo(exe, $"--install-profile \"{profilePath}\"")
            {
                UseShellExecute = true,
                Verb = "runas",
            });
            // ExitCode throws while the process still runs, so a prompt left open counts as a no.
            return p is not null && p.WaitForExit(60_000) && p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;   // the person said no to the UAC prompt
        }
    }

    /// <summary>Runs inside the elevated copy: install one of Open Display's own profiles and exit.</summary>
    public static int InstallElevated(string profilePath)
    {
        // Only profiles Open Display wrote: an .icc file in its Profiles folder.
        var full = Path.GetFullPath(profilePath);
        bool ours = Path.GetExtension(full).Equals(".icc", StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(Path.GetDirectoryName(full)) == "Profiles"
                    && File.Exists(full);
        return ours && InstallColorProfileW(null, full) ? 0 : 1;
    }

    /// <summary>Makes the installed profile this display's default, for the current user.</summary>
    public static bool MakeDefault(WinDisplay d)
    {
        var name = FileName(d);
        try
        {
            if (ColorProfileAddDisplayAssociation(ScopeCurrentUser, name, d.AdapterId, d.SourceId, true, false) >= 0) return true;
        }
        catch (EntryPointNotFoundException)
        {
            // Older Windows 10: fall back to the device-name calls below.
        }
        return WcsSetUsePerUserProfiles(d.DevicePath, ClassMonitor, true)
            && WcsAssociateColorProfileWithDevice(ScopeCurrentUser, name, d.DevicePath)
            && WcsSetDefaultColorProfile(ScopeCurrentUser, d.DevicePath, 0 /* CPT_ICC */, 4 /* CPST_NONE */, 0, name);
    }

    /// <summary>
    /// Stops using Open Display's profile for this display, so Windows goes back to the
    /// display's other profiles, and turns automatic color management back off.
    /// </summary>
    public static void Remove(WinDisplay d)
    {
        var name = FileName(d);
        try
        {
            ColorProfileRemoveDisplayAssociation(ScopeCurrentUser, name, d.AdapterId, d.SourceId, false);
        }
        catch (EntryPointNotFoundException)
        {
            WcsDisassociateColorProfileFromDevice(ScopeCurrentUser, name, d.DevicePath);
        }
        DisplayConfig.SetAutoColor(d, false);
    }

    /// <summary>
    /// Everything Accurate color needs: the profile built from the EDID, installed, made the
    /// display's default, and Windows' automatic color management on. Installing can ask for
    /// permission, so only a click does that (<paramref name="allowInstall"/>).
    /// </summary>
    public static ColorState Apply(WinDisplay d, bool allowInstall)
    {
        if (d.Edid is null) return new(ColorKind.Unavailable, "This display doesn’t report its colors");
        if (!IsInstalled(d))
        {
            if (!allowInstall) return new(ColorKind.NeedsSetup, "Needs a one-time setup");
            var path = Write(d);
            if (path is null || !Install(path)) return new(ColorKind.Failed, "Couldn’t install the profile");
        }
        if (!MakeDefault(d)) return new(ColorKind.Failed, "Couldn’t make it this display’s profile");
        var acm = DisplayConfig.GetAutoColor(d);
        if (acm is null) return new(ColorKind.Partial, "Color-managed apps only. Every app needs Windows 11 24H2");
        if (!acm.Value.Supported) return new(ColorKind.Partial, "Color-managed apps only: the graphics driver can’t do more");
        if (!acm.Value.On && !DisplayConfig.SetAutoColor(d, true)) return new(ColorKind.Failed, "Windows didn’t turn on color management");
        return new(ColorKind.Applied);
    }
}
