using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Doorstep;

public static class Program
{
    public const string SettingsArgument = "--settings";

    [STAThread]
    private static int Main(string[] args)
    {
        // One resident menu per session. Launching the exe again while it runs, or with
        // --settings, opens the settings window in a separate, short-lived process: WinUI keeps
        // a closed window's memory, so hosting it in the menu would grow the menu with every
        // open. When this process exits, all of it goes back to Windows.
        // Programs opened from the menu inherit this folder, and the one we were started in can't
        // be renamed or deleted while we run.
        try
        {
            Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        bool settingsOnly = args.Contains(SettingsArgument, StringComparer.OrdinalIgnoreCase);
        Mutex? menuMutex = null;
        if (!settingsOnly)
        {
            menuMutex = new Mutex(initiallyOwned: true, @"Local\Doorstep.StartMenu", out bool createdNew);
            if (!createdNew)
            {
                menuMutex.Dispose();
                menuMutex = null;
                settingsOnly = true;
            }
        }

        if (settingsOnly)
        {
            using var settingsMutex = new Mutex(initiallyOwned: true, @"Local\Doorstep.Settings", out bool first);
            if (!first)
            {
                SettingsWindow.ActivateExisting();
                return 0;
            }
            App.SettingsOnly = true;
            Run();
            return 0;
        }

        Run();
        GC.KeepAlive(menuMutex);
        return 0;
    }

    private static void Run()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(static callbackParams =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
    }
}
