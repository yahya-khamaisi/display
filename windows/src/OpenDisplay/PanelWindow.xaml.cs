using System.Diagnostics;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenDisplay.Core;
using OpenDisplay.Native;
using Windows.Graphics;
using WinRT.Interop;
// Only VirtualKey: Windows.System also has DispatcherQueue types that clash with Microsoft.UI.Dispatching's.
using VirtualKey = Windows.System.VirtualKey;

namespace OpenDisplay;

/// <summary>
/// The panel that opens from the tray icon. It behaves like a Windows flyout: it sits next to
/// the icon, sizes itself to its content and goes away when you click elsewhere (except while
/// a change is waiting for Keep or Revert). Every control is filled from AppModel in Render().
/// </summary>
public sealed partial class PanelWindow : Window
{
    private const double PanelWidth = 360, EdgeMargin = 12;

    private readonly AppModel _model;
    private readonly Func<Point32> _anchor;
    private readonly Action _quit;
    private readonly IntPtr _hwnd;
    private readonly DispatcherQueueTimer _sizeTimer;
    private readonly DispatcherQueueTimer _suggestionTimer;
    private BrightnessSuggestion _suggestion = new(DayPeriod.Day);
    private bool _rendering, _settings, _active, _hadPending, _placeQueued, _quitting;
    private DateTime _hiddenAt = DateTime.MinValue, _shownAt = DateTime.MinValue;

    // What each list control shows right now, so a selection maps back to a value.
    private string _tabsKey = "", _resolutionsKey = "", _ratesKey = "";
    private List<string> _tabIds = [];
    private List<Resolution> _resolutions = [];
    private List<int> _rates = [];
    private List<int> _stops = [];

