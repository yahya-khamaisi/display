using Microsoft.UI.Dispatching;
using Microsoft.Win32;
using OpenDisplay.Core;
using OpenDisplay.Native;

namespace OpenDisplay;

/// <summary>One display as the panel shows it.</summary>
public sealed class DisplayState
{
    public required WinDisplay Info { get; init; }
    public DisplayMode? Current { get; init; }
    public required ModeModel Model { get; init; }
    public (int Current, int Recommended, IReadOnlyList<int> Allowed)? Scale { get; init; }
    /// <summary>Windows 11's Dynamic refresh rate, when the display can use it.</summary>
    public DynamicRefresh? Dynamic { get; init; }
    public string TabId => Info.IsBuiltIn ? AppModel.BuiltInTab : Info.Id;
}

/// <summary>A resolution or refresh change waiting for Keep or Revert.</summary>
public sealed record PendingChange(string Tab, string DisplayId, DisplayMode Previous, int SecondsLeft);

public enum ColorKind
{
    /// <summary>The profile is the display's default and Windows converts every app's colors to it.</summary>
    Applied,
    /// <summary>The profile is the default, but only color-managed apps use it (older Windows or driver).</summary>
    Partial,
    Working,
    /// <summary>The profile isn't installed yet. Installing can ask for permission, so it waits for a click.</summary>
    NeedsSetup,
    Failed,
    /// <summary>The display doesn't report its colors, so there's nothing to build a profile from.</summary>
    Unavailable,
}

/// <summary>Where Accurate color stands for one display, with a line the panel can show.</summary>
public sealed record ColorState(ColorKind Kind, string Message = "");

/// <summary>Everything the panel shows and does. The same behaviour as the macOS AppModel.</summary>
public sealed class AppModel
{
    public const string BuiltInTab = "builtin";
    public const int RevertSeconds = 15;

    public static string SettingsPath { get; } = Path.Combine(AppFolders.Roaming, "settings.json");

    public AppSettings Settings { get; } = AppSettings.Load(SettingsPath);
    public List<DisplayState> Displays { get; private set; } = [];
    public string SelectedTab { get; set; } = "";
    public PendingChange? Pending { get; private set; }
    private readonly Dictionary<string, ColorState> _color = new();
    private readonly Dictionary<string, double> _brightness = new();
    private readonly Dictionary<string, DateTime> _brightnessSetAt = new();
    private readonly BrightnessWriter _brightnessWriter = new();
    private bool _readingBrightness, _readBrightnessAgain;

    /// <summary>Raised on the UI thread whenever something the panel shows changed.</summary>
    public event Action? Changed;

    private readonly DispatcherQueue _ui;
    private DispatcherQueueTimer? _countdown;
    private DispatcherQueueTimer? _settle;
    private DispatcherQueueTimer? _suggestionTimer;
    private bool _turnedOffByUs;
    private HashSet<string> _knownDisplays = [];
    private DateTime _lastOwnChange = DateTime.MinValue;
    /// <summary>
    /// Until then, every settled display change puts back every display's saved size and mode,
    /// not only a reconnected one's. Set at start and when the app switches the built-in display:
    /// at sign-in Windows (and the switch itself) can bring a monitor back at a different scale,
    /// and those changes look like the app's own, so the reconnect rule alone skips them.
    /// </summary>
    private DateTime _restoreAllUntil = DateTime.MinValue;
    private static readonly TimeSpan RestoreAllWindow = TimeSpan.FromSeconds(10);

    public AppModel(DispatcherQueue ui)
    {
        _ui = ui;
    }

