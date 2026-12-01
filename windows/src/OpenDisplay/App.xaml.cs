using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using OpenDisplay.Native;

namespace OpenDisplay;

/// <summary>Open Display lives in the notification area: one icon, one panel, no other windows.</summary>
public partial class App : Application
{
    private readonly SingleInstance _instance;
    private readonly bool _showPanel;
    private AppModel? _model;
    private PanelWindow? _panel;
    private TrayIcon? _tray;
    private bool _quitting;

    public App(SingleInstance instance, bool showPanel)
    {
        _instance = instance;
        _showPanel = showPanel;
        InitializeComponent();
        UnhandledException += (_, e) => Log.Write($"unhandled: {e.Exception}");
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var ui = DispatcherQueue.GetForCurrentThread();
        var model = new AppModel(ui);
        var tray = new TrayIcon("Open Display");
        var panel = new PanelWindow(model, tray.Anchor, Quit);
        (_model, _tray, _panel) = (model, tray, panel);

        tray.Selected += _ => panel.Toggle();
        tray.MenuChosen += command =>
        {
            switch (command)
            {
                case TrayIcon.Command.Open: panel.ShowPanel(); break;
                case TrayIcon.Command.Settings: panel.ShowPanel(settings: true); break;
                case TrayIcon.Command.Quit: Quit(); break;
            }
        };
        tray.DisplaysChanged += model.OnDisplayChange;
        tray.SessionEnding += model.Save;

        model.Start();
        _instance.Listen(() => ui.TryEnqueue(() => panel.ShowPanel()));
        Log.Write($"started {Environment.ProcessPath} · {model.Summary}");

        // Windows 11 puts a new tray icon in the overflow, so a manual launch opens the panel.
        if (_showPanel) panel.ShowPanel();
    }

    private void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        _model?.Stop();
        _tray?.Dispose();
        _panel?.CloseForQuit();
        Exit();
    }
}
