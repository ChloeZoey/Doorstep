using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Windows.System;

namespace Doorstep.Shell;

internal static partial class UserInfo
{
    public sealed record Result(string DisplayName, string? PicturePath);

    /// <summary>Best-effort display name and account picture. Never throws.</summary>
    public static async Task<Result> GetAsync()
    {
        // Off the UI thread: on a work PC away from its network, the name can wait for a domain
        // controller that isn't there.
        var (name, picture) = await Task.Run(() =>
            (GetWin32DisplayName() ?? Environment.UserName, GetRegistryPicturePath()));

        try
        {
            var users = await User.FindAllAsync(UserType.LocalUser, UserAuthenticationStatus.LocallyAuthenticated);
            if (users.Count > 0 && await users[0].GetPropertyAsync(KnownUserProperties.DisplayName) is string display &&
                !string.IsNullOrWhiteSpace(display))
            {
                name = display;
            }
        }
        catch
        {
            // Not available to every process type; the Win32 values above stand.
        }
        return new Result(name, picture);
    }

    private static unsafe string? GetWin32DisplayName()
    {
        const int NameDisplay = 3;
        char* buffer = stackalloc char[256];
        uint size = 256;
        return GetUserNameExW(NameDisplay, buffer, ref size) && size > 1 ? new string(buffer, 0, (int)size) : null;
    }

    private static string? GetRegistryPicturePath()
    {
        try
        {
            string? sid = WindowsIdentity.GetCurrent().User?.Value;
            if (sid is null)
                return null;
            using var key = Registry.LocalMachine.OpenSubKey(
                $@"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\{sid}");
            foreach (string value in (string[])["Image192", "Image208", "Image240", "Image96", "Image448"])
            {
                if (key?.GetValue(value) is string path && File.Exists(path))
                    return path;
            }
        }
        catch
        {
        }
        return null;
    }

    [LibraryImport("secur32.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static unsafe partial bool GetUserNameExW(int format, char* buffer, ref uint size);
}
