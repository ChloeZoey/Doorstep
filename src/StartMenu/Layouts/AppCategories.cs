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

    /// <summary>The app's category. <paramref name="folder"/> is its Start menu folder, if known.</summary>
    public static Category Of(AppEntry app, string? folder = null)
    {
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
