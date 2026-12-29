using System.Globalization;
using System.Text.RegularExpressions;
using Doorstep.Apps;
using Doorstep.Native;
using Doorstep.Settings;
using Doorstep.Storage;

namespace Doorstep.Search;

/// <summary>
/// Search in two stages. <see cref="RunInstant"/> covers everything in memory (apps, settings
/// pages, calculator, commands) and runs on every keystroke. <see cref="SearchFilesAsync"/> asks the
/// Windows Search index on the shell worker; its results are merged in when they arrive.
/// </summary>
internal sealed partial class SearchEngine(ShellWorker worker)
{
    public const int MaxApps = 8;
    public const int MaxSettings = 4;

    internal sealed record Instant(
        string Query,
        SearchResult? Action,
        SearchResult? Calculation,
        List<SearchResult> Apps,
        List<SearchResult> Settings,
        SearchResult? Site,
        SearchResult? Web,
        bool SettingFirst);

    public static Instant RunInstant(string query, IReadOnlyList<AppEntry> apps, Func<AppEntry, int> launchCount,
        SearchSettings settings, AppEntry? settingsApp)
    {
        string q = query.Trim();
        var action = settings.Commands ? DetectAction(q) : null;

        SearchResult? calculation = null;
        if (settings.Calculator && action is null && Calculator.TryEvaluate(q) is var (shown, copied))
        {
            calculation = new SearchResult
            {
                Kind = ResultKind.Calculator,
                Title = shown,
                Subtitle = $"{q.TrimStart('=')} =  ·  Enter copies the answer",
                Value = copied,
                Glyph = "\uE8EF",
            };
        }

        bool isCommand = q.StartsWith('>');
        var rankedApps = isCommand ? [] : AppSearch.Rank(q, apps, launchCount, MaxApps);
        var appResults = rankedApps
            .Select(a => new SearchResult { Kind = ResultKind.App, Title = a.App.Name, Subtitle = a.App.Kind, App = a.App })
            .ToList();

        var rankedPages = !settings.SettingsPages || isCommand ? [] : SettingsPages.Rank(q, MaxSettings);
        var settingResults = rankedPages
            .Select(p => new SearchResult
            {
                Kind = ResultKind.Setting,
                Title = p.Page.Name,
                Subtitle = $"Settings  ›  {p.Page.Area}",
                Uri = p.Page.Uri,
                Glyph = "\uE713",
                IconFrom = settingsApp,
            })
            .ToList();

        SearchResult? web = null;
        if (settings.Web && !isCommand && q.Length > 0)
        {
            web = new SearchResult
            {
                Kind = ResultKind.Web,
                Title = q,
                Subtitle = "Search " + settings.EngineName + " in your browser",
                Uri = settings.SearchUrl(q),
                Glyph = "\uE774",
            };
        }

        // "vpn" is the VPN page rather than an app that only has those letters in its name.
        bool settingFirst = rankedPages is [(_, ByName: true), ..] && (rankedApps.Count == 0 || rankedApps[0].Score < 500);
        var site = settings.Commands && action is null && SitePattern().IsMatch(q) ? Website(q, "https://" + q) : null;
        return new Instant(q, action, calculation, appResults, settingResults, site, web, settingFirst);
    }

    public static bool WantsFiles(Instant instant, SearchSettings settings) =>
        settings.Files && instant.Query.Length >= 2 && instant.Action is null;

    /// <summary>
    /// Queries the index on the shell worker. A newer call cancels a queued older one. Returns null
    /// if Windows Search is unavailable.
    /// </summary>
    public Task<List<SearchResult>?> SearchFilesAsync(string query, int max) =>
        worker.Run(() =>
        {
            // Ask for more than we show: the index sorts by date, we re-rank by name.
            var hits = FilesNative.Search(query, Math.Max(max * 5, 30));
            if (hits is null)
                return null;
            return RankFiles(query, hits, max).Select(ToResult).ToList();
        }, lane: "search");

    /// <summary>Builds the visible groups. The strongest single result leads as "Best match".</summary>
    public static List<SearchGroup> Compose(Instant instant, List<SearchResult>? files)
    {
        var best = instant.Action ?? instant.Calculation
            ?? (instant.SettingFirst ? instant.Settings[0] : instant.Apps.FirstOrDefault())
            ?? instant.Settings.FirstOrDefault() ?? instant.Site ?? files?.FirstOrDefault();

        var groups = new List<SearchGroup>(6);
        void Add(string title, IEnumerable<SearchResult> items)
        {
            var list = items.Where(r => !ReferenceEquals(r, best)).ToList();
            if (list.Count > 0)
                groups.Add(new SearchGroup(title, list));
        }

        if (best is not null)
            groups.Add(new SearchGroup("Best match", (SearchResult[])[best]));
        Add("Apps", instant.Apps);
        Add("Settings", instant.Settings);
        if (files is not null)
        {
            Add("Folders", files.Where(f => f.Kind == ResultKind.Folder));
            Add("Documents", files.Where(f => f.Kind == ResultKind.File));
        }
        Add("Web", new[] { instant.Site, instant.Web }.OfType<SearchResult>());
        return groups;
    }

