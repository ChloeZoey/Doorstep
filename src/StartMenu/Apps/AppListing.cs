using Doorstep.Storage;

namespace Doorstep.Apps;

/// <summary>What an entry in the Start Menu folders is, for tidying the app list.</summary>
internal enum AppKind
{
    /// <summary>Something people open day to day.</summary>
    App,

    /// <summary>
    /// Administrative, developer and maintenance tools: Windows keeps these out of All apps (in
    /// Windows Tools) or in folders. Shown last, in their own section.
    /// </summary>
    Tool,

    /// <summary>Not a program: a readme, licence, help file, web link or uninstaller.</summary>
    Extra,
}

/// <summary>
/// How the app list is shown: which apps are listed, which go in the Tools section at the end, and
/// with "one app per folder", each program folder's main app with the rest behind it ("More
/// from …"). Built from the flat app list plus the Start Menu folder each shortcut lives in.
/// Search still covers every app.
/// </summary>
internal sealed class AppListing
{
    public static readonly AppListing Empty = new([], [], [], [], new(), new(), new(), [], false, false);

    // The folders are known by their names on disk, which for Windows' own are in English
    // everywhere. FolderName gives the one to show.
    private IReadOnlyDictionary<string, string> _folderNames = new Dictionary<string, string>();

    private readonly Dictionary<AppEntry, AppKind> _kinds;
    private readonly Dictionary<AppEntry, string> _folders;
    private readonly Dictionary<AppEntry, (string Folder, List<AppEntry> Others)> _more;
    private readonly HashSet<AppEntry> _folded, _lifted;
    private readonly bool _tidy, _onePerFolder;

    private AppListing(IReadOnlyList<AppEntry> listed, IReadOnlyList<(string Name, IReadOnlyList<AppEntry> Apps)> listFolders,
        IReadOnlyList<AppEntry> tools, IReadOnlyList<AppEntry> folded,
        Dictionary<AppEntry, AppKind> kinds, Dictionary<AppEntry, string> folders,
        Dictionary<AppEntry, (string, List<AppEntry>)> more, HashSet<AppEntry> lifted, bool tidy, bool onePerFolder)
    {
        _lifted = lifted;
        _folded = new HashSet<AppEntry>(folded);
        _onePerFolder = onePerFolder;
        Listed = listed;
        ListFolders = listFolders;
        Tools = tools;
        Folded = folded;
        _kinds = kinds;
        _folders = folders;
        _more = more;
        _tidy = tidy;
    }

    /// <summary>The apps the lists show, A to Z (everything when tidying is off).</summary>
    public IReadOnlyList<AppEntry> Listed { get; }

    /// <summary>Tools, A to Z, for a section after the apps. Empty when tidying is off.</summary>
    public IReadOnlyList<AppEntry> Tools { get; }

    /// <summary>
    /// Folders for A-to-Z lists that can show them (Windows 11 and 10): Accessibility, as Windows
    /// 11 has it. Their apps aren't in <see cref="Listed"/>.
    /// </summary>
    public IReadOnlyList<(string Name, IReadOnlyList<AppEntry> Apps)> ListFolders { get; }

