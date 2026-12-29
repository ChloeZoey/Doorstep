using Microsoft.Win32;

namespace Doorstep.Shell;

/// <summary>Start with Windows: a per-user Run key value pointing at this exe.</summary>
internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    // Where Task Manager's Startup page keeps what the user turned off there; Windows skips those
    // even though the Run value is still in place. An odd first byte means off.
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ValueName = "Doorstep";

    private static string Command => $"\"{Environment.ProcessPath}\"";

    /// <summary>On, and pointing at this copy of the app (not an older install elsewhere).</summary>
    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            return key?.GetValue(ValueName) is string value &&
                   string.Equals(value, Command, StringComparison.OrdinalIgnoreCase) &&
                   !(approved?.GetValue(ValueName) is byte[] { Length: > 0 } state && (state[0] & 1) != 0);
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
            key.SetValue(ValueName, Command);
        else
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
        approved?.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
