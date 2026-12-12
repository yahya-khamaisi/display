using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenDisplay.Core;

/// <summary>A mode the person chose, plus the scale, so it can be put back after a reconnect.</summary>
public sealed record SavedMode(int Width, int Height, int RefreshHz, int ScalePercent);

/// <summary>What the app remembers for one display, keyed by the display's stable id.</summary>
public sealed class DisplayPrefs
{
    public SavedMode? Mode { get; set; }
    public bool AccurateColor { get; set; } = true;
}

/// <summary>The app's settings. The same keys as the macOS version's config.json.</summary>
public sealed class AppSettings
{
    public Dictionary<string, DisplayPrefs> Displays { get; set; } = new();
    /// <summary>Turn the built-in display off while a monitor is connected, and back on without one.</summary>
    public bool AutoOffBuiltIn { get; set; } = true;
    /// <summary>Put back the chosen mode, scale and colour when a display reconnects.</summary>
    public bool RestoreOnReconnect { get; set; } = true;
    /// <summary>
    /// Move every display (built-in and monitors) to the suggested brightness when a new period
    /// (day, evening, night) starts. Off unless turned on: the mark under the slider still shows it.
    /// </summary>
    public bool AutoBrightness { get; set; }
    /// <summary>
    /// The period whose suggested brightness was last applied ("2026-12-04 evening") and the
    /// displays that got it, so each display gets it once per period, across restarts too.
    /// </summary>
    public string? SuggestedPeriod { get; set; }
    public List<string> SuggestedDisplays { get; set; } = [];

    /// <summary>
    /// Records that <paramref name="display"/> gets the suggested brightness for
    /// <paramref name="period"/>. False when it already had it: then the person's own level
    /// stands until the next period.
    /// </summary>
    public bool TakeSuggestion(string period, string display)
    {
        if (SuggestedPeriod != period)
        {
            SuggestedPeriod = period;
            SuggestedDisplays = [];
        }
        if (SuggestedDisplays.Contains(display)) return false;
        SuggestedDisplays.Add(display);
        return true;
    }

    public DisplayPrefs Prefs(string id) => Displays.TryGetValue(id, out var p) ? p : new DisplayPrefs();

    public DisplayPrefs Edit(string id)
    {
        if (!Displays.TryGetValue(id, out var p)) Displays[id] = p = new DisplayPrefs();
        return p;
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static AppSettings Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? new() : new();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, path, overwrite: true);
    }
}

public enum BuiltInAction { None, TurnOff, TurnOn }

public static class BuiltInRule
{
    /// <summary>
    /// The rule behind the one built-in switch, "Turn off with a monitor", the same as on macOS:
    /// with it on, the built-in is off while a monitor is connected. Once the last monitor is
    /// unplugged, the built-in comes back on, whoever turned it off, so the laptop is never left
    /// without a screen. When the switch goes off with a monitor still connected, it comes back
    /// only if the app turned it off. Never into a closed lid.
    /// </summary>
    public static BuiltInAction Decide(bool autoOff, bool hasMonitor, bool builtInOn, bool turnedOffByUs, bool lidClosed)
    {
        if (autoOff && hasMonitor) return builtInOn ? BuiltInAction.TurnOff : BuiltInAction.None;
        if (builtInOn || lidClosed) return BuiltInAction.None;
        return !hasMonitor || turnedOffByUs ? BuiltInAction.TurnOn : BuiltInAction.None;
    }
}
