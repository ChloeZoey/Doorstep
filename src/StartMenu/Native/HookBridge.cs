using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace Doorstep.Native;

internal enum HookEvent
{
    WinKey = 1,
    StartButton = 2,
    CtrlEsc = 3,
    ButtonsChanged = 4,
}

/// <summary>
/// Receives events from StartHook.dll. The DLL posts to a message-only window created on the UI
/// thread, so handlers run on the UI thread with no extra dispatching and the native hook thread
/// never waits on managed code.
/// </summary>
internal static unsafe partial class HookBridge
{
    private const uint WM_STARTHOOK = Win32.WM_APP + 0x57;
    // Elevated hook host protocol; see StartHookHost.cpp.
    private const uint WM_HOST_HELLO = Win32.WM_APP + 0x59;
    private const uint WM_HOST_TRIGGERS = Win32.WM_APP + 0x60;
    private const uint WM_HOST_QUIT = Win32.WM_APP + 0x61;
    private const uint WM_HOST_GONE = Win32.WM_APP + 0x62; // Posted to ourselves.
    private const string ClassName = "Doorstep.HookBridge";

    private static nint s_hwnd;
    private static Triggers s_triggers = Triggers.WinKey | Triggers.StartButton | Triggers.CtrlEsc;
    private static nint s_host;
    private static System.Diagnostics.Process? s_hostProcess;
    private static long s_lastReceived;

    /// <summary>
    /// True while the elevated hook host is handling input, so the menu also opens over
    /// administrator windows.
    /// </summary>
    public static bool HostAttached => s_host != 0;

    /// <summary>Raised on the UI thread when the hook host attaches or exits.</summary>
    public static event Action? HostChanged;

    /// <summary>Raised on the UI thread. Arguments: event, screen point (StartButton only), detail value.</summary>
    public static event Action<HookEvent, PointInt32, int>? EventReceived;

    [Flags]
    public enum Triggers
    {
        None = 0,
        WinKey = 1,
        StartButton = 2,
        CtrlEsc = 4,
    }

    public static void SetTriggers(Triggers triggers)
    {
        s_triggers = triggers;
        if (s_host != 0)
            Win32.PostMessageW(s_host, WM_HOST_TRIGGERS, (nint)(int)triggers, 0);
        else
            StartHook_SetTriggers((int)triggers);
    }

    /// <summary>
    /// Starts the elevated hook host through its scheduled task, if the installer registered one.
    /// The task runs with highest privileges without a UAC prompt; if it doesn't exist this quietly
    /// does nothing and the in-process hook keeps working for normal windows.
    /// </summary>
    public static void TryStartElevatedHost()
    {
        if (s_host == 0 && !Environment.IsPrivilegedProcess)
            _ = HostTask.StartAsync(() => s_host != 0);
    }

    public static bool IsHostTaskRegistered() => HostTask.IsRegistered();

    private static void OnHostHello(nint host, int pid)
    {
        // Only one hook may handle input, or every Win press would be processed twice.
        if (IsInstalled)
        {
            StartHook_Uninstall();
            IsInstalled = false;
        }
        s_host = host;
        Win32.PostMessageW(host, WM_HOST_TRIGGERS, (nint)(int)s_triggers, 0);

        try
        {
            s_hostProcess = System.Diagnostics.Process.GetProcessById(pid);
            s_hostProcess.EnableRaisingEvents = true;
            s_hostProcess.Exited += (_, _) => Win32.PostMessageW(s_hwnd, WM_HOST_GONE, 0, 0);
        }
        catch
        {
            // Can't watch it: fall back to our own hook now rather than risk a dead menu.
            OnHostGone();
            return;
        }
        HostChanged?.Invoke();
    }

    private static void OnHostGone()
    {
        s_host = 0;
        s_hostProcess?.Dispose();
        s_hostProcess = null;
        if (!IsInstalled && s_hwnd != 0 && StartHook_Install(s_hwnd, WM_STARTHOOK) >= 0)
        {
            IsInstalled = true;
            StartHook_SetTriggers((int)s_triggers);
        }
        HostChanged?.Invoke();
    }

    public static bool IsInstalled { get; private set; }

