namespace Doorstep.Settings;

public enum BackdropKind { Acrylic, AcrylicThin, Mica, MicaAlt, Solid }
public enum ThemeMode { System, Light, Dark }
public enum CornerStyle { Round, RoundSmall, Square }
public enum IconSize { Small, Medium, Large }
public enum StartPage { Home, AllApps }

/// <summary>Which Start menu design to show. See Layouts/.</summary>
public enum MenuStyle { Windows11, Reimagined, Windows7, WindowsXP, Windows10, Plasma, Launchpad }
public enum MenuPlacement { FollowTaskbar, Center, Left, Right, AtCursor }
public enum MonitorChoice { ActiveWindow, Cursor, Primary }

public enum FooterFolder
{
    Settings,
    FileExplorer,
    Documents,
    Downloads,
    Music,
    Pictures,
    Videos,
    Network,
    PersonalFolder,
}

/// <summary>
/// Everything a user can customize. Persisted as settings.json (comments and trailing commas are
/// allowed when editing by hand). Missing properties take the defaults below.
/// </summary>
public sealed class StartSettings
{
    public AppearanceSettings Appearance { get; set; } = new();
    public LayoutSettings Layout { get; set; } = new();
    public PositionSettings Position { get; set; } = new();
    public FooterSettings Footer { get; set; } = new();
    public BehaviorSettings Behavior { get; set; } = new();
    public SearchSettings Search { get; set; } = new();
    public RecommendedSettings Recommended { get; set; } = new();

    /// <summary>
    /// Apps hidden from the whole menu (lists, pins, search), by parsing name. Pins are kept, so
    /// unhiding puts an app back where it was. Unhidden in Settings › Hidden apps.
    /// </summary>
    public List<string> HiddenApps { get; set; } = [];

    /// <summary>Clamp out-of-range values (hand-edited files) instead of rejecting them.</summary>
    public void Normalize()
    {
        Appearance ??= new();
        Layout ??= new();
        Position ??= new();
        Footer ??= new();
        Behavior ??= new();
        Search ??= new();
        Recommended ??= new();
        HiddenApps = (HiddenApps ?? []).Where(h => !string.IsNullOrWhiteSpace(h)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // Numbers and unknown names come through as values that aren't defined.
        var fresh = new StartSettings();
        Appearance.Backdrop = Valid(Appearance.Backdrop, fresh.Appearance.Backdrop);
        Appearance.Theme = Valid(Appearance.Theme, fresh.Appearance.Theme);
        Appearance.Corners = Valid(Appearance.Corners, fresh.Appearance.Corners);
        Layout.Style = Valid(Layout.Style, fresh.Layout.Style);
        Layout.LaunchpadDensity = Valid(Layout.LaunchpadDensity, fresh.Layout.LaunchpadDensity);
        Layout.IconSize = Valid(Layout.IconSize, fresh.Layout.IconSize);
        Layout.StartPage = Valid(Layout.StartPage, fresh.Layout.StartPage);
        Position.Placement = Valid(Position.Placement, fresh.Position.Placement);
        Position.Monitor = Valid(Position.Monitor, fresh.Position.Monitor);
        Search.Engine = Valid(Search.Engine, fresh.Search.Engine);

        Search.MaxFileResults = Math.Clamp(Search.MaxFileResults, 1, 20);
        Search.Normalize();
        Recommended.Count = Math.Clamp(Recommended.Count, 2, 24);
        Recommended.NewAppDays = Math.Clamp(Recommended.NewAppDays, 1, 60);

        if (Appearance.TintOpacity is { } tint)
            Appearance.TintOpacity = Math.Clamp(tint, 0, 1);
        Layout.Width = Math.Clamp(Layout.Width, LayoutSettings.MinWidth, LayoutSettings.MaxWidth);
        Layout.Height = Math.Clamp(Layout.Height, LayoutSettings.MinHeight, LayoutSettings.MaxHeight);
        Layout.StyleSizes = (Layout.StyleSizes ?? []).Where(p => Enum.IsDefined(p.Key) && p.Value is not null)
            .ToDictionary(p => p.Key, p => new MenuSize
            {
                Width = Math.Clamp(p.Value.Width, LayoutSettings.MinWidth, LayoutSettings.MaxWidth),
                Height = Math.Clamp(p.Value.Height, LayoutSettings.MinHeight, LayoutSettings.MaxHeight),
            });
        Layout.AppList10Width = Math.Clamp(Layout.AppList10Width, LayoutSettings.MinAppList10Width, LayoutSettings.MaxAppList10Width);
        Position.Margin = Math.Clamp(Position.Margin, 0, 64);
        Footer.Folders = (Footer.Folders ?? []).Distinct().Where(Enum.IsDefined).ToList();
    }

    private static T Valid<T>(T value, T fallback) where T : struct, Enum => Enum.IsDefined(value) ? value : fallback;
}

public sealed class AppearanceSettings
{
    public BackdropKind Backdrop { get; set; } = BackdropKind.Acrylic;
    public ThemeMode Theme { get; set; } = ThemeMode.System;
    public CornerStyle Corners { get; set; } = CornerStyle.Round;

