using System.Runtime.InteropServices;
using System.Text;
using OpenDisplay.Core;
using OpenDisplay.Native;

namespace OpenDisplay;

/// <summary>
/// <c>OpenDisplay.exe --selftest</c> checks what the app sees, the same checks as the macOS
/// <c>--selftest</c>, without changing anything. The report goes to the terminal it was started
/// from and to %LOCALAPPDATA%\Open Display\self-test.txt. Exit code 0 when every check passes.
/// </summary>
public static class SelfTest
{
    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int processId);

    private sealed class Report
    {
        private readonly StringBuilder _text = new();
        public int Failures { get; private set; }

        public void Line(string text) => _text.AppendLine(text);

        public void Check(bool ok, string text)
        {
            Line((ok ? "PASS " : "FAIL ") + text);
            if (!ok) Failures++;
        }

        public override string ToString() => _text.ToString();
    }

    public static int Run()
    {
        var r = new Report();
        try
        {
            Check(r);
        }
        catch (Exception e)
        {
            r.Check(false, $"runs without an error: {e}");
        }
        r.Line("");
        r.Line(r.Failures == 0 ? "All checks passed." : $"{r.Failures} check(s) failed.");

        var path = Path.Combine(Log.Folder, "self-test.txt");
        try
        {
            Directory.CreateDirectory(Log.Folder);
            File.WriteAllText(path, r.ToString());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        // A WinExe has no console of its own; borrow the one it was started from, if any.
        if (AttachConsole(-1 /* ATTACH_PARENT_PROCESS */))
        {
            Console.WriteLine();
            Console.Write(r.ToString());
            Console.WriteLine($"Saved to {path}");
        }
        return r.Failures == 0 ? 0 : 1;
    }

    private static void Check(Report r)
    {
        var settings = AppSettings.Load(AppModel.SettingsPath);
        var displays = DisplayConfig.List();
        r.Line("Open Display self-test");
        r.Line($"Windows {Environment.OSVersion.Version} · {RuntimeInformation.ProcessArchitecture}");
        r.Check(displays.Any(d => d.IsActive), "at least one active display");
        r.Check(displays.Count(d => d.IsBuiltIn) <= 1, "at most one built-in display");

        foreach (var d in displays)
        {
            r.Line("");
            r.Line($"{d.Name}{(d.IsBuiltIn ? " (built-in)" : "")}{(d.IsActive ? "" : " · off")} · id {d.Id}");
            r.Line($"  device: {(d.GdiName.Length > 0 ? d.GdiName : "none")} · {d.DevicePath}");
            if (!d.IsActive) continue;

            // Only reported: plenty of monitors (and every CI runner) have no brightness to change.
            string via = d.IsBuiltIn ? "WMI" : "DDC/CI";
            r.Line(Brightness.Read(d) is { } level
                ? $"  brightness: {Math.Round(level * 100)}% through {via}"
                : $"  brightness: not supported (no answer through {via})");

            if (d.Edid is { } e)
            {
                r.Line($"  EDID: {e.Manufacturer} {e.ProductCode:X4} \"{e.Name}\" · native {e.NativeWidth} × {e.NativeHeight} · gamma {e.Gamma:F2}");
                r.Line($"  primaries: red {e.Red.X:F4} {e.Red.Y:F4} · green {e.Green.X:F4} {e.Green.Y:F4} · blue {e.Blue.X:F4} {e.Blue.Y:F4} · white {e.White.X:F4} {e.White.Y:F4}{(e.IsWiderThanSrgb ? " · wider than sRGB" : "")}");
            }
            r.Check(d.Edid is not null, $"{d.Name}: EDID read from the registry");

            var (current, all) = DisplayConfig.Modes(d);
            var native = d.Edid is { NativeWidth: > 0 } n ? new Resolution(n.NativeWidth, n.NativeHeight) : (Resolution?)null;
            var model = new ModeModel(all, native);
            r.Check(model.Modes.Count > 0, $"{d.Name}: modes listed ({model.Modes.Count})");
            if (current is not { } cur)
            {
                r.Check(false, $"{d.Name}: current mode read");
                continue;
            }

            var resolutions = model.Resolutions(cur.Resolution);
            var rates = model.Rates(cur.Resolution);
            r.Line($"  now: {cur.Resolution} · {cur.RefreshHz} Hz · native {model.Native}");
            r.Line($"  Resolution: {string.Join(", ", resolutions)}");
            var dynamic = DisplayConfig.GetDynamicRefresh(d);
            r.Line($"  Refresh rate: {string.Join(", ", ModeModel.RefreshChoices(rates, dynamic?.UpToHz))}"
                   + (dynamic is { On: true } ? " · Dynamic on" : ""));
            r.Check(resolutions.Contains(cur.Resolution), $"{d.Name}: current resolution is listed");
            r.Check(resolutions.Count > 0 && resolutions[0] == model.Native, $"{d.Name}: native resolution listed first");
            r.Check(rates.Contains(cur.RefreshHz), $"{d.Name}: current refresh rate is offered");
            r.Check(resolutions.All(res => model.Rates(res).Count > 0), $"{d.Name}: every resolution has a refresh rate");

            if (DisplayConfig.GetScaleInfo(d) is { } s)
            {
                var stops = ModeModel.SizeStops(s.Allowed);
                r.Line($"  Size: {s.Current}% (recommended {s.Recommended}%) · looks like {ModeModel.LooksLike(cur.Resolution, s.Current)} · stops {string.Join(", ", stops.Select(p => $"{p}%"))}");
                r.Check(stops.Contains(s.Current), $"{d.Name}: current scale is on the Size slider");
            }
            else
            {
                r.Check(false, $"{d.Name}: Windows reports the display scale");
            }

            if (d.Edid is { } edid)
            {
                var profile = DisplayProfile.Build(edid, ColorProfiles.DisplayName(d));
                r.Check(DisplayProfile.ReadXyz(profile, "rXYZ") is not null && DisplayProfile.ReadXyz(profile, "wtpt") is not null,
                        $"{d.Name}: profile builds from the EDID ({profile.Length} bytes)");
                r.Line($"  profile: {ColorProfiles.FileName(d)} · installed: {ColorProfiles.IsInstalled(d)} · folder {ColorProfiles.ColorDirectory()}");
            }
            r.Line(DisplayConfig.GetAutoColor(d) is { } acm
                ? $"  automatic color management: supported {acm.Supported} · on {acm.On}"
                : "  automatic color management: not reported (needs Windows 11 24H2 or later)");

            var prefs = settings.Prefs(d.Id);
            r.Line($"  saved: accurate color {prefs.AccurateColor}" +
                   (prefs.Mode is { } m ? $" · {m.Width} × {m.Height} at {m.RefreshHz} Hz, {m.ScalePercent}%" : ""));
        }

        r.Line("");
        // Where the brightness mark comes from. Names differ from the loop's: they share this method's scope.
        var zone = TimeZoneInfo.Local;
        var now = DateTimeOffset.Now;
        var place = Daylight.LocalCoordinates();
        var sun = place.HasValue ? Daylight.SunTimes(now, place.Value, zone) : null;
        var suggestion = BrightnessSuggestion.At(now, sun, zone);
        string location = place.HasValue ? $"{place.Value.Latitude:F2}, {place.Value.Longitude:F2}" : "not in the zone table";
        string times = sun.HasValue
            ? $"sunrise {TimeZoneInfo.ConvertTime(sun.Value.Sunrise, zone):HH:mm}, sunset {TimeZoneInfo.ConvertTime(sun.Value.Sunset, zone):HH:mm}"
            : "no sun times today (the clock decides)";
        r.Line($"time zone: {zone.Id} ({Daylight.IanaId(zone) ?? "no tz database name"}) · {location} · {times}" +
               $" · brightness mark now: {suggestion.Period.ToString().ToLowerInvariant()}, {Math.Round(suggestion.Level * 100)}%");

        r.Line("");
        r.Line($"settings: {AppModel.SettingsPath}");
        r.Line($"  turn off built-in: {settings.AutoOffBuiltIn} · restore after reconnect: {settings.RestoreOnReconnect} · start with Windows: {AppModel.StartWithWindows}");
    }
}