    /// <summary>Listed with the folders' apps among them, then Tools: for lists without folders or sections.</summary>
    public IEnumerable<AppEntry> InOrder => Listed.Concat(ListFolders.SelectMany(f => f.Apps))
        .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).Concat(Tools);

    /// <summary>Apps left out only because they're behind their folder's main app.</summary>
    public IReadOnlyList<AppEntry> Folded { get; }

    public AppKind KindOf(AppEntry app) => _kinds.GetValueOrDefault(app);

    /// <summary>The app's folder below Start Menu\Programs, e.g. "7-Zip"; null at the top.</summary>
    public string? FolderOf(AppEntry app) => _folders.GetValueOrDefault(app);

    /// <summary>For a program folder's main app: the folder's name and its other entries.</summary>
    public (string Folder, IReadOnlyList<AppEntry> Others)? MoreFrom(AppEntry app) =>
        _more.TryGetValue(app, out var more) ? (more.Folder, more.Others) : null;

    /// <summary>
    /// The name Windows shows for a folder path (on disk "Accessories", in German "Zubehör").
    /// </summary>
    public string FolderName(string path) => NameOf(path, _folderNames);

    private static string NameOf(string path, IReadOnlyDictionary<string, string> names)
    {
        // Windows 7's tree has the folders of tools inside our own Tools.
        string onDisk = path.StartsWith(ToolsSection + "\\", StringComparison.Ordinal) ? path[(ToolsSection.Length + 1)..] : path;
        return names.TryGetValue(onDisk, out string? name) ? name : LastSegment(path);
    }

    /// <summary>
    /// Where the app goes in a classic All Programs tree: a folder path ("" for the top), or null
    /// to leave it out. A folder's main app moves up in its folder's place (one app per folder);
    /// tidying drops readmes and the like, and gathers tools left at the top into "Tools".
    /// </summary>
    public string? TreePath(AppEntry app)
    {
        if (_lifted.Contains(app))
            return "";
        if (_folded.Contains(app))
            return null;
        if (_tidy && KindOf(app) == AppKind.Extra)
            return null;
        string folder = FolderOf(app) ?? "";
        if (_tidy && folder.Length == 0 && KindOf(app) == AppKind.Tool)
            return ToolsFolder;
        // Windows installs some of these at the top and some in Accessibility; Windows 11's own
        // menu shows them all in the folder.
        if (_tidy && folder.Length == 0 && KnownPrograms.IsAccessibility(app))
            return AccessibilityFolder;
        return folder;
    }

    public const string AccessibilityFolder = "Accessibility";

    /// <summary>
    /// Like <see cref="TreePath"/>, but with every tool inside one "Tools" folder, in its own
    /// folder there (Tools\Administrative Tools...), as the A-to-Z lists' Tools section has them.
    /// </summary>
    public string? TreePathWithToolsFolder(AppEntry app)
    {
        string? path = TreePath(app);
        if (path is null || !_tidy || KindOf(app) != AppKind.Tool || _lifted.Contains(app))
            return path;
        return ToolsSection + "\\" + path;
    }

    /// <summary>The A-to-Z lists' section of tools, and the folder that gathers them in Windows 7.</summary>
    public const string ToolsSection = "Tools";


    public const string ToolsFolder = "Other tools";

    /// <summary>Lists with folders put them before the apps (else after).</summary>
    public bool FoldersFirst { get; init; }

    public static AppListing Build(IReadOnlyList<AppEntry> apps, IReadOnlyDictionary<string, string> shortcutFolders,
        bool tidy, bool onePerFolder, bool foldersFirst = false, IReadOnlyDictionary<string, string>? folderNames = null)
    {
        folderNames ??= new Dictionary<string, string>();
        var kinds = new Dictionary<AppEntry, AppKind>();
        var folders = new Dictionary<AppEntry, string>();
        foreach (var app in apps)
        {
            string? folder = !app.IsPackaged && shortcutFolders.TryGetValue(app.Name, out var f) ? PickFolder(app, f, apps, shortcutFolders) : null;
            if (folder is not null)
                folders[app] = folder;
            kinds[app] = Classify(app, folder);
        }

        // Program folders (a vendor's "7-Zip", "Control4"), not Windows' own groupings.
        var more = new Dictionary<AppEntry, (string, List<AppEntry>)>();
        var folded = new HashSet<AppEntry>();
        var lifted = new HashSet<AppEntry>();
        if (tidy || onePerFolder)
        {
            foreach (var group in apps.Where(folders.ContainsKey).GroupBy(a => TopFolder(folders[a]), StringComparer.CurrentCultureIgnoreCase))
            {
                if (IsWindowsFolder(group.Key))
                    continue;
                var members = group.ToList();
                if (MainApp(members, folders, kinds) is not var (main, sure))
                    continue;
                // What goes behind the main app. Never links that start something else (a game in
                // Steam). When the main app is a guess (a vendor's folder with several products),
                // only what belongs to the same program.
                bool Behind(AppEntry a) => a != main && (kinds[a] == AppKind.Extra ||
                    (!IsLink(a.Record.TargetPath) && (sure || SameProgram(a, main))));
                if (onePerFolder && members.All(a => a == main || Behind(a)))
                    lifted.Add(main); // Out of its folder, in the folder's place. If others stay, so does it.
                // Shortcuts installed both for this user and for everyone: one of each name.
                var names = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase) { main.Name };
                var others = members.Where(a => Behind(a) && names.Add(a.Name))
                    .OrderBy(a => kinds[a] == AppKind.Extra ? 1 : 0)
                    .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                // Without one app per folder, only what tidying hides is worth a "More from".
                if (others.Count == 0 || (!onePerFolder && !others.Any(a => kinds[a] == AppKind.Extra)))
                    continue;
                string at = Score(Normalize(main.Name), Normalize(LastSegment(folders[main]))) > 0 ? folders[main] : group.Key;
                more[main] = (NameOf(at, folderNames), others);
                if (onePerFolder)
                {
                    foreach (var other in members.Where(Behind))
                        folded.Add(other);
                }
            }
        }

        var listed = new List<AppEntry>();
        var tools = new List<AppEntry>();
        var accessibility = new List<AppEntry>();
        foreach (var app in apps)
        {
            if (folded.Contains(app))
                continue;
            if (!tidy)
                listed.Add(app);
            else if (kinds[app] == AppKind.App && (KnownPrograms.IsAccessibility(app) ||
                     (folders.TryGetValue(app, out var at) && TopFolder(at).Equals(AccessibilityFolder, StringComparison.CurrentCultureIgnoreCase))))
                accessibility.Add(app);
            else if (kinds[app] == AppKind.App)
                listed.Add(app);
            else if (kinds[app] == AppKind.Tool)
                tools.Add(app);
        }
        var listFolders = new List<(string, IReadOnlyList<AppEntry>)>();
        if (accessibility.Count > 1)
            listFolders.Add((NameOf(AccessibilityFolder, folderNames), accessibility));
        else
            listed.AddRange(accessibility); // (Sorted below with the rest.)
        if (accessibility.Count == 1)
            listed.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return new AppListing(listed, listFolders, tools, apps.Where(folded.Contains).ToList(), kinds, folders, more, lifted, tidy, onePerFolder)
        {
            FoldersFirst = foldersFirst,
            _folderNames = folderNames,
        };
    }

    // ---------------------------------------------------------------------------------------------
    // Rules
    // ---------------------------------------------------------------------------------------------

    // Targets that run something. Anything else with an extension is a document or a link.
    private static readonly HashSet<string> ProgramExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msc", ".cpl", ".bat", ".cmd", ".com", ".ps1", ".vbs", ".appref-ms", ".msi", ".scr", ".lnk",
        ".rdp", ".jar", ".ahk", ".pyw", ".py", ".vbe", ".wsf", ".hta", ".jnlp", ".pif",
    };


    // Folders below Programs whose contents are tools, wherever they sit.
    private static readonly string[] ToolFolders =
    [
        "administrative tools", "windows administrative tools", "system tools", "windows system", "windows kits",
        "visual studio tools", "microsoft office tools", "office tools", "maintenance",
    ];

    // Windows' tools that sit at the top of the Start menu (Windows 11 keeps them in Windows Tools).
    private static readonly string[] ToolNames =
    [
        "registry editor", "odbc data sources", "iscsi initiator", "component services", "computer management",
        "local security policy", "windows memory diagnostic", "recovery drive", "defragment and optimize drives",
        "disk cleanup", "steps recorder", "character map", "resource monitor", "performance monitor",
        "system configuration", "system information", "event viewer", "services", "task scheduler",
        "print management", "windows defender firewall with advanced security", "debuggable package manager",
        "developer command prompt", "developer powershell", "windows powershell ise", "visual studio installer",
        "office language preferences", "spreadsheet compare", "telemetry log for office",
        "skype for business recording manager", "database compare", "windows media player legacy",
        "windows fax and scan", "xps viewer", "math input panel", "wordpad",
    ];

    // Windows' own groupings: their entries are separate tools, not one program's parts.
    private static readonly string[] WindowsFolders =
    [
        "accessories", "accessibility", "administrative tools", "system tools", "windows powershell", "windows kits",
        "maintenance", "windows tools", "startup", "windows accessories", "windows administrative tools",
        "windows ease of access", "windows system", "microsoft office tools", "games",
    ];

    // Main programs that their folder's name can't tell from the ones beside them: Git Bash, among
    // Git CMD and Git GUI.
    private static readonly HashSet<string> MainPrograms = new(StringComparer.OrdinalIgnoreCase) { "git-bash.exe" };

    internal static AppKind Classify(AppEntry app, string? folder)
    {
        if (app.IsPackaged)
            return AppKind.App; // Store apps list only their apps.
        string name = app.Name.ToLowerInvariant();
        string? target = app.Record.TargetPath;
        if (!string.IsNullOrEmpty(target))
        {
            // A page to read. Other links start something, like a game (steam://rungameid/...).
            if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return AppKind.Extra;
            string ext = IsLink(target) ? "" : Path.GetExtension(target);
            if (ext.Length > 1 && !ProgramExtensions.Contains(ext) && ext.Length <= 6 && !ext.Any(char.IsWhiteSpace))
                return AppKind.Extra;
            // A shortcut to a folder ("Logs", "Projects"), not a program. A server isn't asked: this
            // runs on the UI thread, and it may be offline.
            if (ext.Length == 0 && Path.IsPathFullyQualified(target) && !AppPaths.IsNetwork(target) && Directory.Exists(target))
                return AppKind.Extra;
        }
        if (KnownPrograms.IsTool(app) || target is not null && target.EndsWith(".msc", StringComparison.OrdinalIgnoreCase))
            return AppKind.Tool;
        if (KnownPrograms.IsAccessibility(app))
            return AppKind.App;
        if (KnownPrograms.IsUninstaller(app) || KnownPrograms.ExtraWords.Any(w => HasWord(name, w)) ||
            KnownPrograms.ExtraParts.Any(p => name.Contains(p, StringComparison.Ordinal)))
            return AppKind.Extra;

        if (name.EndsWith("(x86)", StringComparison.Ordinal) || name.EndsWith("(wow)", StringComparison.Ordinal))
            return AppKind.Tool;
        if (folder is not null)
        {
            string lower = folder.ToLowerInvariant();
            if (ToolFolders.Any(t => lower.Split('\\').Any(part => part == t || part.StartsWith(t + " (", StringComparison.Ordinal)))
                || lower.StartsWith("windows kits", StringComparison.Ordinal)
                || lower.Contains("visual studio tools", StringComparison.Ordinal))
                return AppKind.Tool;
        }
        if (ToolNames.Any(t => name == t || name.StartsWith(t + " ", StringComparison.Ordinal) || name.StartsWith(t + "(", StringComparison.Ordinal))
            || name.Contains("tools command prompt", StringComparison.Ordinal))
            return AppKind.Tool;
        return AppKind.App;
    }

    private static bool IsLink(string? target) => target?.Contains("://", StringComparison.Ordinal) == true;

    /// <summary>
    /// Whether two entries are parts of one program: one's folder on disk is the other's, or is
    /// inside it (Git\git-bash.exe and Git\cmd\git-gui.exe).
    /// </summary>
    private static bool SameProgram(AppEntry a, AppEntry b)
    {
        string? dirA = ProgramDir(a), dirB = ProgramDir(b);
        return dirA is not null && dirB is not null &&
            (dirA.StartsWith(dirB, StringComparison.OrdinalIgnoreCase) || dirB.StartsWith(dirA, StringComparison.OrdinalIgnoreCase));
    }

    private static string? ProgramDir(AppEntry app) =>
        app.HasFileTarget && Path.GetDirectoryName(app.Record.TargetPath) is { } dir ? Path.TrimEndingDirectorySeparator(dir) + "\\" : null;

    /// <summary>
    /// Shortcuts in different folders can have the same name ("Uninstall"). Their folders then come
    /// separated by "|": take the one with another part of the same program in it.
    /// </summary>
    private static string PickFolder(AppEntry app, string folders, IReadOnlyList<AppEntry> apps, IReadOnlyDictionary<string, string> shortcutFolders)
    {
        if (!folders.Contains('|'))
            return folders;
        string[] choices = folders.Split('|');
        return choices.FirstOrDefault(c => apps.Any(a => shortcutFolders.TryGetValue(a.Name, out var f) && f == c && SameProgram(a, app))) ?? choices[0];
    }

    private static bool IsWindowsFolder(string top)
    {
        string lower = top.ToLowerInvariant();
        return WindowsFolders.Contains(lower)
            || lower.StartsWith("visual studio", StringComparison.Ordinal)
            || lower.Contains("microsoft office", StringComparison.Ordinal) // "Outils Microsoft Office"
            || lower.StartsWith("windows kits", StringComparison.Ordinal);
    }

    /// <summary>
    /// The program a folder is for: the entry whose name matches the folder's (or a subfolder's,
    /// like "Control4\Composer Pro"), shortest first ("BleachBit" over "BleachBit Debugging
    /// Terminal"); or the folder's only program. Sure: it has exactly the folder's name, or is that
    /// only program.
    /// </summary>
    private static (AppEntry App, bool Sure)? MainApp(List<AppEntry> members, Dictionary<AppEntry, string> folders, Dictionary<AppEntry, AppKind> kinds)
    {
        var candidates = members.Where(a => kinds[a] != AppKind.Extra).ToList();
        if (candidates.Count == 0)
            return null;
        if (candidates.Find(a => a.HasFileTarget && MainPrograms.Contains(Path.GetFileName(a.Record.TargetPath!))) is { } known)
            return (known, false);
        AppEntry? best = null;
        int bestScore = 0;
        foreach (var app in candidates)
        {
            string name = Normalize(app.Name);
            int score = folders[app].Split('\\').Max(part => Score(name, Normalize(part)));
            if (kinds[app] == AppKind.Tool)
                score = Math.Min(score, 1);
            if (score > bestScore || (score == bestScore && score > 0 && best is not null && app.Name.Length < best.Name.Length))
            {
                best = app;
                bestScore = score;
            }
        }
        if (best is not null)
            return (best, bestScore == 4);
        var apps = candidates.Where(a => kinds[a] == AppKind.App).ToList();
        if (apps.Count == 1)
            return (apps[0], true); // Nothing else in there to hide.
        // A name the others build on: "VLC media player" in VideoLAN, next to "VLC media player
        // skinned".
        var shortest = apps.MinBy(a => a.Name.Length);
        if (shortest is not null)
        {
            string stem = Normalize(shortest.Name);
            if (stem.Length > 0 && apps.All(a => a == shortest || Score(Normalize(a.Name), stem) >= 3))
                return (shortest, false);
        }
        return null;
    }

    private static int Score(string name, string folder)
    {
        if (name.Length == 0 || folder.Length == 0)
            return 0;
        if (name == folder)
            return 4;
        if (name.StartsWith(folder + " ", StringComparison.Ordinal) || folder.StartsWith(name + " ", StringComparison.Ordinal))
            return 3;
        if (HasWord(name, folder) || HasWord(folder, name))
            return 2;
        return 0;
    }

    // Lowercase, without version numbers or bracketed notes: "Composer Pro 3.3.3" → "composer pro".
    private static string Normalize(string text)
    {
        string lower = System.Text.RegularExpressions.Regex.Replace(text.ToLowerInvariant(), @"\(.*?\)|\bv?\d+(\.\d+)+\b|[.]$", " ");
        return string.Join(' ', lower.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static string TopFolder(string path)
    {
        int slash = path.IndexOf('\\');
        return slash < 0 ? path : path[..slash];
    }

    private static string LastSegment(string path)
    {
        int slash = path.LastIndexOf('\\');
        return slash < 0 ? path : path[(slash + 1)..];
    }

    // Whole words: "help" is in "7-Zip Help", not in "Helium".
    private static bool HasWord(string text, string word)
    {
        int index = 0;
        while ((index = text.IndexOf(word, index, StringComparison.Ordinal)) >= 0)
        {
            int end = index + word.Length;
            if ((index == 0 || !char.IsLetterOrDigit(text[index - 1])) && (end == text.Length || !char.IsLetterOrDigit(text[end])))
                return true;
            index++;
        }
        return false;
    }
}
