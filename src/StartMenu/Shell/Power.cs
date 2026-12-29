using System.Diagnostics;
using System.Runtime.InteropServices;
using Doorstep.Native;

namespace Doorstep.Shell;

internal static partial class Power
{
    public static void Lock() => Win32.LockWorkStation();

    public static void SignOut() => ExitWindowsEx(0 /* EWX_LOGOFF */, 0);

    public static void Sleep() => SetSuspendState(hibernate: false, force: false, wakeupEventsDisabled: false);

    // shutdown.exe holds SeShutdownPrivilege handling for us; /hybrid matches Start's Fast Startup behaviour.
    public static void ShutDown() => RunShutdown("/s /hybrid /t 0");

    public static void Restart() => RunShutdown("/r /t 0");

    private static void RunShutdown(string arguments) =>
        Process.Start(new ProcessStartInfo("shutdown.exe", arguments) { CreateNoWindow = true, UseShellExecute = false })?.Dispose();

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
