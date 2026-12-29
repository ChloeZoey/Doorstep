using Microsoft.UI.Xaml;
using Windows.Graphics;
using Doorstep.Apps;
using Doorstep.Native;
using Doorstep.Search;
using Doorstep.Settings;
using Doorstep.Storage;

namespace Doorstep;

public partial class App : Application
{
    private StartWindow? _window;
    private AppCatalog? _catalog;
    private StateStore? _state;
    private SettingsService? _settings;
    private ShellWorker? _shellWorker;
    private RecommendedService? _recommended;

    public App()
    {
        InitializeComponent();
        // Log and keep running: a bad search result or icon shouldn't take the Start menu down.
        UnhandledException += (_, e) =>
        {
            ErrorLog.Write("Unhandled", e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                ErrorLog.Write("Fatal", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            ErrorLog.Write("Task", e.Exception);
            e.SetObserved();
        };
    }

    public static new App Current => (App)Application.Current;

    /// <summary>This process only shows the settings window (see Program).</summary>
    internal static bool SettingsOnly { get; set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        AppPaths.Ensure();

        if (SettingsOnly)
        {
            // Changes are written to settings.json; the running menu reloads them live.
            var settings = new SettingsService(dispatcher);
            settings.Load();
            var window = new SettingsWindow(settings);
            window.Closed += (_, _) =>
            {
                settings.Dispose(); // Writes any change still waiting for its save.
                Exit();
            };
            window.BringToFront();
            return;
        }
        _settings = new SettingsService(dispatcher);
        _settings.Load();
        _state = new StateStore(dispatcher);
        _state.Load();
        _catalog = new AppCatalog(dispatcher);
        _catalog.SetHidden(_settings.Current.HiddenApps);
        _catalog.SetListing(_settings.Current.Layout.TidyAppList, _settings.Current.Layout.OneAppPerFolder, _settings.Current.Layout.FoldersFirst);
        _settings.Changed += _ =>
        {
            _catalog?.SetHidden(_settings.Current.HiddenApps);
            _catalog?.SetListing(_settings.Current.Layout.TidyAppList, _settings.Current.Layout.OneAppPerFolder, _settings.Current.Layout.FoldersFirst);
        };
        _shellWorker = new ShellWorker();
        _recommended = new RecommendedService(_shellWorker, _catalog, _state, _settings, dispatcher);

        _window = new StartWindow(_catalog, _state, _settings, new SearchEngine(_shellWorker), _recommended, _shellWorker);
        _catalog.Start(); // Publishes the cached snapshot synchronously, then rescans in the background.
        _ = _recommended.RefreshFilesAsync();
        _window.Prewarm();

        HookBridge.EventReceived += OnHookEvent;
        try
        {
            HookBridge.Start();
            ApplyTriggers();
            HookBridge.TryStartElevatedHost();
            _settings.Changed += _ => ApplyTriggers();
        }
        catch (Exception ex)
        {
            _window.SetStatus($"Hook failed: {ex.Message}");
        }
    }

    private void ApplyTriggers()
    {
        var behavior = _settings!.Current.Behavior;
        var triggers = HookBridge.Triggers.None;
        if (behavior.OpenOnWinKey)
            triggers |= HookBridge.Triggers.WinKey;
        if (behavior.OpenOnStartButton)
            triggers |= HookBridge.Triggers.StartButton;
        if (behavior.OpenOnCtrlEsc)
            triggers |= HookBridge.Triggers.CtrlEsc;
        HookBridge.SetTriggers(triggers);
    }

    private void OnHookEvent(HookEvent evt, PointInt32 point, int detail)
    {
        if (_window is null)
            return;

        switch (evt)
        {
            case HookEvent.WinKey:
            case HookEvent.CtrlEsc:
                _window.Toggle(anchor: null, HookBridge.LastEventTimestamp);
                break;
            case HookEvent.StartButton:
                _window.Toggle(point, HookBridge.LastEventTimestamp);
                break;
            case HookEvent.ButtonsChanged:
                _window.StartButtonCount = detail;
                break;
        }
    }

    /// <summary>
    /// Opens the settings window in its own process (see Program for why). Call while the menu
    /// still has the foreground, so the new process may take it.
    /// </summary>
    public void OpenSettings()
    {
        try
        {
            Win32.AllowSetForegroundWindow(-1); // ASFW_ANY
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, Program.SettingsArgument)
            {
                UseShellExecute = false,
            })?.Dispose();
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Open settings", ex);
        }
    }
    public void Quit()
    {
        HookBridge.Stop();
        _state?.Save(synchronous: true);
        _settings?.Dispose();
        _catalog?.Dispose();
        _recommended?.Dispose();
        _shellWorker?.Dispose();
        if (_window is not null)
        {
            _window.Quitting = true;
            _window.Close();
        }
        Exit();
    }
}
