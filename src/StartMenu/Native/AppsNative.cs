using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Doorstep.Apps;

namespace Doorstep.Native;

internal static unsafe partial class AppsNative
{
    [StructLayout(LayoutKind.Sequential)]
    private struct StartAppInfo
    {
        public char* Name;
        public char* ParsingName;
        public char* Aumid;
        public char* TargetPath;
        public char* IconPath;
    }

    /// <summary>Enumerates shell:AppsFolder. Blocking; call from a background thread.</summary>
    public static List<AppRecord> Enumerate(string iconCacheDir, int iconSize, bool refreshIcons)
    {
        var results = new List<AppRecord>(256);
        var handle = GCHandle.Alloc(results);
        try
        {
            int hr = StartApps_Enumerate(iconCacheDir, iconSize, refreshIcons ? 1 : 0, &OnApp, GCHandle.ToIntPtr(handle));
            Marshal.ThrowExceptionForHR(hr);
        }
        finally
        {
            handle.Free();
        }
        return results;
    }

    public static void Launch(string parsingName, string? verb = null) => StartApps_Invoke(parsingName, verb);

    public static void ShowInFolder(string path) => StartApps_ShowInFolder(path);

    /// <summary>Writes a .lnk to the app's AppsFolder item. Throws on failure.</summary>
    public static void CreateShortcut(string parsingName, string linkPath) =>
        Marshal.ThrowExceptionForHR(StartApps_CreateShortcut(parsingName, linkPath));

    [LibraryImport("StartHook.dll", StringMarshalling = StringMarshalling.Utf16)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvStdcall)])]
    private static partial int StartApps_CreateShortcut(string parsingName, string linkPath);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnApp(StartAppInfo* info, nint context)
    {
        try
        {
            var list = (List<AppRecord>)GCHandle.FromIntPtr(context).Target!;
            list.Add(new AppRecord(
                new string(info->Name),
                new string(info->ParsingName),
                info->Aumid != null ? new string(info->Aumid) : null,
                info->TargetPath != null ? new string(info->TargetPath) : null,
                info->IconPath != null ? new string(info->IconPath) : null));
        }
        catch
        {
            // Never unwind into native code.
        }
    }

    [LibraryImport("StartHook.dll", StringMarshalling = StringMarshalling.Utf16)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvStdcall)])]
    private static partial int StartApps_Enumerate(string iconCacheDir, int iconSize, int refreshIcons,
        delegate* unmanaged[Stdcall]<StartAppInfo*, nint, void> callback, nint context);

    [LibraryImport("StartHook.dll", StringMarshalling = StringMarshalling.Utf16)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvStdcall)])]
    private static partial int StartApps_Invoke(string parsingName, string? verb);

    [LibraryImport("StartHook.dll", StringMarshalling = StringMarshalling.Utf16)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvStdcall)])]
    private static partial int StartApps_ShowInFolder(string path);
}
