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
        SearchResult? Web);

    public static Instant RunInstant(string query, IReadOnlyList<AppEntry> apps, Func<AppEntry, int> launchCount,
        SearchSettings settings, AppEntry? settingsApp)
    {
        string q = query.Trim();
        var action = settings.Commands ? DetectAction(q) : null;

        SearchResult? calculation = null;
        if (settings.Calculator && action is null && Calculator.TryEvaluate(q) is { } answer)
        {
            calculation = new SearchResult
            {
                Kind = ResultKind.Calculator,
                Title = answer,
                Subtitle = $"{q.TrimStart('=')} =  ·  Enter copies the answer",
                Value = answer,
                Glyph = "\uE8EF",
            };
        }

        bool isCommand = q.StartsWith('>');
        var appResults = isCommand ? [] : AppSearch.Rank(q, apps, launchCount, MaxApps)
            .Select(app => new SearchResult { Kind = ResultKind.App, Title = app.Name, Subtitle = app.Kind, App = app })
            .ToList();

        var settingResults = !settings.SettingsPages || isCommand ? [] : SettingsPages.Rank(q, MaxSettings)
            .Select(page => new SearchResult
            {
                Kind = ResultKind.Setting,
                Title = page.Name,
                Subtitle = $"Settings  ›  {page.Area}",
                Uri = page.Uri,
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

        return new Instant(q, action, calculation, appResults, settingResults, web);
    }

    public static bool WantsFiles(Instant instant, SearchSettings settings) =>
        settings.Files && instant.Query.Length >= 2 && instant.Action is null && instant.Calculation is null;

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
        var best = instant.Action ?? instant.Calculation ?? instant.Apps.FirstOrDefault()
            ?? instant.Settings.FirstOrDefault() ?? files?.FirstOrDefault();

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
        if (instant.Web is { } web)
            Add("Web", (SearchResult[])[web]);
        return groups;
    }

    // ---------------------------------------------------------------------------------------------
    // Commands, paths and addresses
    // ---------------------------------------------------------------------------------------------

    [GeneratedRegex(@"^(https?://\S+|www\.[\w-]+(\.[\w-]+)+(/\S*)?)$", RegexOptions.IgnoreCase)]
    private static partial Regex UrlPattern();

    [GeneratedRegex(@"^([a-zA-Z]:[\\/]|\\\\[^\\]+|%\w+%|~([\\/]|$)|shell:\S)")]
    private static partial Regex PathPattern();

    private static SearchResult? DetectAction(string q)
    {
        if (q.StartsWith('>'))
        {
            string command = q[1..].Trim();
            return command.Length == 0 ? null : new SearchResult
            {
                Kind = ResultKind.Command,
                Title = command,
                Subtitle = "Run command  ·  Ctrl+Shift+Enter runs as administrator",
                Path = command,
                Glyph = "\uE756",
            };
        }

        if (UrlPattern().IsMatch(q))
        {
            return new SearchResult
            {
                Kind = ResultKind.Web,
                Title = q,
                Subtitle = "Open website",
                Uri = q.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + q : q,
                Glyph = "\uE774",
            };
        }

        if (PathPattern().IsMatch(q))
        {
            string path = q.StartsWith('~')
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + q[1..]
                : q;
            // Only local paths are checked; a UNC path to an offline server could stall the UI.
            bool isFolder = !path.StartsWith(@"\\", StringComparison.Ordinal) && !File.Exists(path);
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
        command = command.Trim();
        if (command.StartsWith('"'))
        {
            int close = command.IndexOf('"', 1);
            if (close > 0)
            {
                string rest = command[(close + 1)..].Trim();
                return (command[1..close], rest.Length > 0 ? rest : null);
            }
        }
        // "C:\Program Files\App\app.exe" typed without quotes.
        if (File.Exists(Environment.ExpandEnvironmentVariables(command)))
            return (command, null);
        int space = command.IndexOf(' ');
        return space < 0 ? (command, null) : (command[..space], command[(space + 1)..].Trim());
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

    internal static SearchResult ToResult(FileHit hit, string subtitle) => new()
    {
        Kind = hit.IsFolder ? ResultKind.Folder : ResultKind.File,
        Title = hit.Name,
        Subtitle = subtitle,
        Path = hit.Path,
        Time = hit.Time,
        IconPath = FilesNative.GetIcon(hit.Path, AppPaths.IconCacheDir, 64),
        Glyph = hit.IsFolder ? "\uE8B7" : "\uE8A5",
    };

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