    public void Start()
    {
        Refresh();
        _knownDisplays = Displays.Where(d => d.Info.IsActive).Select(d => d.Info.Id).ToHashSet();
        if (BuiltIn is { Info.IsActive: false } && HasMonitor && Settings.AutoOffBuiltIn) _turnedOffByUs = true;
        // The sign-in entry holds the program's path, which changed when OpenDisplay.exe became
        // Display.exe; starting it puts this copy's path back.
        if (StartWithWindows) StartWithWindows = true;
        foreach (var d in Displays.Where(d => d.Info.IsActive))
            Log.Write($"{d.Info.Name}: at start {d.Current?.Width}x{d.Current?.Height}@{d.Current?.RefreshHz}, scale {d.Scale?.Current}%, saved {Settings.Prefs(d.Info.Id).Mode}");
        ApplyBuiltInRule();
        // The app starts at sign-in, where nothing "reconnects": put saved sizes back now, and
        // again after the changes that follow (the built-in switch above, Windows settling).
        RestoreAll("start");
        ApplyColorAll();
        RefreshBrightness();
        // A new period (sunrise, sunset, night) is noticed within a minute.
        _suggestionTimer = _ui.CreateTimer();
        _suggestionTimer.Interval = TimeSpan.FromMinutes(1);
        _suggestionTimer.IsRepeating = true;
        _suggestionTimer.Tick += (_, _) => ApplySuggestion();
        _suggestionTimer.Start();
        Changed?.Invoke();
    }

    public void Stop()
    {
        // Never leave the laptop with a dark built-in screen after quitting.
        if (_turnedOffByUs && BuiltIn is { Info.IsActive: false }) DisplayConfig.SetBuiltInEnabled(true);
        Save();
    }

    public void Save()
    {
        try { Settings.Save(SettingsPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"save settings: {e.Message}"); }
    }

    // MARK: Displays

    public void Refresh()
    {
        Displays = DisplayConfig.List().Select(info =>
        {
            var (current, all) = DisplayConfig.Modes(info);
            var native = info.Edid is { NativeWidth: > 0 } e ? new Resolution(e.NativeWidth, e.NativeHeight) : (Resolution?)null;
            var dynamic = DisplayConfig.GetDynamicRefresh(info);
            // Under Dynamic refresh rate Windows may report the rate it has dropped to; the mode is the one it goes up to.
            if (dynamic is { On: true } dy && current is { } c) current = c with { RefreshHz = dy.UpToHz };
            return new DisplayState
            {
                Info = info,
                Current = current,
                Model = new ModeModel(all, native),
                Scale = info.IsActive ? DisplayConfig.GetScaleInfo(info) : null,
                Dynamic = dynamic,
            };
        }).OrderBy(d => d.Info.IsBuiltIn ? 0 : 1).ToList();
        if (!Tabs.Any(t => t.Id == SelectedTab))
            SelectedTab = Tabs.FirstOrDefault(t => t.Id != BuiltInTab).Id ?? Tabs.FirstOrDefault().Id ?? "";
        Changed?.Invoke();
    }

    /// <summary>Windows changed the displays (the tray window hears it). Changes arrive in bursts; act once they settle.</summary>
    public void OnDisplayChange()
    {
        _settle ??= _ui.CreateTimer();
        _settle.Interval = TimeSpan.FromMilliseconds(600);
        _settle.IsRepeating = false;
        _settle.Tick -= OnSettled;
        _settle.Tick += OnSettled;
        _settle.Start();
    }

    private void OnSettled(DispatcherQueueTimer t, object o)
    {
        Refresh();
        var now = Displays.Where(d => d.Info.IsActive).Select(d => d.Info.Id).ToHashSet();
        var arrived = now.Except(_knownDisplays).ToList();
        _knownDisplays = now;
        bool ownChange = (DateTime.UtcNow - _lastOwnChange).TotalSeconds < 4;
        bool restoreAll = DateTime.UtcNow < _restoreAllUntil;
        Log.Write($"displays changed: {now.Count} active, {arrived.Count} arrived, own change: {ownChange}, restore all: {restoreAll}");
        if (restoreAll) RestoreAll("settled");
        else if (Settings.RestoreOnReconnect && !ownChange && Pending is null)
            foreach (var id in arrived) Restore(id);
        ApplyBuiltInRule();
        ApplyColorAll();
        RefreshBrightness();
        Changed?.Invoke();
    }

