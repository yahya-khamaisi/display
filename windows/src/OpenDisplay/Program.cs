using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using OpenDisplay.Native;

namespace OpenDisplay;

/// <summary>
/// OpenDisplay.exe             opens the panel (and starts the app if it isn't running)
/// OpenDisplay.exe --tray      starts in the notification area only (used at sign-in)
/// OpenDisplay.exe --selftest  checks what the app sees, changes nothing, writes a report
/// </summary>
public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // The elevated copy ColorProfiles starts for the one step that needs administrator rights.
        if (args is ["--install-profile", var path]) return ColorProfiles.InstallElevated(path);
        if (args.Contains("--selftest") || args.Contains("--self-test")) return SelfTest.Run();

        using var instance = new SingleInstance();
        if (!instance.IsFirst)
        {
            // Already running (maybe with its icon tucked away in the overflow): show its panel.
            instance.SignalFirst();
            return 0;
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        // The parameter needs a name: a lone "_" is a real parameter, not a discard.
        Application.Start(p =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App(instance, showPanel: !args.Contains("--tray"));
        });
        return 0;
    }
}

/// <summary>One copy per signed-in user. A second launch asks the first to show its panel.</summary>
public sealed class SingleInstance : IDisposable
{
    private const string Name = "OpenDisplay.7c1e5b2a";
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _show;
    private RegisteredWaitHandle? _wait;

    public bool IsFirst { get; }

    public SingleInstance()
    {
        _mutex = new Mutex(initiallyOwned: true, $@"Local\{Name}", out bool created);
        IsFirst = created;
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{Name}.Show");
    }

    /// <summary>
    /// This launch was started by the person, so it may bring a window to the front. It passes
    /// that right on, or the running copy's panel would only flash in the taskbar.
    /// </summary>
    public void SignalFirst()
    {
        AllowSetForegroundWindow(-1 /* ASFW_ANY */);
        _show.Set();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>Calls <paramref name="onShow"/> (on a worker thread) whenever another launch asks.</summary>
    public void Listen(Action onShow) =>
        _wait = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => onShow(), null, Timeout.Infinite, executeOnlyOnce: false);

    public void Dispose()
    {
        _wait?.Unregister(null);
        _show.Dispose();
        if (IsFirst) _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
