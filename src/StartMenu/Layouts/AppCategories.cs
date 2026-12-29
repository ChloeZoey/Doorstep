using Doorstep.Apps;

namespace Doorstep.Layouts;

/// <summary>
/// Sorts apps into categories like a Linux desktop's menu (Office, Internet, Graphics…). Windows
/// apps don't say what they are, so this goes by well-known names, then by the Start menu folder
/// the app sits in; whatever is left is a Utility.
/// </summary>
internal static class AppCategories
{
    public sealed record Category(string Name, string Glyph, string[] Keywords);

    public static readonly Category[] All =
    [
        new("Internet", "", ["edge", "chrome", "firefox", "brave", "opera", "vivaldi", "outlook", "mail", "thunderbird", "teams", "zoom", "discord", "slack", "skype", "telegram", "whatsapp", "signal", "onedrive", "dropbox", "remote desktop", "putty", "filezilla", "qbittorrent", "phone link", "quick assist", "helium", "localsend", "librewolf", "tor browser"]),
        new("Office", "", ["word", "excel", "powerpoint", "onenote", "access", "publisher", "visio", "project", "libreoffice", "acrobat", "pdf", "notepad", "wordpad", "sticky notes", "microsoft to do", "calendar", "journal", "office", "obsidian", "notion", "evernote"]),
        new("Graphics", "", ["paint", "photos", "snipping", "gimp", "inkscape", "photoshop", "illustrator", "lightroom", "krita", "blender", "camera", "clipchamp", "affinity", "figma", "sharex", "greenshot", "irfanview", "3d"]),
        new("Multimedia", "", ["media player", "music", "video", "vlc", "spotify", "sound recorder", "voice recorder", "movies", "audacity", "obs", "itunes", "foobar", "handbrake", "plex", "groove", "mpv", "mpc", "mpc-hc", "mpc-qt", "kodi", "foobar2000"]),
        new("Development", "", ["visual studio", "code", "terminal", "powershell", "command prompt", "git", "python", "node", "sdk", "debug", "verifier", "android studio", "jetbrains", "intellij", "pycharm", "rider", "wsl", "ubuntu", "docker", "postman", "sql", "dev home", "notepad++", "sublime", "windbg", "vscodium", "cursor", "github desktop"]),
        new("Games", "", ["xbox", "game", "steam", "solitaire", "minecraft", "epic", "gog", "battle.net", "ea app", "ubisoft", "riot"]),
        new("System", "", ["settings", "control panel", "task manager", "file explorer", "registry", "event viewer", "services", "disk", "defrag", "system", "windows tools", "security", "recovery", "cleanup", "store", "computer management", "resource monitor", "performance", "administrative", "device manager", "firewall", "backup", "update", "magnifier", "narrator", "on-screen keyboard", "character map", "get help", "tips", "voice access", "live captions", "defragment", "memory diagnostic", "simplewall", "steps recorder"]),
        new("Utilities", "", []),
    ];

    public static Category Utilities => All[^1];

    // Start menu folders that say what's inside, for apps no name matched.
    private static readonly (string Folder, string Category)[] FolderHints =
    [
        ("accessibility", "System"), ("administrative tools", "System"), ("windows tools", "System"),
        ("system tools", "System"), ("windows powershell", "Development"), ("games", "Games"),
        ("microsoft office", "Office"), ("development", "Development"), ("visual studio", "Development"),
    ];