    public IReadOnlyList<(string Id, string Label)> Tabs
    {
        get
        {
            var tabs = new List<(string, string)>();
            if (BuiltIn is { } b) tabs.Add((BuiltInTab, b.Info.IsActive ? "Built-in" : "Built-in · Off"));
            tabs.AddRange(Displays.Where(d => !d.Info.IsBuiltIn).Select(d => (d.Info.Id, d.Info.Name)));
            return tabs;
        }
    }

    public DisplayState? BuiltIn => Displays.FirstOrDefault(d => d.Info.IsBuiltIn);
    public bool HasMonitor => Displays.Any(d => !d.Info.IsBuiltIn && d.Info.IsActive);
    public DisplayState? Find(string id) => Displays.FirstOrDefault(d => d.Info.Id == id);
    public DisplayState? ForTab(string tab) => tab == BuiltInTab ? BuiltIn : Find(tab);

    public string Summary
    {
        get
        {
            int n = Displays.Count;
            bool off = BuiltIn is { Info.IsActive: false };
            return $"{n} display{(n == 1 ? "" : "s")}" + (off ? " · built-in off" : "");
        }
    }

    // MARK: Resolution, size and refresh rate

    private void Apply(DisplayState d, DisplayMode mode, bool confirm)
    {
        if (d.Current is not { } previous || previous == mode) return;
        _lastOwnChange = DateTime.UtcNow;
        Log.Write($"apply {d.Info.Name}: {previous.Width}x{previous.Height}@{previous.RefreshHz} -> {mode.Width}x{mode.Height}@{mode.RefreshHz} confirm={confirm}");
        if (!DisplayConfig.SetMode(d.Info, mode)) { Log.Write("apply refused"); return; }
        if (confirm)
        {
            var original = Pending?.DisplayId == d.Info.Id ? Pending.Previous : previous;
            Pending = new PendingChange(d.TabId, d.Info.Id, original, RevertSeconds);
            StartCountdown();
        }
        else Remember(d, mode);
        Refresh();
    }

    public void SetResolution(DisplayState d, Resolution r)
    {
        if (d.Current is not { } cur || cur.Resolution == r) return;
        int hz = ModeModel.KeepRate(d.Model.Rates(r), cur.RefreshHz);
        Apply(d, new DisplayMode(r.Width, r.Height, hz), confirm: true);
    }

    /// <summary>The Refresh rate list for a display: Dynamic first when it can use it, then fixed rates, highest first.</summary>
    public static IReadOnlyList<RefreshChoice> RefreshChoices(DisplayState d) =>
        d.Current is { } cur ? ModeModel.RefreshChoices(d.Model.Rates(cur.Resolution), d.Dynamic?.UpToHz) : Array.Empty<RefreshChoice>();

    public static RefreshChoice? CurrentRefresh(DisplayState d) =>
        d.Current is not { } cur ? null : new RefreshChoice(cur.RefreshHz, Dynamic: d.Dynamic is { On: true });

    public void SetRefresh(DisplayState d, RefreshChoice choice)
    {
        if (d.Current is not { } cur || CurrentRefresh(d) == choice) return;
        if (choice.Dynamic != (d.Dynamic is { On: true }))
        {
            // The same signal at the same mode, so no Keep or Revert, as in Windows Settings.
            _lastOwnChange = DateTime.UtcNow;
            Log.Write($"{d.Info.Name}: dynamic refresh rate -> {choice.Dynamic}");
            if (!DisplayConfig.SetDynamicRefresh(d.Info, choice.Dynamic)) Log.Write("dynamic refresh rate refused");
            Refresh();
            if (choice.Dynamic || Find(d.Info.Id) is not { Current: { } now } fresh) return;
            d = fresh;
            cur = now;
        }
        if (cur.RefreshHz != choice.Hz) Apply(d, cur with { RefreshHz = choice.Hz }, confirm: true);
    }