    /// <summary>Acrylic tint strength 0–1; null uses the Windows default for the theme.</summary>
    public double? TintOpacity { get; set; }
}

public enum LaunchpadDensity { Spacious, Comfortable, Compact }

public sealed class LayoutSettings
{
    // The real limit is the screen: the menu is fitted to the work area when it opens and while
    // it's resized. These only stop a hand-edited file from asking for something absurd.
    public const double MinWidth = 420, MaxWidth = 4000, MinHeight = 400, MaxHeight = 2400;

    public MenuStyle Style { get; set; } = MenuStyle.Windows11;

    /// <summary>
    /// Sizes for styles other than Windows 11 and Reimagined, which use Width and Height. Each
    /// style starts at its own default size (see <see cref="DefaultSize"/>).
    /// </summary>
    public Dictionary<MenuStyle, MenuSize> StyleSizes { get; set; } = [];

    /// <summary>Windows 7 and XP styles: color the menu with the accent color, like their glass and bars.</summary>
    public bool AccentTint { get; set; }

    /// <summary>Launchpad style: how many icons share the screen.</summary>
    public LaunchpadDensity LaunchpadDensity { get; set; } = LaunchpadDensity.Spacious;

    /// <summary>Windows 10 style: groups four medium tiles wide instead of three ("Show more tiles").</summary>
    public bool MoreTiles { get; set; }

    /// <summary>Windows 10 style: the app list's width, set by dragging its right edge.</summary>
    public double AppList10Width { get; set; } = 300;
    public const double MinAppList10Width = 180, MaxAppList10Width = 480;

    /// <summary>Windows 10 style: the "Most used" apps above the app list. Off by default.</summary>
    public bool MostUsed10 { get; set; }

    /// <summary>
    /// App lists show tools (admin, developer) in a section of their own at the end, and leave out
    /// readmes, licences, web links and uninstallers. Search still finds them.
    /// </summary>
    public bool TidyAppList { get; set; } = true;

    /// <summary>Each program folder shows only its main app; the rest is in its right-click menu.</summary>
    public bool OneAppPerFolder { get; set; } = true;

    /// <summary>Lists with folders (Windows XP, 7, Plasma): folders before the apps instead of after.</summary>
    public bool FoldersFirst { get; set; }

    public void ResetSize(MenuStyle style)
    {
        if (UsesMainSize(style))
        {
            var fresh = new LayoutSettings();
            Width = fresh.Width;
            Height = fresh.Height;
        }
        else
        {
            StyleSizes.Remove(style);
        }
    }

    public static MenuSize DefaultSize(MenuStyle style) => style switch
    {
        MenuStyle.Windows7 => new MenuSize { Width = 540, Height = 660 },
        MenuStyle.WindowsXP => new MenuSize { Width = 520, Height = 660 },
        MenuStyle.Windows10 => new MenuSize { Width = 700, Height = 680 },
        MenuStyle.Plasma => new MenuSize { Width = 680, Height = 600 },
        _ => new MenuSize { Width = 642, Height = 726 },
    };

    private static bool UsesMainSize(MenuStyle style) => style is MenuStyle.Windows11 or MenuStyle.Reimagined;

    public MenuSize SizeFor(MenuStyle style) =>
        UsesMainSize(style) ? new MenuSize { Width = Width, Height = Height }
        : StyleSizes.TryGetValue(style, out var size) ? size
        : DefaultSize(style);

    public void SetSize(MenuStyle style, double? width = null, double? height = null)
    {
        if (UsesMainSize(style))
        {
            Width = width ?? Width;
            Height = height ?? Height;
            return;
        }
        var current = SizeFor(style);
        StyleSizes[style] = new MenuSize { Width = width ?? current.Width, Height = height ?? current.Height };
    }

    public double Width { get; set; } = 642;
    public double Height { get; set; } = 726;
    public IconSize IconSize { get; set; } = IconSize.Medium;
    public bool ShowRecommended { get; set; } = true;
    public StartPage StartPage { get; set; } = StartPage.Home;
    public bool ShowDiagnostics { get; set; }
}

public sealed class MenuSize
{
    public double Width { get; set; }
    public double Height { get; set; }
}

public sealed class PositionSettings
{
    public MenuPlacement Placement { get; set; } = MenuPlacement.FollowTaskbar;
    public MonitorChoice Monitor { get; set; } = MonitorChoice.ActiveWindow;

    /// <summary>Gap between the menu and the screen edges / taskbar, in logical px.</summary>
    public double Margin { get; set; } = 12;
}

public sealed class FooterSettings
{
    public bool ShowUserName { get; set; } = true;

