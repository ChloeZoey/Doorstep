using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Doorstep.Native;

namespace Doorstep.Shell;

internal static partial class Power
{
    private const uint WM_SYSCOMMAND = 0x0112;
    private const nint SC_MONITORPOWER = 0xF170;
    private const nint MonitorOff = 2;
    private const nint HWND_BROADCAST = 0xFFFF;

    public static void Lock() => Win32.LockWorkStation();

    public static void SignOut() => ExitWindowsEx(0 /* EWX_LOGOFF */, 0);

    /// <summary>False on PCs with no sleep state at all, where the menus leave Sleep out as Windows does.</summary>
    public static bool CanSleep { get; } = StartPower_CanSleep();

    public static void Sleep()
    {
        // Some Modern Standby laptops refuse this call; there, turning the display off is what
        // starts sleep.
        if (!SetSuspendState(hibernate: false, force: false, wakeupEventsDisabled: false))
            Win32.PostMessageW(HWND_BROADCAST, WM_SYSCOMMAND, SC_MONITORPOWER, MonitorOff);
    }

    // shutdown.exe holds SeShutdownPrivilege handling for us; /hybrid matches Start's Fast Startup behaviour.
    public static void ShutDown() => RunShutdown("/s /hybrid /t 0");

    public static void Restart() => RunShutdown("/r /t 0");

    private static void RunShutdown(string arguments) =>
        Process.Start(new ProcessStartInfo("shutdown.exe", arguments) { CreateNoWindow = true, UseShellExecute = false })?.Dispose();

    [LibraryImport("StartHook.dll")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvStdcall)])]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool StartPower_CanSleep();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ExitWindowsEx(uint flags, uint reason);

    [LibraryImport("powrprof.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool SetSuspendState(
        [MarshalAs(UnmanagedType.U1)] bool hibernate,
        [MarshalAs(UnmanagedType.U1)] bool force,
        [MarshalAs(UnmanagedType.U1)] bool wakeupEventsDisabled);
}