    public void SetScale(DisplayState d, int percent)
    {
        if (d.Scale is not { } s || s.Current == percent) return;
        _lastOwnChange = DateTime.UtcNow;
        bool ok = DisplayConfig.SetScalePercent(d.Info, percent);
        Log.Write($"{d.Info.Name}: scale {s.Current}% -> {percent}%{(ok ? "" : " refused")}");
        if (ok && d.Current is { } cur)
            Settings.Edit(d.Info.Id).Mode = new SavedMode(cur.Width, cur.Height, cur.RefreshHz, percent);
        Save();
        Refresh();
    }

    public void Keep()
    {
        _countdown?.Stop();
        if (Pending is { } p && Find(p.DisplayId) is { Current: { } cur } d) Remember(d, cur);
        Pending = null;
        Changed?.Invoke();
    }

    public void Revert()
    {
        _countdown?.Stop();
        if (Pending is not { } p) return;
        Pending = null;
        _lastOwnChange = DateTime.UtcNow;
        if (Find(p.DisplayId) is { } d) DisplayConfig.SetMode(d.Info, p.Previous);
        Refresh();
    }

    private void StartCountdown()
    {
        _countdown ??= _ui.CreateTimer();
        _countdown.Interval = TimeSpan.FromSeconds(1);
        _countdown.IsRepeating = true;
        _countdown.Tick -= OnTick;
        _countdown.Tick += OnTick;
        _countdown.Start();
    }

    private void OnTick(DispatcherQueueTimer t, object o)
    {
        if (Pending is not { } p) { t.Stop(); return; }
        if (p.SecondsLeft <= 1) Revert();
        else { Pending = p with { SecondsLeft = p.SecondsLeft - 1 }; Changed?.Invoke(); }
    }

    private void Remember(DisplayState d, DisplayMode m)
    {
        Settings.Edit(d.Info.Id).Mode = new SavedMode(m.Width, m.Height, m.RefreshHz, d.Scale?.Current ?? 100);
        Save();
    }

    /// <summary>
    /// Puts back every active display's saved size and mode, and keeps doing so for each
    /// display change in the next few seconds.
    /// </summary>
    private void RestoreAll(string why)
    {
        if (!Settings.RestoreOnReconnect || Pending is not null) return;
        _restoreAllUntil = DateTime.UtcNow + RestoreAllWindow;
        bool changed = false;
        foreach (var d in Displays.Where(d => d.Info.IsActive).ToList()) changed |= Restore(d.Info.Id, why);
        if (changed) Refresh();
    }

    /// <summary>Puts back a display's saved mode and scale. True when it changed something.</summary>
    private bool Restore(string id, string why = "reconnect")
    {
        if (Find(id) is not { } d || Settings.Prefs(id).Mode is not { } saved) return false;
        var mode = new DisplayMode(saved.Width, saved.Height, saved.RefreshHz);
        bool changed = false;
        if (d.Current != mode && d.Model.Modes.Contains(mode))
        {
            _lastOwnChange = DateTime.UtcNow;
            bool ok = DisplayConfig.SetMode(d.Info, mode);
            Log.Write($"{d.Info.Name}: restore ({why}) mode {d.Current?.Width}x{d.Current?.Height}@{d.Current?.RefreshHz} -> {mode.Width}x{mode.Height}@{mode.RefreshHz}{(ok ? "" : " refused")}");
            changed = true;
        }
        // A mode change can move the scale, so read it again before comparing.
        var scale = changed ? DisplayConfig.GetScaleInfo(d.Info) : d.Scale;
        if (scale is { } s && s.Current != saved.ScalePercent && s.Allowed.Contains(saved.ScalePercent))
        {
            _lastOwnChange = DateTime.UtcNow;
            bool ok = DisplayConfig.SetScalePercent(d.Info, saved.ScalePercent);
            Log.Write($"{d.Info.Name}: restore ({why}) scale {s.Current}% -> {saved.ScalePercent}%{(ok ? "" : " refused")}");
            changed = true;
        }
        return changed;
    }

