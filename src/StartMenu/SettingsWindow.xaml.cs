using System.Diagnostics;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Doorstep.Native;
using Doorstep.Settings;
using WinRT.Interop;

namespace Doorstep;

/// <summary>
/// Settings UI. Every control writes straight through <see cref="SettingsService.Update"/>, so the
/// Start menu updates live. The page rebuilds itself when settings.json changes on disk.
/// </summary>
public sealed partial class SettingsWindow : Window
{
    private readonly SettingsService _settings;
    private readonly nint _hwnd;

    internal SettingsWindow(SettingsService settings)
    {
        _settings = settings;
        InitializeComponent();
        _hwnd = WindowNative.GetWindowHandle(this);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarArea);
        SystemBackdrop = new MicaBackdrop();
        AppWindow.Title = WindowTitle;
        PlaceOnScreen();

        Nav.SelectedItem = Nav.MenuItems[0]; // Builds the first page.
        _settings.Changed += OnSettingsChanged;
        Closed += (_, _) => _settings.Changed -= OnSettingsChanged;
    }

    private const string WindowTitle = "Start menu settings";

    /// <summary>Another settings process is already open: bring its window forward.</summary>
    internal static unsafe void ActivateExisting()
    {
        nint hwnd;
        fixed (char* title = WindowTitle)
            hwnd = Win32.FindWindowExW(0, 0, null, title);
        if (hwnd == 0)
            return;
        if (Win32.IsIconic(hwnd))
            Win32.ShowWindow(hwnd, Win32.SW_RESTORE);
        Win32.SetForegroundWindow(hwnd);
    }

    public void BringToFront()
    {
        Activate();
        Win32.SetForegroundWindow(_hwnd);
    }

    private void PlaceOnScreen()
    {
        double scale = Win32.GetDpiForWindow(_hwnd) / 96.0;
        var work = DisplayArea.Primary.WorkArea;
        int width = Math.Min((int)(1100 * scale), work.Width);
        int height = Math.Min((int)(860 * scale), work.Height);
        AppWindow.MoveAndResize(new RectInt32(
            work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height));
    }

    // Changes this window made are already on screen; rebuild only for file edits and resets.
    private void OnSettingsChanged(object? source)
    {
        if (!ReferenceEquals(source, this))
            Build();
    }

    private void Set(Action<StartSettings> change) => _settings.Update(change, this);

    /// <summary>For switches that enable other cards.</summary>
    private void SetAndRebuild(Action<StartSettings> change)
    {
        Set(change);
        DispatcherQueue.TryEnqueue(Build);
    }

    // ---------------------------------------------------------------------------------------------
    // Page
    // ---------------------------------------------------------------------------------------------

    private void Build()
    {
        var s = _settings.Current;
        Root.RequestedTheme = s.Appearance.Theme switch
        {
            ThemeMode.Light => ElementTheme.Light,
            ThemeMode.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        // The minimize, maximize and close buttons too, which otherwise go by Windows' own setting.
        AppWindow.TitleBar.PreferredTheme = s.Appearance.Theme switch
        {
            ThemeMode.Light => TitleBarTheme.Light,
            ThemeMode.Dark => TitleBarTheme.Dark,
            _ => TitleBarTheme.UseDefaultAppMode,
        };

        var focused = FocusedElement();
        Sections.Children.Clear();
        _matches = 0;
        PageTitle.Text = _query is null ? _pageTitle : $"Results for “{_query}”";

        if (_settings.LoadError is { } error)
        {
            Sections.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Error,
                Title = "settings.json couldn't be loaded",
                Message = error,
                Margin = new Thickness(0, 12, 0, 0),
            });
        }

        // Appearance ------------------------------------------------------------------------------
        Page("appearance", "Appearance");
        Card("Background material",
            "Acrylic matches the Windows Start menu. Mica is tinted by your wallpaper instead of what's behind the menu.",
            "",
            Combo(["Acrylic", "Acrylic (thin)", "Mica", "Mica Alt", "Solid"], (int)s.Appearance.Backdrop,
                i => SetAndRebuild(x => x.Appearance.Backdrop = (BackdropKind)i)));

        bool isAcrylic = s.Appearance.Backdrop is BackdropKind.Acrylic or BackdropKind.AcrylicThin;
        var tintSlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Width = 220,
            StepFrequency = 1,
            Value = Math.Round((s.Appearance.TintOpacity ?? 0.5) * 100),
            IsEnabled = s.Appearance.TintOpacity is not null,
        };
        tintSlider.ValueChanged += (_, e) =>
        {
            double tint = e.NewValue / 100;
            Set(x => x.Appearance.TintOpacity = tint);
        };
        Card("Custom tint strength", "Override how strongly acrylic tints what's behind the menu.", "",
            Toggle(s.Appearance.TintOpacity is not null, on =>
            {
                double? tint = on ? tintSlider.Value / 100 : null;
                SetAndRebuild(x => x.Appearance.TintOpacity = tint);
            }),
            enabled: isAcrylic);
        Card("Tint strength", "Lower is more see-through.", null, tintSlider, enabled: isAcrylic, indent: true);

        Card("Theme", null, "",
            Combo(["Use Windows setting", "Light", "Dark"], (int)s.Appearance.Theme,
                i => SetAndRebuild(x => x.Appearance.Theme = (ThemeMode)i)));
        Card("Corners", Unless(Fills, null), "",
            Combo(["Rounded", "Slightly rounded", "Square"], (int)s.Appearance.Corners,
                i => Set(x => x.Appearance.Corners = (CornerStyle)i)));

        // Layout ----------------------------------------------------------------------------------
        Page("layout", "Layout");
        if (ShowingWholePage)
        {
            AddHeader("Menu style");
            Sections.Children.Add(StylePicker(s.Layout.Style));
            AddHeader("Size");
        }
        else if (_query is not null)
        {
            Card("Menu style", "The overall design of the Start menu.", "",
                Combo(StyleNames, (int)s.Layout.Style, i => SetAndRebuild(x => x.Layout.Style = (MenuStyle)i)));
        }
        var size = s.Layout.SizeFor(s.Layout.Style);
        var resetSize = new Button { Content = "Reset" };
        resetSize.Click += (_, _) => SetAndRebuild(x => x.Layout.ResetSize(x.Layout.Style));
        if (s.Layout.Style != MenuStyle.Launchpad) // It fills the screen.
        Card("Size", $"Drag the menu's edges to resize it. Now {size.Width:0} × {size.Height:0}.", "", resetSize);
        if (s.Layout.Style is MenuStyle.Windows7 or MenuStyle.WindowsXP or MenuStyle.Windows10 or MenuStyle.Plasma or MenuStyle.Launchpad)
        {
            Card("Accent tint",
                s.Layout.Style switch
                {
                    MenuStyle.Windows7 => "Wash the menu in your accent color, like Windows 7's colored glass.",
                    MenuStyle.WindowsXP => "Color the top and bottom bars with your accent color, like Windows XP's.",
                    MenuStyle.Plasma => "Wash the menu in your accent color, as Plasma themes often do.",
                    MenuStyle.Launchpad => "Wash the screen in your accent color behind the icons.",
                    _ => "Color the menu and its tiles with your accent color, like Windows 10's “Show color on Start”.",
                },
                "", Toggle(s.Layout.AccentTint, on => Set(x => x.Layout.AccentTint = on)));
        }
        if (s.Layout.Style == MenuStyle.Launchpad)
        {
            Card("Icon density", "How many apps share a page. Fewer means bigger icons with more room around them.", "",
                Combo(["Spacious", "Comfortable", "Compact"], (int)s.Layout.LaunchpadDensity,
                    i => Set(x => x.Layout.LaunchpadDensity = (LaunchpadDensity)i)));
        }
        if (s.Layout.Style == MenuStyle.Windows10)
        {
            Card("Show more tiles", "Make each tile group four medium tiles wide instead of three.", "",
                Toggle(s.Layout.MoreTiles, on => Set(x => x.Layout.MoreTiles = on)));
            Card("Show most used apps", "List the apps you open most above the app list.", "",
                Toggle(s.Layout.MostUsed10, on => Set(x => x.Layout.MostUsed10 = on)));
        }
        if (s.Layout.Style == MenuStyle.Windows11)
        {
            Card("Pinned icon size", null, "",
                Combo(["Small", "Medium", "Large"], (int)s.Layout.IconSize, i => Set(x => x.Layout.IconSize = (IconSize)i)));
            Card("Open to", "What the menu shows when it opens.", "",
                Combo(["Pinned", "All apps"], (int)s.Layout.StartPage, i => Set(x => x.Layout.StartPage = (StartPage)i)));
        }

        // App list --------------------------------------------------------------------------------
        Header("App list");
        Card("Tidy the app list",
            "Put admin and developer tools in a Tools section at the end, and leave out readmes, licences, web links and uninstallers. Search still finds them.",
            "", Toggle(s.Layout.TidyAppList, on => Set(x => x.Layout.TidyAppList = on)));
        Card("One app per folder",
            "Show only each program folder's main app, like 7-Zip File Manager for 7-Zip. Its other shortcuts are under \"More from\" when you right-click it.",
            "", Toggle(s.Layout.OneAppPerFolder, on => Set(x => x.Layout.OneAppPerFolder = on)));
        Card("Folders", "Where folders go in app lists that have them (Windows XP and Windows 7 styles).", "",
            Combo(["At the end", "At the start"], s.Layout.FoldersFirst ? 1 : 0, i => Set(x => x.Layout.FoldersFirst = i == 1)));

        // Position --------------------------------------------------------------------------------
        Header("Position");
        Card("Placement", Unless(Fills, null), "",
            Combo(["Follow taskbar alignment", "Center", "Left", "Right", "At the mouse pointer"], (int)s.Position.Placement,
                i => Set(x => x.Position.Placement = (MenuPlacement)i)));
        Card("Monitor", "Used when opening with the keyboard. Clicking a Start button always opens on that monitor.", "",
            Combo(["Where the active window is", "Where the mouse pointer is", "Primary monitor"], (int)s.Position.Monitor,
                i => Set(x => x.Position.Monitor = (MonitorChoice)i)));
        Card("Distance from screen edges", Unless(Fills, "In pixels at 100% display scaling."), "",
            Number(s.Position.Margin, 0, 64, 1, v => Set(x => x.Position.Margin = v)));

        // Recommended -----------------------------------------------------------------------------
        Page("recommended", "Recommended");
        Card("Show Recommended", Unless(s.Layout.Style != MenuStyle.Windows11, "Below your pinned apps."), "",
            Toggle(s.Layout.ShowRecommended, on => SetAndRebuild(x => x.Layout.ShowRecommended = on)));
        // Other styles list these too, whether or not Windows 11's section is shown.
        string? ForRecent(string? description, bool usedHere) =>
            s.Layout.Style == MenuStyle.Windows11 && !s.Layout.ShowRecommended
                ? $"{description} Not used while Show Recommended is off.".TrimStart()
                : Unless(!usedHere, description);
        bool listsFiles = s.Layout.Style is MenuStyle.Windows11 or MenuStyle.WindowsXP or MenuStyle.Launchpad or MenuStyle.Plasma;
        bool listsApps = listsFiles && s.Layout.Style != MenuStyle.Plasma; // Its History has only files.
        Card("Recently opened files", ForRecent("From the Windows Recent items list.", listsFiles), "",
            Toggle(s.Recommended.RecentFiles, on => Set(x => x.Recommended.RecentFiles = on)), indent: true);
        Card("Recently installed apps", ForRecent("Until you open them, or for the number of days below.", listsApps), "",
            Toggle(s.Recommended.NewApps, on => Set(x => x.Recommended.NewApps = on)), indent: true);
        Card("Days an app counts as new", ForRecent(null, listsApps), null,
            Number(s.Recommended.NewAppDays, 1, 60, 1, v => Set(x => x.Recommended.NewAppDays = (int)v)), indent: true);
        Card("Number of items", ForRecent(null, listsFiles), null,
            Number(s.Recommended.Count, 2, 24, 2, v => Set(x => x.Recommended.Count = (int)v)), indent: true);

        // Search ----------------------------------------------------------------------------------
        Page("search", "Search");
        Card("Files and folders", "From the Windows Search index, so only indexed locations are searched.", "",
            Toggle(s.Search.Files, on => SetAndRebuild(x => x.Search.Files = on)));
        Card("File results", null, null,
            Number(s.Search.MaxFileResults, 1, 20, 1, v => Set(x => x.Search.MaxFileResults = (int)v)), enabled: s.Search.Files, indent: true);
        Card("Indexed locations", "Choose which folders Windows Search indexes.", null,
            ActionButton("Open", () => Process.Start(new ProcessStartInfo("ms-settings:cortana-windowssearch") { UseShellExecute = true })?.Dispose()),
            enabled: s.Search.Files, indent: true);
        Card("Settings pages", null, "",
            Toggle(s.Search.SettingsPages, on => Set(x => x.Search.SettingsPages = on)));
        Card("Calculator", "Type a sum like 12*7 or sqrt(2); Enter copies the answer.", "",
            Toggle(s.Search.Calculator, on => Set(x => x.Search.Calculator = on)));
        Card("Commands, paths and websites", "Start with > to run a command, as in the Run dialog. Paths and web addresses open directly.", "",
            Toggle(s.Search.Commands, on => Set(x => x.Search.Commands = on)));
        Card("Search the web", "Adds a web search result. Off by default, so nothing you type leaves your PC unless you choose it.", "",
            Toggle(s.Search.Web, on => SetAndRebuild(x => x.Search.Web = on)));
        // Opens in your default browser, whichever engine.
        var engines = SearchSettings.Engines.Select(e => e.Name).Append("Custom address").ToArray();
        var engineValues = SearchSettings.Engines.Select(e => e.Engine).Append(WebSearchEngine.Custom).ToArray();
        Card("Search engine", "Results open in your default browser.", null,
            Combo(engines, Array.IndexOf(engineValues, s.Search.Engine), i => SetAndRebuild(x =>
            {
                x.Search.Engine = engineValues[i];
                // A built-in engine's address becomes the starting point for a custom one.
                if (i < SearchSettings.Engines.Length)
                    x.Search.WebSearchUrl = SearchSettings.Engines[i].Url;
            })),
            enabled: s.Search.Web, indent: true);
        if (s.Search.Engine == WebSearchEngine.Custom)
        {
            var urlBox = new TextBox { Text = s.Search.WebSearchUrl, Width = 320, IsEnabled = s.Search.Web };
            urlBox.LostFocus += (_, _) =>
            {
                string address = urlBox.Text.Trim();
                bool valid = SearchSettings.IsSearchAddress(address);
                urlBox.Description = valid ? null : Caption("Not saved: it has to start with https:// or http:// and have %s in it.");
                if (valid && address != _settings.Current.Search.WebSearchUrl)
                    Set(x => x.Search.WebSearchUrl = address);
            };
            Card("Search address", "%s is replaced by what you typed.", null, urlBox, enabled: s.Search.Web, indent: true);
        }

        // Footer ----------------------------------------------------------------------------------
        Page("footer", "Folders and account");
        bool hasFooter = s.Layout.Style is MenuStyle.Windows11 or MenuStyle.Reimagined or MenuStyle.Launchpad;
        Card("Show account name", Unless(!hasFooter, null), "",
            Toggle(s.Footer.ShowUserName, on => Set(x => x.Footer.ShowUserName = on)));
        Header("Folders next to the power button");
        if (ShowingWholePage && Unless(!hasFooter, null) is { } note)
            Sections.Children.Add(Caption(note)); // Once, rather than on every folder.
        foreach (var folder in Enum.GetValues<FooterFolder>())
        {
            Card(Layouts.MenuContext.FolderDisplayName(folder), _query is null ? null : Unless(!hasFooter, null), null,
                Toggle(s.Footer.Folders.Contains(folder), on => Set(x =>
                {
                    x.Footer.Folders.Remove(folder);
                    if (on)
                        x.Footer.Folders.Add(folder);
                })));
        }

        // Hidden apps -----------------------------------------------------------------------------
        Page("hidden", "Hidden apps");
        if (s.HiddenApps.Count == 0)
        {
            Card("No hidden apps", "To hide an app, right-click it in the menu and choose Hide from Start. Select several to hide them together.",
                "", new Border());
        }
        else
        {
            Card("Unhide all", s.HiddenApps.Count == 1 ? "1 app is hidden." : $"{s.HiddenApps.Count} apps are hidden.", "",
                ActionButton("Unhide all", () => SetAndRebuild(x => x.HiddenApps.Clear())));
            Header("Hidden from the Start menu");
            var apps = HiddenAppRecords();
            string NameOf(string id) => apps.TryGetValue(id, out var r) ? r.Name : id;
            foreach (string hidden in s.HiddenApps.OrderBy(NameOf, StringComparer.CurrentCultureIgnoreCase))
            {
                string id = hidden;
                var record = apps.GetValueOrDefault(id);
                Card(NameOf(id), record is null ? "Not installed right now" : null, "",
                    ActionButton("Unhide", () => SetAndRebuild(x =>
                        x.HiddenApps.RemoveAll(h => string.Equals(h, id, StringComparison.OrdinalIgnoreCase)))),
                    imagePath: record?.IconPath);
            }
        }

        // Behavior --------------------------------------------------------------------------------
        Page("behavior", "Behavior");
        Card("Start with Windows", "Run Doorstep when you sign in.", "",
            Toggle(Shell.AutoStart.IsEnabled, on =>
            {
                try
                {
                    Shell.AutoStart.Set(on);
                }
                catch (Exception ex)
                {
                    Storage.ErrorLog.Write("Start with Windows", ex);
                }
            }));
        Card("Windows key","When off, the Windows key opens the Windows Start menu.", "",
            Toggle(s.Behavior.OpenOnWinKey, on => Set(x => x.Behavior.OpenOnWinKey = on)));
        Card("Taskbar Start button", "When off, the Start button opens the Windows Start menu.", "",
            Toggle(s.Behavior.OpenOnStartButton, on => Set(x => x.Behavior.OpenOnStartButton = on)));
        Card("Ctrl+Esc", null, "",
            Toggle(s.Behavior.OpenOnCtrlEsc, on => Set(x => x.Behavior.OpenOnCtrlEsc = on)));
        Card("Animations", null, "",
            Toggle(s.Behavior.Animations, on => Set(x => x.Behavior.Animations = on)));
        Card("Recent files in app menus", "Right-click an app to see files it opened recently.", "",
            Toggle(s.Behavior.JumpListsInContextMenu, on => Set(x => x.Behavior.JumpListsInContextMenu = on)));

        // Advanced --------------------------------------------------------------------------------
        Page("advanced", "Advanced");
        var fileButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        fileButtons.Children.Add(ActionButton("Open file", OpenSettingsFile));
        fileButtons.Children.Add(ActionButton("Show in folder", () =>
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{SettingsService.FilePath}\"") { UseShellExecute = false })?.Dispose()));
        Card("Settings file", "Edit settings.json by hand. Changes apply as soon as you save.", "", fileButtons);
        var elevatedStatus = Caption("Checking…");
        elevatedStatus.MaxWidth = 360;
        elevatedStatus.TextAlignment = TextAlignment.Right;
        Card("Administrator windows", "Whether the Windows key opens this menu while an app running as administrator has focus.",
            "", elevatedStatus);
        if (_lastCardShown)
            _ = UpdateElevatedStatusAsync(elevatedStatus);
        Card("Show diagnostics", "App count, scan time and open latency in the menu footer.", "",
            Toggle(s.Layout.ShowDiagnostics, on => Set(x => x.Layout.ShowDiagnostics = on)));
        Card("Reset to defaults", "Your pinned apps aren't affected.", "",
            ActionButton("Reset", () => _ = ConfirmResetAsync()));

        if (_query is not null && _matches == 0)
            Sections.Children.Add(Caption("No settings match. Try a different word."));
        RestoreFocus(focused);
    }

    /// <summary>Launchpad covers the whole screen.</summary>
    private bool Fills => _settings.Current.Layout.Style == MenuStyle.Launchpad;

    /// <summary>A card's description, with a note if the setting does nothing in the current menu style.</summary>
    private string? Unless(bool unused, string? description) =>
        unused ? $"{description} The {StyleNames[(int)_settings.Current.Layout.Style]} style doesn't use this.".TrimStart() : description;

    // Building the page anew removes the control that was just used, and the keyboard focus with it.
    // So it goes back to the same card, or the nearest one if that's gone (an app that was unhidden).

    private (int Index, string? Card, FocusState State)? FocusedElement()
    {
        if (Root.XamlRoot is not { } root || FocusManager.GetFocusedElement(root) is not DependencyObject focused)
            return null;
        var state = (focused as Control)?.FocusState ?? FocusState.Programmatic;
        for (var element = focused; element is not null; element = VisualTreeHelper.GetParent(element))
            if (element is UIElement child && Sections.Children.IndexOf(child) is >= 0 and var index)
                return (index, (child as SettingsCard)?.Title, state == FocusState.Unfocused ? FocusState.Programmatic : state);
        return null;
    }

    private void RestoreFocus((int Index, string? Card, FocusState State)? focused)
    {
        if (focused is not var (index, card, state))
            return;
        Sections.UpdateLayout(); // The new controls can't take the focus before this.
        var nearest = Sections.Children.Select((element, i) => (Element: element, Distance: Math.Abs(i - index)))
            .OrderBy(e => card is not null && (e.Element as SettingsCard)?.Title == card ? 0 : 1).ThenBy(e => e.Distance);
        foreach (var (element, _) in nearest)
            if (element is GridView picker ? picker.Focus(state) : element is SettingsCard other && other.FocusControl(state))
                return;
    }

    /// <summary>
    /// Apps (name, icon file) by parsing name, from the menu's last app scan (this window runs in
    /// its own process, without the app list).
    /// </summary>
    private static Dictionary<string, Apps.AppRecord> HiddenAppRecords()
    {
        var names = new Dictionary<string, Apps.AppRecord>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(Storage.AppPaths.AppSnapshot) &&
                System.Text.Json.JsonSerializer.Deserialize(File.ReadAllBytes(Storage.AppPaths.AppSnapshot),
                    Storage.StartJsonContext.Default.ListAppRecord) is { } records)
                foreach (var record in records)
                    names.TryAdd(record.ParsingName, record);
        }
        catch (Exception ex)
        {
            Storage.ErrorLog.Write("Hidden apps", ex);
        }
        return names;
    }

    // ---------------------------------------------------------------------------------------------
    // Menu style picker
    // ---------------------------------------------------------------------------------------------

    private static readonly string[] StyleNames = ["Windows 11", "Reimagined (preview)", "Windows 7", "Windows XP", "Windows 10", "KDE Plasma", "Launchpad"];

    private static readonly string[] StyleDescriptions =
    [
        "Like the menu Windows ships.",
        "A redesign that fixes common annoyances. Work in progress.",
        "Two columns: your programs, then folders and shut down.",
        "Your name on top, programs and places below, All programs as cascading menus.",
        "A rail of shortcuts, your apps A to Z, and pinned apps as tiles you can resize.",
        "Big favorites first, categories down the side, places a tab away.",
        "Every app as a big icon across the screen, in pages, with folders.",
    ];

    /// <summary>One tile per menu style, each with a small sketch of its layout.</summary>
    private GridView StylePicker(MenuStyle current)
    {
        var picker = new GridView
        {
            SelectionMode = ListViewSelectionMode.Single,
            Margin = new Thickness(-4, 0, 0, 0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(picker, "Menu style");
        foreach (var style in Enum.GetValues<MenuStyle>())
        {
            var tile = new StackPanel { Width = 196, Spacing = 4, Padding = new Thickness(8) };
            tile.Children.Add(new Border
            {
                Height = 132,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Root.ActualTheme == ElementTheme.Light
                    ? Windows.UI.Color.FromArgb(0xFF, 0xF3, 0xF3, 0xF3)
                    : Windows.UI.Color.FromArgb(0xFF, 0x2C, 0x2C, 0x2C)),
                Child = StyleSketch(style),
            });
            tile.Children.Add(new TextBlock { Text = StyleNames[(int)style], Margin = new Thickness(2, 6, 0, 0) });
            tile.Children.Add(new TextBlock
            {
                Text = StyleDescriptions[(int)style],
                FontSize = 12,
                Opacity = 0.75,
                TextWrapping = TextWrapping.Wrap,
                Height = 52, // Three lines.
                Margin = new Thickness(2, 0, 0, 0),
            });
            var item = new GridViewItem { Content = tile, Tag = style };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, StyleNames[(int)style]);
            picker.Items.Add(item);
        }
        picker.SelectedIndex = (int)current;
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedItem is GridViewItem { Tag: MenuStyle style } && style != _settings.Current.Layout.Style)
                SetAndRebuild(x => x.Layout.Style = style); // Size and style-specific cards change.
        };
        return picker;
    }

    /// <summary>A rough drawing of a menu style, made of blocks, for the picker.</summary>
    private Canvas StyleSketch(MenuStyle style)
    {
        var ink = Root.ActualTheme == ElementTheme.Light
            ? Windows.UI.Color.FromArgb(0x40, 0, 0, 0)
            : Windows.UI.Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF);
        var accent = Windows.UI.Color.FromArgb(0xFF, 0x4C, 0xC2, 0xFF);
        var canvas = new Canvas { Width = 180, Height = 132 };

        void Block(double x, double y, double w, double h, double radius = 2, Windows.UI.Color? color = null)
        {
            var r = new Microsoft.UI.Xaml.Shapes.Rectangle
            {
                Width = w,
                Height = h,
                RadiusX = radius,
                RadiusY = radius,
                Fill = new SolidColorBrush(color ?? ink),
            };
            Canvas.SetLeft(r, x);
            Canvas.SetTop(r, y);
            canvas.Children.Add(r);
        }

        // Every sketch: the menu's outline.
        if (style != MenuStyle.Launchpad) // That one is the whole screen.
            Block(30, 8, 120, 116, 6, Windows.UI.Color.FromArgb(0x18, ink.R, ink.G, ink.B));
        if (style is not (MenuStyle.Windows7 or MenuStyle.Windows10 or MenuStyle.Launchpad)) // These have no footer bar.
        {
            Block(30, 112, 120, 12, 0, Windows.UI.Color.FromArgb(0x20, ink.R, ink.G, ink.B));
            Block(38, 115, 6, 6, 3);
            Block(136, 115, 6, 6, 3);
        }

        switch (style)
        {
            case MenuStyle.Windows11:
                Block(40, 15, 100, 8, 4);                       // Search pill
                Block(40, 29, 18, 3);                           // "Pinned"
                for (int row = 0; row < 3; row++)               // Pinned grid
                    for (int col = 0; col < 6; col++)
                        Block(42 + col * 16, 37 + row * 14, 9, 9, 2, row == 0 && col == 0 ? accent : null);
                Block(40, 82, 26, 3);                           // "Recommended"
                for (int row = 0; row < 2; row++)
                    for (int col = 0; col < 2; col++)
                    {
                        Block(42 + col * 50, 90 + row * 10, 6, 6);
                        Block(51 + col * 50, 91 + row * 10, 30, 3);
                    }
                break;

            case MenuStyle.Windows7:
                Block(34, 12, 72, 96, 4, Windows.UI.Color.FromArgb(0x30, ink.R, ink.G, ink.B)); // Program list panel
                for (int row = 0; row < 7; row++)
                {
                    Block(39, 17 + row * 10, 6, 6, 1, row == 0 ? accent : null);
                    Block(49, 18 + row * 10, 28 + (row * 13 % 24), 3);
                }
                Block(39, 89, 30, 3);                           // "All programs"
                Block(38, 97, 64, 7, 2);                        // Search
                Block(114, 14, 14, 14, 7);                      // Picture
                for (int row = 0; row < 7; row++)               // Folder and system links
                    Block(114, 34 + row * 9, 26 - (row % 3) * 3, 3);
                Block(114, 98, 24, 8, 2, accent);               // Shut down
                break;

            case MenuStyle.WindowsXP:
                Block(30, 8, 120, 17, 6, Windows.UI.Color.FromArgb(0x30, ink.R, ink.G, ink.B)); // Header bar
                Block(36, 11, 11, 11, 6, accent);               // Picture
                Block(51, 15, 28, 3);                           // Name
                Block(108, 12, 36, 8, 4);                       // Search
                Block(34, 29, 66, 80, 3, Windows.UI.Color.FromArgb(0x30, ink.R, ink.G, ink.B)); // Programs panel
                for (int row = 0; row < 2; row++)               // Pinned, larger
                {
                    Block(38, 33 + row * 11, 8, 8, 1);
                    Block(50, 35 + row * 11, 30, 3);
                }
                for (int row = 0; row < 5; row++)               // Most used
                {
                    Block(38, 59 + row * 8, 5, 5, 1);
                    Block(47, 60 + row * 8, 22 + (row * 11 % 20), 3);
                }
                Block(58, 101, 22, 3);                          // All programs
                Block(84, 100, 6, 5, 1, accent);                // its arrow
                for (int row = 0; row < 8; row++)               // Places
                    Block(106, 32 + row * 9, 30 - (row % 3) * 4, 3);
                break;

            case MenuStyle.Windows10:
                Block(34, 14, 6, 5, 1);                         // Rail: menu button, then shortcuts at the bottom
                for (int row = 0; row < 4; row++)
                    Block(34, 82 + row * 9, 6, 5, 1);
                Block(46, 14, 40, 5, 2);                        // Search
                for (int row = 0; row < 8; row++)               // Apps A to Z
                {
                    Block(46, 25 + row * 11, 5, 5, 1);
                    Block(54, 26 + row * 11, 18 + (row * 7 % 12), 3);
                }
                Block(92, 14, 24, 24, 3, accent);               // Tiles: medium, medium, wide, small
                Block(119, 14, 24, 24, 3);
                Block(92, 41, 51, 24, 3);
                Block(92, 68, 11, 11, 2);
                Block(106, 68, 11, 11, 2);
                Block(92, 82, 24, 24, 3);
                break;

            case MenuStyle.Plasma:
                Block(30, 8, 120, 15, 6, Windows.UI.Color.FromArgb(0x30, ink.R, ink.G, ink.B)); // Header
                Block(35, 11, 9, 9, 5, accent);                 // Picture
                Block(48, 14, 22, 3);                           // Name
                Block(100, 11, 44, 8, 3);                       // Search
                for (int row = 0; row < 7; row++)               // Categories
                {
                    Block(35, 29 + row * 11, 5, 5, 1);
                    Block(43, 30 + row * 11, 18 + (row * 5 % 10), 3);
                }
                Block(70, 26, 1, 82, 0, Windows.UI.Color.FromArgb(0x30, ink.R, ink.G, ink.B));
                for (int row = 0; row < 3; row++)               // Big favorites
                    for (int col = 0; col < 3; col++)
                        Block(78 + col * 22, 30 + row * 25, 14, 14, 3, row == 0 && col == 0 ? accent : null);
                break;

            case MenuStyle.Launchpad:
                Block(4, 4, 172, 124, 4, Windows.UI.Color.FromArgb(0x18, ink.R, ink.G, ink.B)); // The whole screen
                Block(72, 10, 36, 6, 3);                        // Search
                for (int row = 0; row < 3; row++)               // Big icons
                    for (int col = 0; col < 6; col++)
                    {
                        Block(22 + col * 24, 26 + row * 30, 14, 14, 4, row == 0 && col == 0 ? accent : null);
                        Block(23 + col * 24, 43 + row * 30, 12, 2);
                    }
                Block(83, 118, 4, 4, 2, accent);                // Page dots
                Block(91, 118, 4, 4, 2);
                break;

            case MenuStyle.Reimagined:
                Block(38, 15, 104, 8, 2);                       // Search
                Block(38, 29, 20, 3);                           // "All apps"
                for (int row = 0; row < 7; row++)               // One list, no extra click
                {
                    Block(40, 37 + row * 10, 6, 6, 1, row == 0 ? accent : null);
                    Block(50, 38 + row * 10, 40 + (row * 17 % 40), 3);
                }
                break;
        }
        return canvas;
    }

    private static async Task UpdateElevatedStatusAsync(TextBlock status)
    {
        // Runs in its own process, so ask whether the helper process is running.
        if (System.Diagnostics.Process.GetProcessesByName("StartHookHost").Length > 0)
        {
            status.Text = "Working";
            return;
        }
        bool registered = await Task.Run(HookBridge.IsHostTaskRegistered);
        status.Text = registered
            ? "Set up, but the helper isn't running. Restart Doorstep."
            : "Not set up. Install with the -Elevated option (needs administrator) to turn this on.";
    }

    private async Task ConfirmResetAsync()
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = "Reset Start menu settings?",
            Content = "All settings go back to their defaults. Your pinned apps stay as they are.",
            PrimaryButtonText = "Reset",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = Root.ActualTheme,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            _settings.ResetToDefaults(); // source null: rebuild this page too.
    }

    private static void OpenSettingsFile()
    {
        try
        {
            Process.Start(new ProcessStartInfo(SettingsService.FilePath) { UseShellExecute = true })?.Dispose();
        }
        catch
        {
            // No app associated with .json.
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{SettingsService.FilePath}\"") { UseShellExecute = false })?.Dispose();
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Building blocks
    // ---------------------------------------------------------------------------------------------

    // Build() walks every category in order. Page() marks where each one starts; Header() and
    // Card() add to the window only for the selected category, or, while "Find a setting" has
    // text, for cards whose title or description matches it, grouped under their category.

    private string _page = "appearance";
    private string _pageTitle = "Appearance";
    private string? _query;
    private string _buildingKey = "";
    private string _buildingTitle = "";
    private bool _buildingTitleShown;
    private bool _lastCardShown;
    private int _matches;

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer is not { Tag: string key } item)
            return;
        _page = key;
        _pageTitle = item.Content as string ?? key;
        ShowPage();
    }

    // The highlighted category can be clicked too: the selection doesn't change, but it ends a search.
    private void OnNavItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (_query is not null && args.InvokedItemContainer is { Tag: string key } && key == _page)
            ShowPage();
    }

    private void ShowPage()
    {
        if (_query is not null)
        {
            _query = null;
            FindBox.Text = ""; // Picking a category ends a search.
        }
        Build();
        PageScroller.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void OnFindTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        // Any reason counts (typing, paste, screen-reader edits); clearing the box from
        // ShowPage comes back here with _query already null and stops below.
        string text = sender.Text.Trim();
        string? query = text.Length == 0 ? null : text;
        if (query == _query)
            return;
        // The category stays highlighted during a search (clearing NavigationView's selection
        // leaves its marker drawn), and clearing the search goes back to that category.
        _query = query;
        Build();
        PageScroller.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void Page(string key, string title)
    {
        _buildingKey = key;
        _buildingTitle = title;
        _buildingTitleShown = false;
    }

    private bool ShowingWholePage => _query is null && _buildingKey == _page;

    private void Header(string text)
    {
        if (ShowingWholePage)
            AddHeader(text);
    }

    private void AddHeader(string text, double space = 24)
    {
        var header = new TextBlock { Text = text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(1, space, 0, 6) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(header, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        Sections.Children.Add(header);
    }

    private void Card(string title, string? description, string? glyph, FrameworkElement control,
        bool enabled = true, bool indent = false, string? imagePath = null)
    {
        _lastCardShown = false;
        if (_query is not null)
        {
            bool match = title.Contains(_query, StringComparison.CurrentCultureIgnoreCase)
                || (description?.Contains(_query, StringComparison.CurrentCultureIgnoreCase) ?? false)
                || _buildingTitle.Contains(_query, StringComparison.CurrentCultureIgnoreCase);
            if (!match)
                return;
            if (!_buildingTitleShown)
            {
                // The first result of a category gets the category's name above it.
                if (_matches > 0 || Sections.Children.Count > 0)
                    AddHeader(_buildingTitle);
                else
                    AddHeader(_buildingTitle, space: 0);
                _buildingTitleShown = true;
            }
            _matches++;
            indent = false; // Out of context, the indent would point at nothing.
        }
        else if (!ShowingWholePage)
        {
            return;
        }

        Sections.Children.Add(new SettingsCard(title, description, glyph, control, enabled, imagePath)
        {
            Margin = indent ? new Thickness(52, 0, 0, 0) : default,
        });
        _lastCardShown = true;
    }
    /// <summary>Small secondary text, styled in code (no resource lookups; see SettingsCard.xaml).</summary>
    private static TextBlock Caption(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Opacity = 0.75,
        TextWrapping = TextWrapping.Wrap,
    };
    private static ComboBox Combo(string[] options, int selected, Action<int> onChange)
    {
        var combo = new ComboBox { MinWidth = 220 };
        foreach (string option in options)
            combo.Items.Add(option);
        combo.SelectedIndex = selected;
        combo.SelectionChanged += (_, _) =>
        {
            // Picked from the open list: wait until that has closed and given the focus back to the
            // box. A change can build the page anew, which keeps the focus only if it's on the page.
            if (!combo.IsDropDownOpen)
                Apply();
        };
        combo.DropDownClosed += (_, _) => Apply();
        return combo;

        void Apply()
        {
            if (combo.SelectedIndex < 0 || combo.SelectedIndex == selected)
                return;
            selected = combo.SelectedIndex;
            onChange(selected);
        }
    }

    private static ToggleSwitch Toggle(bool isOn, Action<bool> onChange)
    {
        var toggle = new ToggleSwitch { IsOn = isOn, MinWidth = 0 };
        toggle.Toggled += (_, _) => onChange(toggle.IsOn);
        return toggle;
    }

    private static NumberBox Number(double value, double min, double max, double step, Action<double> onChange)
    {
        var box = new NumberBox
        {
            Value = value,
            Minimum = min,
            Maximum = max,
            SmallChange = step,
            LargeChange = step * 10,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            ValidationMode = NumberBoxValidationMode.InvalidInputOverwritten,
            MinWidth = 160,
        };
        box.ValueChanged += (_, e) =>
        {
            if (!double.IsNaN(e.NewValue))
                onChange(e.NewValue);
        };
        return box;
    }

    private static Button ActionButton(string text, Action onClick)
    {
        var button = new Button { Content = text, MinWidth = 120 };
        button.Click += (_, _) => onClick();
        return button;
    }
}