    // ---------------------------------------------------------------------------------------------
    // Commands, paths and addresses
    // ---------------------------------------------------------------------------------------------

    [GeneratedRegex(@"^(https?://\S+|www\.[\w-]+(\.[\w-]+)+(:\d+)?([/?#]\S*)?)$", RegexOptions.IgnoreCase)]
    private static partial Regex UrlPattern();

    // An address typed without "www.": only common endings, and none that files have too (.md, .py, .zip).
    [GeneratedRegex(@"^[\w-]+(\.[\w-]+)*\.(com|org|net|edu|gov|io|dev|app|ai|co|me|tv|info|eu|uk|de|fr|es|it|nl|ch|at|ca|au|jp|us)(:\d+)?([/?#]\S*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex SitePattern();

    // With or without an opening quote.
    [GeneratedRegex(@"^""?([a-zA-Z]:[\\/]|\\\\[^\\]+|%[\w()]+%|~([\\/]|$)|shell:\S)")]
    private static partial Regex PathPattern();

    // Where a program's name ends, for paths that aren't looked up.
    [GeneratedRegex(@"\.(exe|com|bat|cmd|msc|cpl|msi|lnk)$", RegexOptions.IgnoreCase)]
    private static partial Regex ProgramPattern();

    private static SearchResult Website(string typed, string address) => new()
    {
        Kind = ResultKind.Web,
        Title = typed,
        Subtitle = "Open website",
        Uri = address,
        Glyph = "\uE774",
    };

    private static SearchResult Command(string typed, string command) => new()
    {
        Kind = ResultKind.Command,
        Title = typed,
        Subtitle = "Run command  ·  Ctrl+Shift+Enter runs as administrator",
        Path = command,
        Glyph = "\uE756",
    };

    private static SearchResult? DetectAction(string q)
    {
        if (q.StartsWith('>'))
        {
            string command = q[1..].Trim();
            return command.Length == 0 ? null : Command(command, command);
        }

        if (UrlPattern().IsMatch(q))
            return Website(q, q.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + q : q);

        if (PathPattern().IsMatch(q))
        {
            string path = Environment.ExpandEnvironmentVariables(q);
            int tilde = path.StartsWith('"') ? 1 : 0;
            if (path.Length > tilde && path[tilde] == '~')
                path = path[..tilde] + Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[(tilde + 1)..];
            var split = SplitPath(path);
            if (split is (_, not null))
                return Command(q, path);
            path = split?.File ?? path.Trim('"');
            // Only local paths are checked: asking an offline server could stall the UI.
            bool isFolder = !AppPaths.IsNetwork(path) && !File.Exists(path);
            return new SearchResult
            {
                Kind = isFolder ? ResultKind.Folder : ResultKind.File,
                Title = q,
                Subtitle = "Open location",
                Path = path,
                Glyph = isFolder ? "\uE8B7" : "\uE8A5",
            };
        }
        return null;
    }

    /// <summary>Splits a Run-dialog style command line into program and arguments.</summary>
    public static (string File, string? Arguments) SplitCommandLine(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (SplitPath(command) is { } split)
            return split;
        int space = command.IndexOf(' ');
        return space < 0 ? (command, null) : (command[..space], command[(space + 1)..].Trim());
    }

    /// <summary>
    /// Splits a command that starts with a full path, in quotes or not: "C:\Program Files\App\app.exe
    /// -x" ends its path where there's a file of that name. Null if it's neither.
    /// </summary>
    private static (string File, string? Arguments)? SplitPath(string command)
    {
        if (command.StartsWith('"'))
        {
            int close = command.IndexOf('"', 1);
            return close > 1 ? (command[1..close], Rest(close + 1)) : null;
        }
        if (!Path.IsPathFullyQualified(command))
            return null;
        bool network = AppPaths.IsNetwork(command); // Not looked up: an offline server could stall the UI.
        for (int end = 0; end < command.Length;)
        {
            end = command.IndexOf(' ', end + 1) is > 0 and var space ? space : command.Length;
            string file = command[..end];
            if (network ? ProgramPattern().IsMatch(file) : File.Exists(file))
                return (file, Rest(end));
        }
        return network || Directory.Exists(command) ? (command, null) : null;

        string? Rest(int start) => command[start..].Trim() is { Length: > 0 } rest ? rest : null;
    }

    // ---------------------------------------------------------------------------------------------
    // Files
    // ---------------------------------------------------------------------------------------------

    private static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static readonly string[] NoiseSegments =
    [
        @"\obj\", @"\bin\", @"\node_modules\", @"\.git\", @"\__macosx\", @"\appdata\", @"\$recycle.bin\",
        @"\.vs\", @"\packages\", @"\.nuget\",
    ];

    private static bool IsNoise(FileHit hit)
    {
        string path = hit.Path.ToLowerInvariant() + (hit.IsFolder ? @"\" : "");
        return hit.Name.StartsWith("._", StringComparison.Ordinal) || hit.Name.StartsWith("~$", StringComparison.Ordinal) ||
               NoiseSegments.Any(s => path.Contains(s, StringComparison.Ordinal)) ||
               path.StartsWith(@"c:\users\default\", StringComparison.Ordinal);
    }

    private static List<FileHit> RankFiles(string query, List<FileHit> hits, int max)
    {
        string q = query.Trim().ToLowerInvariant();
        var clean = hits.Where(h => !IsNoise(h)).ToList();
        var pool = clean.Count > 0 ? clean : hits;
        var now = DateTime.UtcNow;

        int Score(FileHit hit)
        {
            string name = hit.Name.ToLowerInvariant();
            string stem = hit.IsFolder ? name : Path.GetFileNameWithoutExtension(name);
            int score = stem == q ? 400 : name.StartsWith(q, StringComparison.Ordinal) ? 300 : 150;
            if (hit.Path.StartsWith(Profile, StringComparison.OrdinalIgnoreCase))
                score += 50;
            if (hit.Time is { } time)
                score += (now - time).TotalDays switch { < 7 => 40, < 30 => 20, _ => 0 };
            return score;
        }

        return pool
            .DistinctBy(h => h.Path, StringComparer.OrdinalIgnoreCase)
            .Select(h => (Hit: h, Score: Score(h)))
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Hit.Time)
            .Take(max)
            .Select(x => x.Hit)
            .ToList();
    }

    /// <summary>Call on the shell worker: extracts the icon.</summary>
    internal static SearchResult ToResult(FileHit hit) => ToResult(hit, Location(hit.Path));

    internal static SearchResult ToResult(FileHit hit, string subtitle)
    {
        string? icon = FilesNative.GetIcon(hit.Path, AppPaths.IconCacheDir, 64);
        if (icon is not null)
            AppPaths.MarkIconUsed(icon);
        return new()
        {
            Kind = hit.IsFolder ? ResultKind.Folder : ResultKind.File,
            Title = hit.Name,
            Subtitle = subtitle,
            Path = hit.Path,
            Time = hit.Time,
            IconPath = icon,
            Glyph = hit.IsFolder ? "\uE8B7" : "\uE8A5",
        };
    }

    /// <summary>"Documents › Reports" for files in the profile, else the folder path.</summary>
    public static string Location(string path)
    {
        string? folder = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(folder))
            return path;
        if (string.Equals(folder, Profile, StringComparison.OrdinalIgnoreCase))
            return Path.GetFileName(Profile);
        if (folder.StartsWith(Profile + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            folder = folder[(Profile.Length + 1)..];
        return folder.TrimEnd('\\').Replace("\\", "  ›  ", StringComparison.Ordinal);
    }

    /// <summary>"Just now", "25m ago", "Yesterday at 4:10 PM", "Dec 2".</summary>
    public static string RelativeTime(DateTime utc)
    {
        var local = utc.ToLocalTime();
        var now = DateTime.Now;
        var age = now - local;
        var culture = CultureInfo.CurrentCulture;
        if (age < TimeSpan.FromMinutes(1))
            return "Just now";
        if (age < TimeSpan.FromHours(1))
            return $"{(int)age.TotalMinutes}m ago";
        if (local.Date == now.Date)
            return $"{(int)age.TotalHours}h ago";
        if (local.Date == now.Date.AddDays(-1))
            return $"Yesterday at {local.ToString("t", culture)}";
        if (age < TimeSpan.FromDays(7))
            return local.ToString("dddd", culture);
        return local.Year == now.Year ? local.ToString("MMM d", culture) : local.ToString("MMM d, yyyy", culture);
    }
}