    /// <summary>Shortcut buttons next to the power button, in this order.</summary>
    public List<FooterFolder> Folders { get; set; } = [];
}

public sealed class BehaviorSettings
{
    public bool OpenOnWinKey { get; set; } = true;
    public bool OpenOnStartButton { get; set; } = true;
    public bool OpenOnCtrlEsc { get; set; } = true;
    public bool Animations { get; set; } = true;

    /// <summary>Show an app's recent files (its jump list) at the top of its right-click menu.</summary>
    public bool JumpListsInContextMenu { get; set; } = true;
}

public enum WebSearchEngine { DuckDuckGo, Google, Bing, Brave, Startpage, Ecosia, Kagi, Custom }

public sealed class SearchSettings
{
    public const string DefaultWebSearchUrl = "https://duckduckgo.com/?q=%s";
    private const string OldDefaultWebSearchUrl = "https://www.bing.com/search?q=%s";

    /// <summary>The engines offered, by name, with their search addresses.</summary>
    public static readonly (WebSearchEngine Engine, string Name, string Url)[] Engines =
    [
        (WebSearchEngine.DuckDuckGo, "DuckDuckGo", DefaultWebSearchUrl),
        (WebSearchEngine.Google, "Google", "https://www.google.com/search?q=%s"),
        (WebSearchEngine.Bing, "Bing", OldDefaultWebSearchUrl),
        (WebSearchEngine.Brave, "Brave Search", "https://search.brave.com/search?q=%s"),
        (WebSearchEngine.Startpage, "Startpage", "https://www.startpage.com/do/search?q=%s"),
        (WebSearchEngine.Ecosia, "Ecosia", "https://www.ecosia.org/search?q=%s"),
        (WebSearchEngine.Kagi, "Kagi", "https://kagi.com/search?q=%s"),
    ];

    /// <summary>Which engine; Custom uses <see cref="WebSearchUrl"/>.</summary>
    public WebSearchEngine Engine { get; set; } = WebSearchEngine.DuckDuckGo;

    [System.Text.Json.Serialization.JsonIgnore]
    public string EngineName => Engine == WebSearchEngine.Custom
        ? (System.Uri.TryCreate(WebSearchUrl.Replace("%s", "x", StringComparison.Ordinal), UriKind.Absolute, out var uri) ? uri.Host : "the web")
        : Engines.First(e => e.Engine == Engine).Name;

    /// <summary>The address for <paramref name="query"/>, already escaped.</summary>
    public string SearchUrl(string query)
    {
        string template = Engine == WebSearchEngine.Custom ? WebSearchUrl : Engines.First(e => e.Engine == Engine).Url;
        return template.Replace("%s", System.Uri.EscapeDataString(query), StringComparison.Ordinal);
    }

    internal void Normalize()
    {
        if (!IsSearchAddress(WebSearchUrl))
            WebSearchUrl = DefaultWebSearchUrl;
        // Settings from before there was a choice of engine: an address someone typed in stays
        // theirs. A built-in engine's address isn't one (it's the old default, Bing, or left over
        // from the engine chosen before), so it gives way to the chosen engine.
        if (Engine == WebSearchEngine.DuckDuckGo)
        {
            if (Engines.Any(e => e.Url == WebSearchUrl))
                WebSearchUrl = DefaultWebSearchUrl;
            else
                Engine = WebSearchEngine.Custom;
        }
    }

    /// <summary>A web address with a place for the query.</summary>
    public static bool IsSearchAddress([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? address) =>
        address is not null && address.Contains("%s", StringComparison.Ordinal) &&
        System.Uri.TryCreate(address.Replace("%s", "x", StringComparison.Ordinal), UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https";

    /// <summary>Files and folders from the Windows Search index.</summary>
    public bool Files { get; set; } = true;
    public int MaxFileResults { get; set; } = 6;

    /// <summary>Settings pages.</summary>
    public bool SettingsPages { get; set; } = true;

    /// <summary>Answers arithmetic like "12*7" or "sqrt(2)".</summary>
    public bool Calculator { get; set; } = true;

    /// <summary>
    /// "&gt;command" runs a command; paths and http(s) addresses open directly. Like Win+R.
    /// </summary>
    public bool Commands { get; set; } = true;

    /// <summary>Offer a web search. Off by default: nothing typed leaves the PC unless you pick it.</summary>
    public bool Web { get; set; }

    /// <summary>Web search address; %s is replaced by the query.</summary>
    public string WebSearchUrl { get; set; } = DefaultWebSearchUrl;
}

public sealed class RecommendedSettings
{
    public bool RecentFiles { get; set; } = true;
    public bool NewApps { get; set; } = true;

    /// <summary>How many items to show.</summary>
    public int Count { get; set; } = 6;

    /// <summary>How long a newly installed app counts as new.</summary>
    public int NewAppDays { get; set; } = 7;
}
