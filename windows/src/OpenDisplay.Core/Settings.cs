using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenDisplay.Core;

/// <summary>A mode the person chose, plus the scale, so it can be put back after a reconnect.</summary>
public sealed record SavedMode(int Width, int Height, int RefreshHz, int ScalePercent);

/// <summary>What Open Display remembers for one display, keyed by the display's stable id.</summary>
public sealed class DisplayPrefs
{
    public SavedMode? Mode { get; set; }
    public bool AccurateColor { get; set; } = true;
}

/// <summary>Open Display's settings. The same keys as the macOS version's config.json.</summary>
public sealed class AppSettings
{
    public Dictionary<string, DisplayPrefs> Displays { get; set; } = new();
    /// <summary>Turn the built-in display off while a monitor is connected, and back on without one.</summary>
    public bool AutoOffBuiltIn { get; set; } = true;
    /// <summary>Put back the chosen mode, scale and colour when a display reconnects.</summary>
    public bool RestoreOnReconnect { get; set; } = true;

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
    /// The rule behind "Turn off when a monitor connects", the same as on macOS.
    /// <paramref name="overridden"/> is true when the person switched the built-in back on by
    /// hand while a monitor was connected; that holds until the set of monitors changes.
    /// </summary>
    public static BuiltInAction Decide(bool autoOff, bool overridden, bool hasMonitor, bool builtInOn,
                                       bool turnedOffByUs, bool lidClosed)
    {
        if (!hasMonitor)
        {
            // Never leave the laptop without a screen: bring back what we switched off.
            return !builtInOn && turnedOffByUs && !lidClosed ? BuiltInAction.TurnOn : BuiltInAction.None;
        }
        if (!autoOff || overridden) return BuiltInAction.None;
        return builtInOn ? BuiltInAction.TurnOff : BuiltInAction.None;
    }
}