    // MARK: Brightness

    /// <summary>
    /// 0…1, or null when the display has no brightness the app can change (or it hasn't been
    /// read yet). Once a display has answered, a later read it misses keeps the last value:
    /// monitors often skip a DDC/CI message right after waking or a mode change.
    /// </summary>
    public double? BrightnessFor(DisplayState d) =>
        d.Info.IsActive && _brightness.TryGetValue(d.Info.Id, out var level) ? level : null;

    /// <summary>Sent in the background; while a slider drags, only the newest value goes out.</summary>
    public void SetBrightness(DisplayState d, double level)
    {
        level = Math.Clamp(level, 0, 1);
        if (!d.Info.IsActive || !_brightness.TryGetValue(d.Info.Id, out var now) || now == level) return;
        _brightness[d.Info.Id] = level;
        _brightnessSetAt[d.Info.Id] = DateTime.UtcNow;
        _brightnessWriter.Set(d.Info, level);
    }

    /// <summary>Reads every active display's brightness off the UI thread (at start, when the panel opens and after display changes).</summary>
    public async void RefreshBrightness()
    {
        if (_readingBrightness)
        {
            _readBrightnessAgain = true;
            return;
        }
        _readingBrightness = true;
        try
        {
            do
            {
                _readBrightnessAgain = false;
                var displays = Displays.Where(d => d.Info.IsActive).Select(d => d.Info).ToList();
                var started = DateTime.UtcNow;
                var read = await Task.Run(() => displays.Select(info => (info.Id, Level: Brightness.Read(info))).ToList());
                bool changed = false;
                foreach (var (id, level) in read)
                {
                    // Set by the person while this was reading, or just before (the display may not
                    // have taken it yet): theirs is newer.
                    if (_brightnessSetAt.TryGetValue(id, out var setAt) && setAt > started.AddSeconds(-3)) continue;
                    if (level is not { } v || (_brightness.TryGetValue(id, out var old) && old == v)) continue;
                    _brightness[id] = v;
                    changed = true;
                }
                if (changed) Changed?.Invoke();
            } while (_readBrightnessAgain);
            ApplySuggestion();
        }
        catch (Exception e)
        {
            Log.Write($"read brightness: {e}");
        }
        finally
        {
            _readingBrightness = false;
        }
    }

    /// <summary>
    /// Moves each display to the suggested brightness once per period (from sunrise, from
    /// sunset, and at night): the first time the app sees the display in that period. A
    /// slider moved after that keeps its level until the next period starts. The same as on macOS.
    /// </summary>
    public void ApplySuggestion()
    {
        if (!Settings.AutoBrightness) return;
        var now = DateTimeOffset.Now;
        var suggestion = Daylight.Suggestion(now, TimeZoneInfo.Local);
        string period = suggestion.PeriodId(now, TimeZoneInfo.Local);
        bool changed = false;
        foreach (var d in Displays.Where(d => d.Info.IsActive && _brightness.ContainsKey(d.Info.Id)))
        {
            if (!Settings.TakeSuggestion(period, d.Info.Id)) continue;
            Log.Write($"{d.Info.Name}: suggested brightness {suggestion.Level:0.##} for {period}");
            SetBrightness(d, suggestion.Level);
            changed = true;
        }
        if (!changed) return;
        Save();
        Changed?.Invoke();
    }

    // MARK: Accurate color

    public bool Accurate(DisplayState d) => Settings.Prefs(d.Info.Id).AccurateColor;

    public ColorState ColorFor(DisplayState d) =>
        _color.TryGetValue(d.Info.Id, out var c) ? c
        : d.Info.Edid is null ? new ColorState(ColorKind.Unavailable, "This display doesn’t report its colors")
        : ColorProfiles.IsInstalled(d.Info) ? new ColorState(ColorKind.Working, "Setting up…")
        : new ColorState(ColorKind.NeedsSetup, "Needs a one-time setup");