    public PanelWindow(AppModel model, Func<Point32> anchor, Action quit)
    {
        _model = model;
        _anchor = anchor;
        _quit = quit;
        InitializeComponent();
        _hwnd = WindowNative.GetWindowHandle(this);

        Title = "Open Display";
        SystemBackdrop = new DesktopAcrylicBackdrop();
        var presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(true, false);
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "OpenDisplay.ico"));
        AppWindow.Closing += (_, e) =>
        {
            if (_quitting) return;
            e.Cancel = true;                                   // Alt+F4 puts it away, like Escape
            HidePanel();
        };
        Win32.RoundCorners(_hwnd);

        Activated += OnActivated;
        PageStack.SizeChanged += (_, _) => QueuePlace();
        _model.Changed += Render;

        // The Size slider applies a scale once it has rested for a moment, so dragging
        // across several stops changes the scale once.
        _sizeTimer = DispatcherQueue.CreateTimer();
        _sizeTimer.Interval = TimeSpan.FromMilliseconds(350);
        _sizeTimer.IsRepeating = false;
        _sizeTimer.Tick += (_, _) => ApplySize();

        // The brightness mark follows the time of day: checked when the panel opens and every minute while it's open.
        _suggestionTimer = DispatcherQueue.CreateTimer();
        _suggestionTimer.Interval = TimeSpan.FromMinutes(1);
        _suggestionTimer.IsRepeating = true;
        _suggestionTimer.Tick += (_, _) => UpdateSuggestion();
        BrightnessSlider.SizeChanged += (_, _) => PlaceMark();

        // Segmented re-applies the first selection it was ever given when its template loads,
        // which can be stale by then. Selections before Loaded are ignored; this puts the right one back.
        TabPicker.Loaded += (_, _) => Render();
        RefreshPicker.Loaded += (_, _) => Render();

        SizeSlider.ThumbToolTipValueConverter = new StopLabel(this);
        CompareButton.RegisterPropertyChangedCallback(ButtonBase.IsPressedProperty, (_, _) => OnCompare());
        UpdateSuggestion();
        Render();
    }

    // MARK: Showing and placing

    public void Toggle()
    {
        var now = DateTime.UtcNow;
        if (AppWindow.IsVisible)
        {
            // A double-click (or Enter, which Windows reports twice) shouldn't open and close it.
            if ((now - _shownAt).TotalMilliseconds > 500) HidePanel();
            return;
        }
        // A click on the icon while the panel is open first takes focus away, which hides it.
        // That same click shouldn't open it again.
        if ((now - _hiddenAt).TotalMilliseconds < 400) return;
        ShowPanel();
    }

    public void ShowPanel(bool settings = false)
    {
        _settings = settings;
        _model.Refresh();
        _model.RefreshBrightness();
        UpdateSuggestion();
        _suggestionTimer.Start();
        Render();
        Place();
        AppWindow.Show(true);
        Activate();
        Win32.SetForegroundWindow(_hwnd);
        _shownAt = DateTime.UtcNow;
    }

    public void HidePanel()
    {
        // A Size change still waiting to apply goes through rather than being dropped.
        if (_sizeTimer.IsRunning)
        {
            _sizeTimer.Stop();
            ApplySize();
        }
        _suggestionTimer.Stop();
        if (!AppWindow.IsVisible) return;
        _hiddenAt = DateTime.UtcNow;
        AppWindow.Hide();
    }

    public void CloseForQuit()
    {
        _quitting = true;
        _suggestionTimer.Stop();
        _model.Changed -= Render;
        Close();
    }

    private void OnActivated(object sender, WindowActivatedEventArgs e)
    {
        _active = e.WindowActivationState != WindowActivationState.Deactivated;
        if (!_active && _model.Pending is null) HidePanel();
    }

    private void QueuePlace()
    {
        if (_placeQueued || !AppWindow.IsVisible) return;
        _placeQueued = true;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _placeQueued = false;
            if (AppWindow.IsVisible) Place();
        });
    }

    /// <summary>Sizes the panel to its content and puts it by the tray icon, inside the work area.</summary>
    private void Place()
    {
        var at = _anchor();
        var work = DisplayArea.GetFromPoint(new PointInt32(at.X, at.Y), DisplayAreaFallback.Nearest).WorkArea;
        double scale = Win32.ScaleAt(at.X, at.Y);
        int margin = (int)Math.Round(EdgeMargin * scale);

        // Move onto the icon's monitor first, so the size below uses that monitor's scale.
        AppWindow.Move(new PointInt32(Clamp(at.X, work.X, work.X + work.Width - 1), Clamp(at.Y, work.Y, work.Y + work.Height - 1)));
        PageStack.Measure(new Windows.Foundation.Size(PanelWidth, double.PositiveInfinity));
        int width = (int)Math.Round(PanelWidth * scale);
        int height = (int)Math.Min(Math.Ceiling(PageStack.DesiredSize.Height * scale), work.Height - 2 * margin);
        AppWindow.ResizeClient(new SizeInt32(width, height));

        // Centre on the icon, then keep clear of the taskbar and the screen edges.
        var size = AppWindow.Size;
        int x = Clamp(at.X - size.Width / 2, work.X + margin, work.X + work.Width - size.Width - margin);
        int y = Clamp(at.Y - size.Height / 2, work.Y + margin, work.Y + work.Height - size.Height - margin);
        AppWindow.Move(new PointInt32(x, y));
    }

    private static int Clamp(int v, int lo, int hi) => Math.Max(lo, Math.Min(v, hi));

    // MARK: Rendering

    private static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Sets a tooltip only when its text changes, so one that's open doesn't close on every render.</summary>
    private static void SetTip(DependencyObject element, string? text)
    {
        if (!Equals(ToolTipService.GetToolTip(element), text)) ToolTipService.SetToolTip(element, text);
    }

    private DisplayState? Selected => _model.ForTab(_model.SelectedTab);

    private void Render()
    {
        _rendering = true;
        try
        {
            MainPage.Visibility = Show(!_settings);
            SettingsPage.Visibility = Show(_settings);
            if (_settings) RenderSettings();
            else RenderMain();
        }
        finally
        {
            _rendering = false;
        }
    }

    private void RenderMain()
    {
        RenderPending();
        RenderTabs();

        var d = Selected;
        bool builtInTab = _model.SelectedTab == AppModel.BuiltInTab;
        var on = d is { Info.IsActive: true } ? d : null;
        double? brightness = on is null ? null : _model.BrightnessFor(on);

        // A switched-off built-in display shows only its own card.
        BrightnessModule.Visibility = Show(brightness is not null);
        DisplayModule.Visibility = Show(on?.Current is not null);
        ColorModule.Visibility = Show(on is not null);
        BuiltInModule.Visibility = Show(builtInTab && d is not null);

        if (brightness is { } level) RenderBrightness(level);
        if (on is { Current: { } current }) RenderDisplay(on, current);
        if (on is not null) RenderColor(on);
        if (builtInTab && d is not null) RenderBuiltIn(d);
    }

    private void RenderPending()
    {
        var pending = _model.Pending;
        bool show = pending is not null && pending.Tab == _model.SelectedTab;
        PendingBanner.Visibility = Show(show);
        if (pending is not null) PendingText.Text = $"{pending.SecondsLeft} s";

        // Keep has the focus, so Enter or Space keeps the change.
        if (show && !_hadPending) DispatcherQueue.TryEnqueue(() => KeepButton.Focus(FocusState.Programmatic));
        // Settled while the panel was in the background: put it away now.
        if (pending is null && _hadPending && !_active) DispatcherQueue.TryEnqueue(HidePanel);
        _hadPending = pending is not null;
    }

    private void RenderTabs()
    {
        var tabs = _model.Tabs;
        TabPicker.Visibility = Show(tabs.Count > 1);
        var key = string.Join("|", tabs.Select(t => $"{t.Id}={t.Label}"));
        if (key != _tabsKey)
        {
            _tabsKey = key;
            _tabIds = tabs.Select(t => t.Id).ToList();
            TabPicker.Items.Clear();
            foreach (var t in tabs) TabPicker.Items.Add(new SegmentedItem { Content = t.Label });
        }
        TabPicker.SelectedIndex = _tabIds.IndexOf(_model.SelectedTab);
    }

    private void RenderBrightness(double level)
    {
        int percent = (int)Math.Round(level * 100);
        BrightnessSlider.Value = percent;
        BrightnessValue.Text = $"{percent}%";
    }

    /// <summary>The level that suits the time of day where this PC's time zone is (by the clock when it isn't known).</summary>
    private void UpdateSuggestion()
    {
        _suggestion = Daylight.Suggestion(DateTimeOffset.Now, TimeZoneInfo.Local);
        string period = _suggestion.Period switch
        {
            DayPeriod.Day => "daytime",
            DayPeriod.Evening => "the evening",
            _ => "night",
        };
        string percent = $"{(int)Math.Round(_suggestion.Level * 100)}%";
        SetTip(BrightnessSlider, $"The mark: {percent} for {period}");
        AutomationProperties.SetHelpText(BrightnessSlider, $"{percent} suits {period}");
        PlaceMark();
    }

    /// <summary>Puts the mark under the track at the suggested level. The thumb's centre travels 10 px in from each end.</summary>
    private void PlaceMark()
    {
        const double inset = 10, half = 4;
        double width = BrightnessSlider.ActualWidth;
        SuggestionMark.Visibility = Show(width > 2 * inset);
        if (width <= 2 * inset) return;
        Canvas.SetLeft(SuggestionMark, inset + (width - 2 * inset) * _suggestion.Level - half);
        Canvas.SetTop(SuggestionMark, BrightnessSlider.ActualHeight / 2 + 9);   // just under the thumb
    }

    private void RenderDisplay(DisplayState d, DisplayMode current)
    {
        // Size: the display scale, from Larger text to More space.
        if (d.Scale is { } scale && scale.Allowed.Count > 1)
        {
            SizeSection.Visibility = Visibility.Visible;
            _stops = ModeModel.SizeStops(scale.Allowed).ToList();
            SizeSlider.Maximum = _stops.Count - 1;
            if (!_sizeTimer.IsRunning)
            {
                SizeSlider.Value = Math.Max(0, _stops.IndexOf(scale.Current));
                ShowSize(d, current, scale.Current, scale.Recommended);
            }
        }
        else
        {
            SizeSection.Visibility = Visibility.Collapsed;
        }

        // Resolution: what the screen is sent.
        var resolutions = d.Model.Resolutions(current.Resolution);
        var key = $"{d.Model.Native}:{string.Join("|", resolutions)}";
        if (key != _resolutionsKey)
        {
            _resolutionsKey = key;
            _resolutions = resolutions.ToList();
            ResolutionBox.Items.Clear();
            foreach (var r in _resolutions) ResolutionBox.Items.Add(r == d.Model.Native ? $"{r} (native)" : r.ToString());
        }
        ResolutionBox.SelectedIndex = _resolutions.IndexOf(current.Resolution);

        // Refresh rate: buttons for a few rates, a list for many.
        var rates = d.Model.Rates(current.Resolution);
        key = string.Join("|", rates);
        if (key != _ratesKey)
        {
            _ratesKey = key;
            _rates = rates.ToList();
            RefreshPicker.Items.Clear();
            RefreshBox.Items.Clear();
            foreach (var hz in _rates)
            {
                RefreshPicker.Items.Add(new SegmentedItem { Content = $"{hz} Hz" });
                RefreshBox.Items.Add($"{hz} Hz");
            }
        }
        RefreshText.Text = $"{current.RefreshHz} Hz";
        RefreshText.Visibility = Show(_rates.Count <= 1);
        RefreshPicker.Visibility = Show(_rates.Count is > 1 and <= 5);
        RefreshBox.Visibility = Show(_rates.Count > 5);
        int rate = _rates.IndexOf(current.RefreshHz);
        RefreshPicker.SelectedIndex = rate;
        RefreshBox.SelectedIndex = rate;
    }

    /// <summary>The Size labels for a scale. Also used while the slider is moving, before the scale applies.</summary>
    private void ShowSize(DisplayState d, DisplayMode current, int percent, int recommended)
    {
        SizeValue.Text = ModeModel.LooksLike(current.Resolution, percent).ToString();
        ScaleTag.Text = $"{percent}%";
        bool native = current.Resolution == d.Model.Native;
        string note = !native ? "Not native: the screen stretches it, so it looks soft"
            : percent > 100 ? $"Scaled {percent}%: drawn at {current.Resolution} for sharp text"
            : "Native at 100%: the most space";
        if (percent == recommended) note += " (Windows recommends this scale)";
        // Not native: a warning next to Size says why. Otherwise the scale tag explains itself.
        SizeWarning.Visibility = Show(!native);
        SetTip(SizeWarning, native ? null : note);
        SetTip(ScaleTagBorder, native ? note : null);
    }

    private void RenderColor(DisplayState d)
    {
        bool on = _model.Accurate(d);
        var color = _model.ColorFor(d);
        string kind = d.Info.IsBuiltIn ? "display" : "monitor";
        string profile = ColorProfiles.DisplayName(d.Info);

        AccurateToggle.IsOn = on;
        // The profile, and how it's going when it isn't simply applied.
        string details = $"Uses {profile}, made from the {kind}";
        if (on && color.Kind != ColorKind.Applied && color.Message.Length > 0) details += $"\n{color.Message}";
        SetTip(AccurateToggle, details);

        bool needsSetup = on && color.Kind is ColorKind.NeedsSetup or ColorKind.Failed;
        bool warn = on && color.Kind is ColorKind.Partial or ColorKind.Failed;
        CompareButton.Visibility = Show(on && color.Kind == ColorKind.Applied);
        SetupButton.Visibility = Show(needsSetup);
        SetupButton.Content = color.Kind == ColorKind.Failed ? "Try again" : "Set up";
        ColorWarning.Visibility = Show(warn);
        SetTip(ColorWarning, warn ? color.Message : null);
    }

    private void RenderBuiltIn(DisplayState b)
    {
        bool on = b.Info.IsActive;
        BuiltInToggle.IsOn = on;
        // Never switch off the only screen.
        BuiltInToggle.IsEnabled = !on || _model.HasMonitor;
        SetTip(BuiltInRow, BuiltInToggle.IsEnabled ? null : "It’s the only display, so it stays on");
        AutoOffToggle.IsOn = _model.Settings.AutoOffBuiltIn;
    }

    private void RenderSettings()
    {
        StartupToggle.IsOn = AppModel.StartWithWindows;
        RestoreToggle.IsOn = _model.Settings.RestoreOnReconnect;
    }

    // MARK: Main page actions

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        int i = TabPicker.SelectedIndex;
        if (_rendering || !TabPicker.IsLoaded || i < 0 || i >= _tabIds.Count || _tabIds[i] == _model.SelectedTab) return;
        _sizeTimer.Stop();
        _model.SelectedTab = _tabIds[i];
        Render();
    }

    private void OnBrightnessChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        BrightnessValue.Text = $"{(int)Math.Round(e.NewValue)}%";
        // Live while dragging: the model sends only the newest value to the display.
        if (_rendering || Selected is not { Info.IsActive: true } d) return;
        _model.SetBrightness(d, e.NewValue / 100);
    }

    private void OnSizeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_rendering || Selected is not { Current: { } current, Scale: { } scale } d) return;
        int i = (int)Math.Round(e.NewValue);
        if (i < 0 || i >= _stops.Count) return;
        ShowSize(d, current, _stops[i], scale.Recommended);
        _sizeTimer.Stop();
        _sizeTimer.Start();
    }

    private void ApplySize()
    {
        int i = (int)Math.Round(SizeSlider.Value);
        if (Selected is { } d && i >= 0 && i < _stops.Count) _model.SetScale(d, _stops[i]);
    }

    private void OnResolutionChanged(object sender, SelectionChangedEventArgs e)
    {
        int i = ResolutionBox.SelectedIndex;
        if (_rendering || i < 0 || i >= _resolutions.Count || Selected is not { } d) return;
        _model.SetResolution(d, _resolutions[i]);
    }

    private void OnRefreshChanged(object sender, SelectionChangedEventArgs e)
    {
        var list = ReferenceEquals(sender, RefreshBox) ? (Selector)RefreshBox : RefreshPicker;
        int i = list.SelectedIndex;
        if (_rendering || !list.IsLoaded || i < 0 || i >= _rates.Count || Selected is not { } d) return;
        _model.SetRefresh(d, _rates[i]);
    }

    private void OnKeep(object sender, RoutedEventArgs e) => _model.Keep();

    private void OnRevert(object sender, RoutedEventArgs e) => _model.Revert();

    private void OnAccurateToggled(object sender, RoutedEventArgs e)
    {
        if (_rendering || Selected is not { } d) return;
        _model.SetAccurate(d, AccurateToggle.IsOn);
    }

    private void OnSetUpColor(object sender, RoutedEventArgs e)
    {
        if (Selected is { } d) _model.SetAccurate(d, true);
    }

    private void OnCompare()
    {
        if (Selected is { } d && CompareButton.Visibility == Visibility.Visible) _model.Compare(d, CompareButton.IsPressed);
    }

    private void OnBuiltInToggled(object sender, RoutedEventArgs e)
    {
        if (_rendering) return;
        _model.SetBuiltIn(BuiltInToggle.IsOn);
        Render();                                              // puts the switch back if nothing changed
    }

    private void OnAutoOffToggled(object sender, RoutedEventArgs e)
    {
        if (!_rendering) _model.SetAutoOff(AutoOffToggle.IsOn);
    }

    private void OnDisplaySettings(object sender, RoutedEventArgs e)
    {
        HidePanel();
        try { Process.Start(new ProcessStartInfo("ms-settings:display") { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception ex) { Log.Write($"open settings: {ex.Message}"); }
    }

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        _settings = true;
        Render();
    }

    private void OnQuit(object sender, RoutedEventArgs e) => _quit();

    // MARK: Settings page actions

    private void OnBack(object sender, RoutedEventArgs e)
    {
        _settings = false;
        Render();
    }

    private void OnStartupToggled(object sender, RoutedEventArgs e)
    {
        if (_rendering) return;
        try { AppModel.StartWithWindows = StartupToggle.IsOn; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Log.Write($"start with Windows: {ex.Message}");
        }
        Render();
    }

    private void OnRestoreToggled(object sender, RoutedEventArgs e)
    {
        if (!_rendering) _model.SetRestore(RestoreToggle.IsOn);
    }

    /// <summary>Escape steps back: Revert a waiting change, leave Settings, then close the panel.</summary>
    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        e.Handled = true;
        if (!_settings && PendingBanner.Visibility == Visibility.Visible) _model.Revert();
        else if (_settings) { _settings = false; Render(); }
        else HidePanel();
    }

    /// <summary>Shows "125%" above the Size slider's thumb instead of the stop's index.</summary>
    private sealed partial class StopLabel(PanelWindow panel) : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            int i = (int)Math.Round(value is double v ? v : 0);
            return i >= 0 && i < panel._stops.Count ? $"{panel._stops[i]}%" : "";
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language) =>
            throw new NotSupportedException();
    }
}
