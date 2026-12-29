namespace Doorstep.Apps;

/// <summary>First-run pins: well-known apps, in this order, if installed.</summary>
internal static class DefaultPins
{
    // Matched case-insensitively against the start of the parsing name / AUMID.
    private static readonly string[] Preferred =
    [
        "MSEdge",
        "Microsoft.Windows.Explorer",
        "windows.immersivecontrolpanel",
        "Microsoft.WindowsStore",
        "Microsoft.Windows.Photos",
        "Microsoft.WindowsTerminal",
        "Microsoft.WindowsNotepad",
        "Microsoft.WindowsCalculator",
        "Microsoft.Paint",
        "Microsoft.ScreenSketch",
        "Microsoft.OutlookForWindows",
        "Microsoft.Office.OUTLOOK.EXE",
        "Microsoft.Office.WINWORD.EXE",
        "Microsoft.Office.EXCEL.EXE",
        "Microsoft.Office.POWERPNT.EXE",
        "Microsoft.WindowsAlarms",
        "Microsoft.Todos",
        "Microsoft.MicrosoftStickyNotes",
    ];

    public static List<string> Resolve(IReadOnlyList<AppEntry> apps)
    {
        var result = new List<string>();
        foreach (string prefix in Preferred)
        {
            var match = apps.FirstOrDefault(a =>
                a.ParsingName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                (a.Record.Aumid?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ?? false));
            if (match is not null && !result.Contains(match.ParsingName, StringComparer.OrdinalIgnoreCase))
                result.Add(match.ParsingName);
        }
        return result;
    }
}