    // Windows' own programs, whose names are different in each language: by the start of their app
    // ID, or the file they start. (Other makers' names are mostly the same everywhere.)
    private static readonly (string Category, string[] Ids)[] WindowsApps =
    [
        ("Internet", ["Microsoft.OutlookForWindows", "microsoft.windowscommunicationsapps", "Microsoft.YourPhone", "MicrosoftCorporationII.QuickAssist", "Microsoft.Windows.RemoteDesktop", "Microsoft.Office.OcPubMgr."]),
        ("Office", ["Microsoft.WindowsNotepad", "Microsoft.MicrosoftStickyNotes", "Microsoft.Todos", "Microsoft.MicrosoftJournal", "notepad.exe", "wordpad.exe"]),
        ("Graphics", ["Microsoft.Paint", "Microsoft.MSPaint", "Microsoft.Windows.Photos", "Microsoft.ScreenSketch", "Microsoft.WindowsCamera", "Microsoft.Microsoft3DViewer", "mspaint.exe", "snippingtool.exe"]),
        ("Multimedia", ["Microsoft.ZuneMusic", "Microsoft.ZuneVideo", "Microsoft.WindowsSoundRecorder", "Microsoft.Windows.MediaPlayer32"]),
        ("Development", ["Microsoft.WindowsTerminal", "Microsoft.Windows.DevHome", "cmd.exe", "powershell.exe", "powershell_ise.exe"]),
        ("Games", ["Microsoft.GamingApp", "Microsoft.Xbox", "Microsoft.MicrosoftSolitaireCollection"]),
        ("System", ["windows.immersivecontrolpanel", "Microsoft.Windows.ControlPanel", "Microsoft.Windows.Explorer", "Microsoft.WindowsStore",
            "Microsoft.SecHealthUI", "Microsoft.GetHelp", "Microsoft.Getstarted", "Microsoft.Windows.AdministrativeTools", "taskmgr.exe"]),
    ];

    private static Category? OfWindowsApp(AppEntry app)
    {
        string? program = app.HasFileTarget ? Path.GetFileName(app.Record.TargetPath) : null;
        foreach (var (category, ids) in WindowsApps)
        {
            foreach (string id in ids)
            {
                bool match = id.EndsWith(".exe", StringComparison.Ordinal)
                    // (A shortcut that starts cmd.exe with something to run isn't the Command Prompt; its ID says which it is.)
                    ? id.Equals(program, StringComparison.OrdinalIgnoreCase) && app.ParsingName.EndsWith(id, StringComparison.OrdinalIgnoreCase)
                    : app.ParsingName.StartsWith(id, StringComparison.OrdinalIgnoreCase);
                if (match)
                    return All.First(c => c.Name == category);
            }
        }
        return KnownPrograms.IsAccessibility(app) || KnownPrograms.IsTool(app) && !app.ParsingName.StartsWith("Microsoft.Office.", StringComparison.OrdinalIgnoreCase) ||
            app.HasFileTarget && app.Record.TargetPath!.EndsWith(".msc", StringComparison.OrdinalIgnoreCase)
                ? All.First(c => c.Name == "System") : null;
    }

    /// <summary>The app's category. <paramref name="folder"/> is its Start menu folder, if known.</summary>
    public static Category Of(AppEntry app, string? folder = null)
    {
        if (OfWindowsApp(app) is { } known)
            return known;
        string name = app.Name.ToLowerInvariant();
        // Phrases before single words ("Voice access" is about accessibility, not Microsoft
        // Access), and categories in order ("Outlook" is mail before it's Office).
        foreach (bool phrases in (bool[])[true, false])
        foreach (var category in All)
        {
            foreach (string keyword in category.Keywords)
            {
                if (keyword.Contains(' ') != phrases)
                    continue;
                if (IsWordIn(name, keyword))
                {
                    if (category.Name == "Office" && keyword == "notepad" && name.Contains("++", StringComparison.Ordinal))
                        continue;
                    return category;
                }
            }
        }
        if (folder is not null)
        {
            string lower = folder.ToLowerInvariant();
            foreach (var (hint, categoryName) in FolderHints)
            {
                if (lower.Contains(hint, StringComparison.Ordinal))
                    return All.First(c => c.Name == categoryName);
            }
        }
        return Utilities;
    }

    // Whole words only (a plural is fine): "access" isn't in "Accessibility", "game" is in "Games".
    private static bool IsWordIn(string text, string word)
    {
        int index = 0;
        while ((index = text.IndexOf(word, index, StringComparison.Ordinal)) >= 0)
        {
            bool start = index == 0 || !char.IsLetterOrDigit(text[index - 1]);
            int end = index + word.Length;
            bool finish = end == text.Length || !char.IsLetter(text[end]) ||
                (text[end] == 's' && (end + 1 == text.Length || !char.IsLetter(text[end + 1])));
            if (start && finish)
                return true;
            index++;
        }
        return false;
    }
}
