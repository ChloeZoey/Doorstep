using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Doorstep.Native;

internal sealed record FileHit(string Path, string Name, bool IsFolder, DateTime? Time);

/// <summary>
/// Windows Search, recent files, jump lists and file icons from StartHook.dll. Every call blocks;
/// use them from <see cref="Doorstep.Search.ShellWorker"/>.
/// </summary>
internal static unsafe partial class FilesNative
{
    [StructLayout(LayoutKind.Sequential)]
    private struct StartFileInfo
    {
        public char* Path;
        public char* Name;
        public int IsFolder;
        public long Time;
    }

    /// <summary>Returns null if Windows Search is unavailable (service off, or an index error).</summary>
    public static List<FileHit>? Search(string query, int max)
    {
        var hits = new List<FileHit>();
        int hr = Collect(hits, (callback, context) => StartFiles_Search(query, max, callback, context));
        return hr < 0 ? null : hits;
    }

    public static List<FileHit> Recent(int max)
    {
        var hits = new List<FileHit>();
        Collect(hits, (callback, context) => StartFiles_Recent(max, callback, context));
        return hits;
    }

    public static List<FileHit> JumpList(string appId, int max)
    {
        var hits = new List<FileHit>();
        Collect(hits, (callback, context) => StartFiles_JumpList(appId, max, callback, context));
        return hits;
    }

    public static string? GetIcon(string path, string iconDir, int size)
    {
        char* buffer = stackalloc char[1024];
        return StartFiles_GetIcon(path, iconDir, size, buffer, 1024) >= 0 ? new string(buffer) : null;
    }

    /// <summary>
    /// ShellExecuteEx on a background thread; returns immediately. Without a directory, a file
    /// opens in its own folder, as from File Explorer: scripts often rely on it.
    /// </summary>
    public static void Execute(string file, string? parameters = null, string? verb = null, string? directory = null) =>
        StartShell_Execute(file, parameters, verb,
            directory ?? (System.IO.Path.IsPathFullyQualified(file) ? System.IO.Path.GetDirectoryName(file) : null));

    private static int Collect(List<FileHit> hits, Func<nint, nint, int> call)
    {
        var handle = GCHandle.Alloc(hits);
        try
        {
            delegate* unmanaged[Stdcall]<StartFileInfo*, nint, void> callback = &OnFile;
            return call((nint)callback, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnFile(StartFileInfo* info, nint context)
    {
        try
        {
            var list = (List<FileHit>)GCHandle.FromIntPtr(context).Target!;
            list.Add(new FileHit(
                new string(info->Path),
                new string(info->Name),
                info->IsFolder != 0,
                info->Time > 0 ? DateTime.FromFileTimeUtc(info->Time) : null));
        }
        catch
        {
            // Never unwind into native code.
        }
    }

    [LibraryImport("StartHook.dll", StringMarshalling = StringMarshalling.Utf16)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvStdcall)])]
    private static partial int StartFiles_Search(string query, int maxResults, nint callback, nint context);

    [LibraryImport("StartHook.dll")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvStdcall)])]
    private static partial int StartFiles_Recent(int maxResults, nint callback, nint context);

    [LibraryImport("StartHook.dll", StringMarshalling = StringMarshalling.Utf16)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvStdcall)])]
    private static partial int StartFiles_JumpList(string appId, int maxResults, nint callback, nint context);

    [LibraryImport("StartHook.dll", StringMarshalling = StringMarshalling.Utf16)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvStdcall)])]
    private static partial int StartFiles_GetIcon(string path, string iconDir, int size, char* buffer, int bufferChars);

    [LibraryImport("StartHook.dll", StringMarshalling = StringMarshalling.Utf16)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvStdcall)])]
    private static partial int StartShell_Execute(string file, string? parameters, string? verb, string? directory);
}