    public static void Start()
    {
        if (s_hwnd != 0)
            return;

        nint instance = Win32.GetModuleHandleW(null);
        fixed (char* className = ClassName)
        {
            var wc = new Win32.WNDCLASSEXW
            {
                cbSize = (uint)sizeof(Win32.WNDCLASSEXW),
                lpfnWndProc = &WndProc,
                hInstance = instance,
                lpszClassName = className,
            };
            if (Win32.RegisterClassExW(&wc) == 0)
                throw new InvalidOperationException($"RegisterClassEx failed: {Marshal.GetLastPInvokeError()}");

            s_hwnd = Win32.CreateWindowExW(0, className, className, 0, 0, 0, 0, 0, Win32.HWND_MESSAGE, 0, instance, 0);
        }
        if (s_hwnd == 0)
            throw new InvalidOperationException($"CreateWindowEx failed: {Marshal.GetLastPInvokeError()}");

        int hr = StartHook_Install(s_hwnd, WM_STARTHOOK);
        Marshal.ThrowExceptionForHR(hr);
        IsInstalled = true;
    }

    public static void Stop()
    {
        if (s_host != 0)
        {
            Win32.PostMessageW(s_host, WM_HOST_QUIT, 0, 0);
            s_host = 0;
        }
        if (IsInstalled)
        {
            StartHook_Uninstall();
            IsInstalled = false;
        }
        if (s_hwnd != 0)
        {
            Win32.DestroyWindow(s_hwnd);
            s_hwnd = 0;
        }
    }

    public static void RefreshStartButtons() => StartHook_RefreshStartButtons();

    /// <summary>Stopwatch/QPC timestamp of the most recent event as seen inside the hook.</summary>
    public static long LastEventTimestamp => s_host != 0 ? s_lastReceived : StartHook_LastEventTimestamp();

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_STARTHOOK)
        {
            s_lastReceived = System.Diagnostics.Stopwatch.GetTimestamp();
            var evt = (HookEvent)(int)wParam;
            var point = new PointInt32((short)(lParam & 0xFFFF), (short)((lParam >> 16) & 0xFFFF));
            try
            {
                EventReceived?.Invoke(evt, point, (int)lParam);
            }
            catch (Exception ex)
            {
                // Never let an exception unwind into native code.
                Doorstep.Storage.ErrorLog.Write("HookBridge", ex);
            }
            return 0;
        }
        if (msg == WM_HOST_HELLO || msg == WM_HOST_GONE)
        {
            try
            {
                if (msg == WM_HOST_HELLO)
                    OnHostHello(wParam, (int)lParam);
                else
                    OnHostGone();
            }
            catch (Exception ex)
            {
                Doorstep.Storage.ErrorLog.Write("HookBridge", ex);
            }
            return 0;
        }
        return Win32.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    [LibraryImport("StartHook.dll")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvStdcall)])]
    private static partial int StartHook_Install(nint target, uint message);

    [LibraryImport("StartHook.dll")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvStdcall)])]
    private static partial void StartHook_Uninstall();

    [LibraryImport("StartHook.dll")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvStdcall)])]
    private static partial void StartHook_SetTriggers(int triggers);

    [LibraryImport("StartHook.dll")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvStdcall)])]
    private static partial void StartHook_RefreshStartButtons();

    [LibraryImport("StartHook.dll")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvStdcall)])]
    private static partial long StartHook_LastEventTimestamp();
}

/// <summary>The elevated hook host's scheduled task (kept out of the unsafe class: it's async).</summary>
internal static class HostTask
{
    public const string Name = @"\Doorstep\HookHost";

    public static async Task StartAsync(Func<bool> attached)
    {
        // A host left over from a previous run exits within 2 s of its menu closing; retry once
        // in case this run raced it.
        for (int attempt = 0; attempt < 2 && !attached(); attempt++)
        {
            if (!await Task.Run(() => Schtasks($"/run /tn \"{Name}\"")))
                return;
            await Task.Delay(3000);
        }
    }

    /// <summary>Blocks briefly; call off the UI thread.</summary>
    public static bool IsRegistered() => Schtasks($"/query /tn \"{Name}\"");

    private static bool Schtasks(string arguments)
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("schtasks.exe", arguments)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            });
            if (process is null)
                return false;
            if (!process.WaitForExit(5000))
                return false;
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}