    /// <summary>
    /// Turning it on (or Set up) installs and applies the display's profile. The first install
    /// may show a Windows permission prompt, so it runs off the UI thread.
    /// </summary>
    public async void SetAccurate(DisplayState d, bool on)
    {
        var info = d.Info;
        Settings.Edit(info.Id).AccurateColor = on;
        Save();
        if (!on)
        {
            try { await Task.Run(() => ColorProfiles.Remove(info)); }
            catch (Exception e) when (e is DllNotFoundException or System.ComponentModel.Win32Exception) { Log.Write($"remove profile: {e.Message}"); }
            _color.Remove(info.Id);
            Changed?.Invoke();
            return;
        }
        _color[info.Id] = new ColorState(ColorKind.Working, "Setting up…");
        Changed?.Invoke();
        ColorState state;
        try
        {
            state = await Task.Run(() => ColorProfiles.Apply(info, allowInstall: true));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.ComponentModel.Win32Exception)
        {
            Log.Write($"accurate color {info.Name}: {e}");
            state = new ColorState(ColorKind.Failed, "Couldn’t write the profile");
        }
        _color[info.Id] = state;
        Log.Write($"accurate color {info.Name}: {state.Kind} {state.Message}");
        Changed?.Invoke();
    }

    /// <summary>Puts each display's profile back after a change. Never installs (no prompts out of the blue).</summary>
    private void ApplyColorAll()
    {
        foreach (var d in Displays.Where(d => d.Info.IsActive && Accurate(d)))
        {
            if (_color.TryGetValue(d.Info.Id, out var c) && c.Kind == ColorKind.Working) continue;
            _color[d.Info.Id] = ColorProfiles.Apply(d.Info, allowInstall: false);
        }
    }

    // MARK: Built-in display

    public void SetRestore(bool on)
    {
        Settings.RestoreOnReconnect = on;
        Save();
    }

    /// <summary>
    /// Turning it on starts with the current period: every display moves to its level now,
    /// as if the period had just started.
    /// </summary>
    public void SetAutoBrightness(bool on)
    {
        Settings.AutoBrightness = on;
        if (on) Settings.SuggestedPeriod = null;
        Save();
        ApplySuggestion();
    }

    /// <summary>
    /// The one built-in switch. Off brings the built-in back on, whoever turned it off:
    /// there's no other switch for it in the panel.
    /// </summary>
    public void SetAutoOff(bool on)
    {
        Settings.AutoOffBuiltIn = on;
        if (!on && BuiltIn is { Info.IsActive: false }) _turnedOffByUs = true;
        Save();
        ApplyBuiltInRule();
    }

    private void ApplyBuiltInRule()
    {
        if (BuiltIn is not { } b) return;
        switch (BuiltInRule.Decide(Settings.AutoOffBuiltIn, HasMonitor, b.Info.IsActive, _turnedOffByUs, lidClosed: false))
        {
            case BuiltInAction.TurnOff:
                Log.Write("built-in -> off (monitor connected)");
                _lastOwnChange = DateTime.UtcNow;
                if (DisplayConfig.SetBuiltInEnabled(false)) _turnedOffByUs = true;
                break;
            case BuiltInAction.TurnOn:
                Log.Write($"built-in -> on ({(HasMonitor ? "switch off" : "no monitor")})");
                _lastOwnChange = DateTime.UtcNow;
                if (DisplayConfig.SetBuiltInEnabled(true)) _turnedOffByUs = false;
                break;
            default:
                return;
        }
        // Switching the built-in reshapes the desktop; Windows can bring the other display back at another scale.
        _restoreAllUntil = DateTime.UtcNow + RestoreAllWindow;
        Refresh();
    }

    // MARK: Settings

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool StartWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("Open Display") is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("Open Display", $"\"{Environment.ProcessPath}\" --tray");
            else key.DeleteValue("Open Display", throwOnMissingValue: false);
        }
    }
}
