using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Win32;
using Windows.Graphics;
using Windows.System;
using Doorstep.Apps;
using Doorstep.Layouts;
using Doorstep.Native;
using Doorstep.Search;
using Doorstep.Settings;
using Doorstep.Storage;
using WinRT.Interop;

namespace Doorstep;

/// <summary>
/// The Start window: backdrop, theme, corners, where it opens, showing and hiding, the entrance
/// animation and keyboard routing. What's inside is the chosen layout (see Layouts/).
/// </summary>
public sealed partial class StartWindow : Window
{
    private readonly nint _hwnd;
    private readonly SettingsService _settings;
    private readonly AppCatalog _catalog;
    private readonly RecommendedService _recommended;
    private readonly MenuContext _context;
    private StartSettings S => _settings.Current;
    private string? _appliedBackdropKey;

    private IStartLayout? _layout;
    private MenuStyle _layoutStyle;

    private bool _shown;
    private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();

    private long _pendingShowTimestamp;
    private double _lastLatencyMs = double.NaN;
    private int _startButtonCount = -1;
    private string? _status;

    internal StartWindow(AppCatalog catalog, StateStore state, SettingsService settings, SearchEngine search,
        RecommendedService recommended, ShellWorker worker)
    {
        _catalog = catalog;
        _settings = settings;
        _recommended = recommended;

        InitializeComponent();
        _hwnd = WindowNative.GetWindowHandle(this);
        ConfigureWindow();
        CreateResizeGrips();

        _context = new MenuContext(this, catalog, state, settings, search, recommended, worker);
        _context.AppsChanged += UpdateStatus;
        _context.Selection.Changed += UpdateSelectionBar;
        _context.UndoChanged += UpdateUndoBar;
        ApplySettings();
        _settings.Changed += _ => ApplySettings();
        // Queued, so the backdrop is made once XAML has the new theme everywhere.
        RootGrid.ActualThemeChanged += (_, _) => DispatcherQueue.TryEnqueue(ApplyBackdrop);

        Activated += OnActivated;
        AppWindow.Closing += OnClosing;
        WatchForeground();
        RootGrid.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnRootKeyDown), handledEventsToo: true);
        RootGrid.PreviewKeyDown += OnRootPreviewKeyDown;
        RootGrid.CharacterReceived += OnRootCharacterReceived;
        ScheduleTrim(); // Starting up touches a lot that a menu nobody has opened yet doesn't need.
    }

    /// <summary>Our setting, and Windows' own "Animation effects" (Accessibility › Visual effects).</summary>
    internal bool AnimationsOn => S.Behavior.Animations && _uiSettings.AnimationsEnabled;

    /// <summary>Windows' "Text size" (Accessibility), 1 to 2.25: for sizes that don't follow the text by themselves.</summary>
    internal double TextScale => _uiSettings.TextScaleFactor;

    /// <summary>Physical pixels per XAML unit on the menu's monitor (the primary one until it has opened).</summary>
    internal double Scale => _display is null ? ScaleFor(DisplayArea.Primary) : ScaleFor(_display);

    internal bool IsShown => _shown;

    /// <summary>The program is exiting, so the window may really close.</summary>
    internal bool Quitting { get; set; }

    /// <summary>Alt+F4 puts the menu away. The window has to stay, or it could never open again.</summary>
    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (Quitting)
            return;
        args.Cancel = true;
        HideMenu();
    }

    private void ConfigureWindow()
    {
        var presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;

        // We animate the content ourselves; DWM's default show/hide transition would add latency.
        unsafe
        {
            int disable = 1;
            Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_TRANSITIONS_FORCEDISABLED, &disable, sizeof(int));
        }

        // Layered, so the whole window (backdrop included) can fade in. That also hides the
        // frames right after showing, before the backdrop has started, which were drawn black.
        nint exStyle = Win32.GetWindowLongPtrW(_hwnd, Win32.GWL_EXSTYLE);
        Win32.SetWindowLongPtrW(_hwnd, Win32.GWL_EXSTYLE, exStyle | Win32.WS_EX_LAYERED);
        SetWindowAlpha(255);
    }

    private byte _alpha = 255;

    private void SetWindowAlpha(byte alpha)
    {
        if (alpha == _alpha && alpha != 255)
            return;
        _alpha = alpha;
        Win32.SetLayeredWindowAttributes(_hwnd, 0, alpha, Win32.LWA_ALPHA);
    }

    // ---------------------------------------------------------------------------------------------
    // Fade in
    // ---------------------------------------------------------------------------------------------

    private const double FadeMs = 160;
    private long _fadeStart;
    private int _fadeFramesWaited;
    private bool _fading;

    /// <summary>Starts transparent; the ramp begins once XAML renders its first frame.</summary>
    private void BeginFade()
    {
        SetWindowAlpha(0);
        _fadeStart = 0;
        _fadeFramesWaited = 0;
        if (!_fading)
        {
            _fading = true;
            CompositionTarget.Rendering += OnFadeFrame;
        }
    }

    private void OnFadeFrame(object? sender, object e)
    {
        if (!_shown)
        {
            EndFade();
            return;
        }
        if (_fadeStart == 0)
        {
            // One frame for XAML and the backdrop to draw something, then start the ramp.
            if (++_fadeFramesWaited < 2)
                return;
            _fadeStart = Stopwatch.GetTimestamp();
        }
        double t = AnimationsOn ? Stopwatch.GetElapsedTime(_fadeStart).TotalMilliseconds / FadeMs : 1;
        if (t >= 1)
        {
            EndFade();
            return;
        }
        double eased = 1 - Math.Pow(1 - t, 3); // Ease out: quick at first, settling gently.
        SetWindowAlpha((byte)Math.Clamp(eased * 255, 1, 254));
    }

    private void EndFade()
    {
        CompositionTarget.Rendering -= OnFadeFrame;
        _fading = false;
        SetWindowAlpha(255);
    }

    // ---------------------------------------------------------------------------------------------
    // Settings and layout
    // ---------------------------------------------------------------------------------------------

    private void ApplySettings()
    {
        var appearance = S.Appearance;

        RootGrid.RequestedTheme = appearance.Theme switch
        {
            ThemeMode.Light => ElementTheme.Light,
            ThemeMode.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        ApplyBackdrop(); // After the theme, which can be part of it.

        unsafe
        {
            int corner = appearance.Corners switch
            {
                _ when S.Layout.Style == MenuStyle.Launchpad => 1, // Full screen.
                CornerStyle.Square => 1,     // DWMWCP_DONOTROUND
                CornerStyle.RoundSmall => 3, // DWMWCP_ROUNDSMALL
                _ => 2,                      // DWMWCP_ROUND
            };
            Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, &corner, sizeof(int));
        }

        if (_layout is null || _layoutStyle != S.Layout.Style)
            SwitchLayout(S.Layout.Style);
        else
            _layout.ApplySettings();

        if (_shown)
            AppWindow.MoveAndResize(ComputeBounds(null, keepDisplay: true));
        else
            _layout!.Reset(S.Layout.StartPage);
        UpdateStatus();
    }

    private void ApplyBackdrop()
    {
        var appearance = S.Appearance;
        float? tint = appearance.TintOpacity is { } t ? (float)t : null;
        // Only rebuild when it actually changed; recreating the controller flickers. Acrylic with a
        // tint of its own stops following light and dark, so then the theme is part of it.
        bool tinted = tint is not null && appearance.Backdrop is BackdropKind.Acrylic or BackdropKind.AcrylicThin;
        string key = $"{appearance.Backdrop}|{appearance.TintOpacity}|{(tinted ? (int)RootGrid.ActualTheme : 0)}";
        if (key == _appliedBackdropKey)
            return;
        _appliedBackdropKey = key;
        SystemBackdrop = appearance.Backdrop switch
        {
            BackdropKind.Acrylic => new TunedAcrylicBackdrop(DesktopAcrylicKind.Base, tint),
            BackdropKind.AcrylicThin => new TunedAcrylicBackdrop(DesktopAcrylicKind.Thin, tint),
            BackdropKind.Mica => new MicaBackdrop { Kind = MicaKind.Base },
            BackdropKind.MicaAlt => new MicaBackdrop { Kind = MicaKind.BaseAlt },
            _ => null,
        };
        SolidBackgroundLayer.Visibility = appearance.Backdrop == BackdropKind.Solid ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SwitchLayout(MenuStyle style)
    {
        try
        {
            _context.Selection.End();
            _context.Selection.LayoutActions = null;
            _context.UseIconSize(32); // The lists'. A style with bigger ones says so.
            var layout = StartLayouts.Create(style, _context);
            _layout?.Detach();
            _layout = layout;
            _layoutStyle = style;
            LayoutHost.Content = layout.View;
        }
        catch (Exception ex)
        {
            // A broken layout must not leave the menu empty: fall back to Windows 11.
            ErrorLog.Write($"Layout {style}", ex);
            if (style != MenuStyle.Windows11 && _layout is null)
                SwitchLayout(MenuStyle.Windows11);
        }
        if (_shown)
            _layout?.OnShowing();
    }

    // ---------------------------------------------------------------------------------------------
    // Show / hide
    // ---------------------------------------------------------------------------------------------

    public int StartButtonCount
    {
        set
        {
            _startButtonCount = value;
            UpdateStatus();
        }
    }

    public void SetStatus(string status)
    {
        _status = status;
        UpdateStatus();
    }

    /// <summary>
    /// Show once off-screen so XAML builds and lays out the tree, then hide. Later shows only
    /// have to render a frame.
    /// </summary>
    public void Prewarm()
    {
        var size = ScaledSize(DisplayArea.Primary);
        AppWindow.MoveAndResize(new RectInt32(-32000, -32000, size.Width, size.Height));
        _layout?.Reset(S.Layout.StartPage);
        AppWindow.Show(activateWindow: false);

        RootGrid.Loaded += (_, _) =>
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                MeasureFrameInsets();
                ApplyBackdrop(); // If the theme was only settled now.
                if (!_shown)
                    AppWindow.Hide();
            });
    }

    public void Toggle(PointInt32? anchor, long eventTimestamp)
    {
        if (_shown)
            HideMenu();
        else
            ShowMenu(anchor, eventTimestamp);
    }

    private void ShowMenu(PointInt32? anchor, long eventTimestamp)
    {
        _shown = true;
        _pendingShowTimestamp = eventTimestamp != 0 ? eventTimestamp : Stopwatch.GetTimestamp();

        var bounds = ComputeBounds(anchor);
        UpdateResizeGrips();
        AppWindow.MoveAndResize(bounds);
        BeginFade(); // Even without animations, so the first blank frames stay hidden.
        AppWindow.Show(activateWindow: true);
        // Moving between monitors with different scaling makes Windows resize the window for the
        // new DPI after the move; put our size back.
        if (AppWindow.Size.Width != bounds.Width || AppWindow.Size.Height != bounds.Height ||
            AppWindow.Position.X != bounds.X || AppWindow.Position.Y != bounds.Y)
            AppWindow.MoveAndResize(bounds);
        // First time at this scaling: now that the frame can be measured, place it exactly.
        // Still transparent at this point (BeginFade), so the correction isn't seen.
        if (MeasureFrameInsets())
            AppWindow.MoveAndResize(ComputeBounds(anchor, keepDisplay: true));

        if (Win32.GetForegroundWindow() != _hwnd)
        {
            Win32.SendMaskKey();
            Win32.SetForegroundWindow(_hwnd);
        }

        if (AnimationsOn && !_fullScreen) // Full screen just fades in.
        {
            // Rise from the taskbar: up from a bottom taskbar, down from a top one, sideways from
            // a vertical one.
            EntranceStoryboard.Stop(); // Its targets can only change while stopped.
            var slide = (DoubleAnimation)EntranceStoryboard.Children[0];
            bool horizontal = _taskbarEdge is Edge.Left or Edge.Right;
            Storyboard.SetTargetProperty(slide, horizontal ? "X" : "Y");
            slide.From = _taskbarEdge is Edge.Top or Edge.Left ? -40 : 40;
            ContentTranslate.X = 0;
            ContentTranslate.Y = 0;
            EntranceStoryboard.Begin();
        }
        _recommended.RefreshTimes();
        _context.CheckIconSize();
        _layout?.OnShowing();
        CompositionTarget.Rendering += OnFirstFrameAfterShow;
    }

    // ---------------------------------------------------------------------------------------------
    // Selection bar: what can be done to several picked items, over the bottom of any layout
    // ---------------------------------------------------------------------------------------------

    private Border? _selectionBar;
    private int _announcedSelection;

    private void UpdateSelectionBar()
    {
        var selection = _context.Selection;
        if (!selection.IsActive)
        {
            _announcedSelection = 0;
            if (_selectionBar is not null)
                _selectionBar.Visibility = Visibility.Collapsed;
            return;
        }
        _context.DropUndo(); // Its bar is in the same place.

        var bar = new CommandBar
        {
            DefaultLabelPosition = CommandBarDefaultLabelPosition.Right,
            IsDynamicOverflowEnabled = true,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        foreach (var action in selection.Actions())
        {
            var button = new AppBarButton { Label = action.Text, Icon = new FontIcon { Glyph = action.Glyph } };
            if (action.Children is { } children)
            {
                var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top };
                foreach (var child in children)
                    if (child.Run is not null)
                        menu.Items.Add(Layouts.Selection.MenuItemFor(child));
                button.Flyout = menu;
            }
            else if (action.Run is { } run)
            {
                button.Click += (_, _) => run();
            }
            bar.PrimaryCommands.Add(button);
        }
        var all = new AppBarButton { Label = "Select all", Icon = new FontIcon { Glyph = "" } };
        all.Click += (_, _) => selection.SelectAll();
        bar.SecondaryCommands.Add(all);
        // The count and Done stay in view; the actions between them give way to "More" when the
        // menu is narrow.
        var done = new AppBarButton { Label = "Done", Icon = new FontIcon { Glyph = "" } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(done, "Done selecting");
        done.Click += (_, _) => selection.End();
        var doneBar = new CommandBar
        {
            DefaultLabelPosition = CommandBarDefaultLabelPosition.Right,
            OverflowButtonVisibility = CommandBarOverflowButtonVisibility.Collapsed,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        doneBar.PrimaryCommands.Add(new AppBarSeparator());
        doneBar.PrimaryCommands.Add(done);
        var row = new Grid { ColumnSpacing = 0 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var count = new TextBlock
        {
            Text = selection.Items.Count + " selected",
            Margin = new Thickness(14, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        };
        Grid.SetColumn(bar, 1);
        Grid.SetColumn(doneBar, 2);
        row.Children.Add(count);
        row.Children.Add(bar);
        row.Children.Add(doneBar);

        ShowBar(ref _selectionBar, "Selection", row);

        // Screen readers: focus stays on the list, so the new count has to be said.
        if (_announcedSelection != selection.Items.Count && selection.List is { } list)
        {
            _announcedSelection = selection.Items.Count;
            Announce(list, count.Text, "Doorstep.Selection");
        }
    }

    /// <summary>Shows a bar floating over the bottom of the menu.</summary>
    private void ShowBar([System.Diagnostics.CodeAnalysis.NotNull] ref Border? bar, string name, UIElement content)
    {
        if (bar is null)
        {
            bar = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(2),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Shadow = new ThemeShadow(),
                Translation = new System.Numerics.Vector3(0, 0, 32),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(bar, name);
            RootGrid.Children.Add(bar);
        }
        bar.Margin = new Thickness(12, 0, 12, S.Layout.Style == MenuStyle.Launchpad ? 64 : 12); // Above its page dots.
        bool light = RootGrid.ActualTheme == ElementTheme.Light;
        bar.Background = new SolidColorBrush(light
            ? Windows.UI.Color.FromArgb(0xFF, 0xF9, 0xF9, 0xF9) : Windows.UI.Color.FromArgb(0xFF, 0x2C, 0x2C, 0x2C));
        bar.BorderBrush = new SolidColorBrush(light
            ? Windows.UI.Color.FromArgb(0x30, 0, 0, 0) : Windows.UI.Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
        bar.Child = content;
        bar.Visibility = Visibility.Visible;
    }

    private static void Announce(FrameworkElement from, string text, string id)
    {
        var peer = FrameworkElementAutomationPeer.FromElement(from) ?? FrameworkElementAutomationPeer.CreatePeerForElement(from);
        peer?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted,
            AutomationNotificationProcessing.ImportantMostRecent, text, id);
    }

    // ---------------------------------------------------------------------------------------------
    // Undo bar: "Notepad hidden   Undo", for some seconds after taking something out of the menu
    // ---------------------------------------------------------------------------------------------

    private Border? _undoBar;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _undoTimer;

    private void UpdateUndoBar()
    {
        _undoTimer?.Stop();
        if (_context.Undo is not { } offer)
        {
            if (_undoBar is not null)
                _undoBar.Visibility = Visibility.Collapsed;
            return;
        }

        var message = new TextBlock
        {
            Text = offer.Message,
            Margin = new Thickness(14, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var undo = new HyperlinkButton
        {
            Content = "Undo",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            AllowFocusOnInteraction = false, // A click leaves the focus in the list.
        };
        ToolTipService.SetToolTip(undo, "Undo (Ctrl+Z)");
        undo.Click += (_, _) =>
        {
            bool focused = undo.FocusState != FocusState.Unfocused;
            _context.RunUndo();
            if (focused)
                _layout?.SearchBox?.Focus(FocusState.Programmatic); // The button is gone.
        };
        var row = new Grid { MinHeight = 40 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(undo, 1);
        row.Children.Add(message);
        row.Children.Add(undo);
        ShowBar(ref _undoBar, "Undo", row);
        if (_layout?.BottomControls is { ActualHeight: > 0 } controls)
        {
            double top = controls.TransformToVisual(RootGrid).TransformPoint(default).Y;
            _undoBar!.Margin = new Thickness(12, 0, 12, Math.Max(12, RootGrid.ActualHeight - top + 8));
        }
        Announce(_undoBar!, offer.Message + ". Press Control Z to undo.", "Doorstep.Undo");

        if (_undoTimer is null)
        {
            _undoTimer = DispatcherQueue.CreateTimer();
            _undoTimer.IsRepeating = false;
            _undoTimer.Tick += (_, _) => _context.DropUndo();
            // Not while the pointer is on its way to the button.
            _undoBar.PointerEntered += (_, _) => _undoTimer.Stop();
            _undoBar.PointerExited += (_, _) => _undoTimer.Start();
        }
        // At least as long as Windows' own notifications (Accessibility › Visual effects).
        _undoTimer.Interval = TimeSpan.FromSeconds(Math.Max(8, _uiSettings.MessageDuration));
        _undoTimer.Start();
    }

    // ---------------------------------------------------------------------------------------------
    // Questions
    // ---------------------------------------------------------------------------------------------

    private ContentDialog? _dialog;

    /// <summary>Asks over the menu. False on Cancel, Escape, or if the menu closes.</summary>
    internal async Task<bool> ConfirmAsync(string title, string text, string yes)
    {
        if (_dialog is not null || !_shown)
            return false;
        var dialog = _dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = RootGrid.ActualTheme,
            Title = title,
            Content = text,
            PrimaryButtonText = yes,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary && _shown;
        }
        finally
        {
            if (_dialog == dialog)
                _dialog = null;
        }
    }

    public void HideMenu()
    {
        if (!_shown)
            return;
        _shown = false;
        _dialog?.Hide();
        _dialog = null;
        ClosePopups();
        AppWindow.Hide();
        _context.DropUndo();

        // Next open starts fresh, like the system Start menu.
        _recommended.ScheduleRefresh(); // Keeps "5m ago" current for the next open.
        _context.Selection.End();
        _layout?.Reset(S.Layout.StartPage);
        ScheduleTrim();
    }

    /// <summary>
    /// Closes the right-click menus, flyouts and pop-ups still open over the menu, or they'd be
    /// there again on the next open. Oldest first: each takes along the ones opened from it.
    /// </summary>
    private void ClosePopups()
    {
        try
        {
            if (RootGrid.XamlRoot is not { } root)
                return;
            var open = VisualTreeHelper.GetOpenPopupsForXamlRoot(root);
            for (int i = open.Count - 1; i >= 0; i--)
            {
                if (open[i].Child is ToolTip tip)
                    tip.IsOpen = false; // (It keeps track of being open itself.)
                else
                    open[i].IsOpen = false;
            }
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Close pop-ups", ex); // The menu itself still has to hide.
        }
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _trimTimer;
    private int _trimPass;

    /// <summary>
    /// A few seconds after the menu closes, collect garbage. Each right-click menu, flyout or list
    /// page is a set of native XAML objects held by small .NET wrappers; the app allocates so
    /// little .NET memory that the collector rarely runs on its own, so those native objects pile
    /// up (about 0.5 MB per right-click menu). Collecting while hidden costs a few milliseconds
    /// nobody waits on. Two passes, a moment apart: the first lets the wrappers' finalizers release
    /// the native objects (on the finalizer thread; waiting for that here could deadlock with one
    /// that needs this thread), the second frees the wrappers.
    ///
    /// Then the working set is emptied: the pages go to Windows' standby list, so the hidden menu
    /// holds almost no RAM (Task Manager's "Memory" column), as the suspended system Start menu
    /// doesn't. They come back as soft faults on the next open: about 7 ms (15 → 22 ms measured);
    /// only if Windows needed that memory meanwhile are they read back from the page file. About
    /// half the pages aren't touched again until something uses them (most of the 50 MB).
    /// </summary>
    private void ScheduleTrim()
    {
        if (_trimTimer is null)
        {
            _trimTimer = DispatcherQueue.CreateTimer();
            _trimTimer.IsRepeating = false;
            _trimTimer.Tick += (_, _) =>
            {
                if (_shown)
                    return;
                GC.Collect();
                if (++_trimPass < 2)
                {
                    _trimTimer.Interval = TimeSpan.FromSeconds(2);
                    _trimTimer.Start();
                }
                else
                {
                    Win32.EmptyWorkingSet(Win32.CurrentProcess);
                }
            };
        }
        _trimPass = 0;
        _trimTimer.Stop();
        _trimTimer.Interval = TimeSpan.FromSeconds(3);
        _trimTimer.Start();
    }

    private void OnFirstFrameAfterShow(object? sender, object e)
    {
        CompositionTarget.Rendering -= OnFirstFrameAfterShow;
        _lastLatencyMs = Stopwatch.GetElapsedTime(_pendingShowTimestamp).TotalMilliseconds;
        UpdateStatus();
    }

    // Where the menu last opened, so a resize or settings change while open keeps it there.
    private DisplayArea? _display;
    private PointInt32 _openCursor;

    /// <summary>Which side the menu is fixed to on each axis; resizing moves the other side(s).</summary>
    private enum Anchor { Start, End, Center }

    private Anchor _anchorX, _anchorY;
    private bool _fullScreen;

    private RectInt32 ComputeBounds(PointInt32? anchor, bool keepDisplay = false)
    {
        var position = S.Position;
        PointInt32 cursor;
        if (keepDisplay && _display is not null)
        {
            cursor = _openCursor;
        }
        else
        {
            Win32.GetCursorPos(out cursor);
            _openCursor = cursor;
        }

        DisplayArea display;
        if (keepDisplay && _display is not null)
        {
            display = _display;
        }
        else if (anchor is { } point)
        {
            // Clicked a taskbar Start button: open on that taskbar's monitor.
            display = DisplayArea.GetFromPoint(point, DisplayAreaFallback.Primary);
        }
        else if (position.Monitor == MonitorChoice.Cursor || position.Placement == MenuPlacement.AtCursor)
        {
            display = DisplayArea.GetFromPoint(cursor, DisplayAreaFallback.Primary);
        }
        else if (position.Monitor == MonitorChoice.Primary)
        {
            display = DisplayArea.Primary;
        }
        else
        {
            nint foreground = Win32.GetForegroundWindow();
            display = foreground != 0 && foreground != _hwnd
                ? DisplayArea.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(foreground), DisplayAreaFallback.Primary)
                : DisplayArea.Primary;
        }

        _display = display;
        var work = display.WorkArea;
        double scale = ScaleFor(display);
        var insets = _frameInsets.TryGetValue((uint)Math.Round(scale * 96), out var found) ? found : default;

        (_taskbarEdge, var area) = TaskbarOn(display);

        // Launchpad fills the screen, all but the taskbar (an auto-hidden one leaves it all).
        _fullScreen = S.Layout.Style == MenuStyle.Launchpad;
        if (_fullScreen)
        {
            (_anchorX, _anchorY) = (Anchor.Center, Anchor.Center);
            return new RectInt32(work.X - insets.Left, work.Y - insets.Top,
                work.Width + insets.Left + insets.Right, work.Height + insets.Top + insets.Bottom);
        }
        work = area;
        var size = ScaledSize(display);
        int width = Math.Min(size.Width, work.Width);
        int height = Math.Min(size.Height, work.Height);
        int margin = (int)Math.Round(position.Margin * scale);

        var placement = position.Placement;
        if (placement == MenuPlacement.FollowTaskbar)
            placement = IsTaskbarLeftAligned() ? MenuPlacement.Left : MenuPlacement.Center;

        // The menu sits against the edge the taskbar is on. Left/Center/Right run along that
        // edge (top to bottom for a vertical taskbar).
        int x, y;
        Anchor along = placement switch
        {
            MenuPlacement.Left => Anchor.Start,
            MenuPlacement.Right => Anchor.End,
            _ => Anchor.Center,
        };
        if (placement == MenuPlacement.AtCursor)
            (_anchorX, _anchorY) = (Anchor.Center, Anchor.Center);
        else if (_taskbarEdge is Edge.Left or Edge.Right)
            (_anchorX, _anchorY) = (_taskbarEdge == Edge.Left ? Anchor.Start : Anchor.End, along);
        else
            (_anchorX, _anchorY) = (along, _taskbarEdge == Edge.Top ? Anchor.Start : Anchor.End);

        if (placement == MenuPlacement.AtCursor)
        {
            x = cursor.X - width / 2;
            y = cursor.Y - height / 2;
        }
        else if (_taskbarEdge is Edge.Left or Edge.Right)
        {
            x = _taskbarEdge == Edge.Left ? work.X + margin : work.X + work.Width - width - margin;
            y = placement switch
            {
                MenuPlacement.Left => work.Y + margin,
                MenuPlacement.Right => work.Y + work.Height - height - margin,
                _ => work.Y + (work.Height - height) / 2,
            };
        }
        else
        {
            x = placement switch
            {
                MenuPlacement.Left => work.X + margin,
                MenuPlacement.Right => work.X + work.Width - width - margin,
                _ => work.X + (work.Width - width) / 2,
            };
            y = _taskbarEdge == Edge.Top ? work.Y + margin : work.Y + work.Height - height - margin;
        }

        x = Math.Clamp(x, work.X, work.X + work.Width - width);
        y = Math.Clamp(y, work.Y, work.Y + work.Height - height);

        // Everything above is the visible menu. The window itself is larger by an invisible
        // resize border, which must not count toward the distance from the screen edges.
        return new RectInt32(x - insets.Left, y - insets.Top,
            width + insets.Left + insets.Right, height + insets.Top + insets.Bottom);
    }

    /// <summary>The invisible border around the visible frame, by DPI.</summary>
    private readonly Dictionary<uint, Win32.RECT> _frameInsets = [];

    /// <summary>Measures it at the window's current DPI. True if it wasn't known yet.</summary>
    private unsafe bool MeasureFrameInsets()
    {
        Win32.RECT window, visible;
        if (!Win32.GetWindowRect(_hwnd, &window) ||
            Win32.DwmGetWindowAttribute(_hwnd, Win32.DWMWA_EXTENDED_FRAME_BOUNDS, &visible, (uint)sizeof(Win32.RECT)) != 0)
            return false;
        var insets = new Win32.RECT
        {
            Left = Math.Max(0, visible.Left - window.Left),
            Top = Math.Max(0, visible.Top - window.Top),
            Right = Math.Max(0, window.Right - visible.Right),
            Bottom = Math.Max(0, window.Bottom - visible.Bottom),
        };
        uint dpi = Win32.GetDpiForWindow(_hwnd);
        bool isNew = !_frameInsets.TryGetValue(dpi, out var old) ||
            old.Left != insets.Left || old.Top != insets.Top || old.Right != insets.Right || old.Bottom != insets.Bottom;
        _frameInsets[dpi] = insets;
        return isNew;
    }

    /// <summary>
    /// Room in the work area of the menu's monitor, in XAML units: from the element's bottom up
    /// to the top of the screen, from its top down to the bottom, and the whole height.
    /// </summary>
    internal (double Above, double Below, double Full) ScreenRoom(FrameworkElement element)
    {
        double scale = RootGrid.XamlRoot?.RasterizationScale ?? 1;
        var display = _display ?? DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var work = display.WorkArea;
        double full = work.Height / scale;
        try
        {
            var origin = element.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
            double top = AppWindow.Position.Y / scale + origin.Y - work.Y / scale;
            double bottom = top + element.ActualHeight;
            return (Math.Clamp(bottom, 0, full), Math.Clamp(full - top, 0, full), full);
        }
        catch (ArgumentException)
        {
            return (full, full, full); // Not in the tree any more.
        }
    }

    /// <summary>Room on screen left of an element and right of it, in its own units.</summary>
    internal (double Left, double Right) ScreenRoomX(FrameworkElement element)
    {
        double scale = RootGrid.XamlRoot?.RasterizationScale ?? 1;
        var display = _display ?? DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var work = display.WorkArea;
        double full = work.Width / scale;
        try
        {
            var origin = element.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
            double left = AppWindow.Position.X / scale + origin.X - work.X / scale;
            return (Math.Clamp(left, 0, full), Math.Clamp(full - left - element.ActualWidth, 0, full));
        }
        catch (ArgumentException)
        {
            return (full, full);
        }
    }

    private SizeInt32 ScaledSize(DisplayArea display)
    {
        double scale = ScaleFor(display);
        var menuSize = _resizeSize ?? S.Layout.SizeFor(S.Layout.Style);
        // No bigger than this screen has room for (a size saved on a bigger screen, say).
        var work = TaskbarOn(display).Area;
        return new SizeInt32(
            Math.Min((int)Math.Round(menuSize.Width * scale), work.Width),
            Math.Min((int)Math.Round(menuSize.Height * scale), work.Height));
    }

    private static double ScaleFor(DisplayArea display)
    {
        nint monitor = Win32Interop.GetMonitorFromDisplayId(display.DisplayId);
        return Win32.GetDpiForMonitor(monitor, Win32.MDT_EFFECTIVE_DPI, out uint dpi, out _) == 0 ? dpi / 96.0 : 1.0;
    }

    private enum Edge { Bottom, Top, Left, Right }

    private Edge _taskbarEdge = Edge.Bottom;

    /// <summary>
    /// The edge of this display its taskbar is on, and the area that leaves for the menu. Asked of
    /// the taskbar's own window, as other programs' docked bars inset the work area too. An
    /// auto-hidden taskbar doesn't inset it, so that one's thickness comes off here: the menu would
    /// otherwise cover it, Start button and all, once it slides out.
    /// </summary>
    private static unsafe (Edge Edge, RectInt32 Area) TaskbarOn(DisplayArea display)
    {
        var outer = display.OuterBounds;
        var work = display.WorkArea;
        foreach (string name in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
        {
            nint bar = 0;
            while (true)
            {
                fixed (char* className = name)
                    bar = Win32.FindWindowExW(0, bar, className, null);
                if (bar == 0)
                    break;
                Win32.RECT rect;
                if (!Win32.GetWindowRect(bar, &rect) || EdgeOf(rect, outer) is not { } edge)
                    continue;
                int height = rect.Bottom - rect.Top, width = rect.Right - rect.Left;
                if (edge == Edge.Bottom && work.Y + work.Height == outer.Y + outer.Height)
                    work.Height -= height;
                else if (edge == Edge.Top && work.Y == outer.Y)
                    (work.Y, work.Height) = (work.Y + height, work.Height - height);
                else if (edge == Edge.Right && work.X + work.Width == outer.X + outer.Width)
                    work.Width -= width;
                else if (edge == Edge.Left && work.X == outer.X)
                    (work.X, work.Width) = (work.X + width, work.Width - width);
                return (edge, work);
            }
        }

        // No taskbar window here: guess from where the work area is inset.
        if (work.Y + work.Height < outer.Y + outer.Height)
            return (Edge.Bottom, work);
        if (work.Y > outer.Y)
            return (Edge.Top, work);
        if (work.X > outer.X)
            return (Edge.Left, work);
        return (work.X + work.Width < outer.X + outer.Width ? Edge.Right : Edge.Bottom, work);
    }

    /// <summary>The edge of a screen that a taskbar runs along; null if it's another screen's.</summary>
    private static Edge? EdgeOf(Win32.RECT bar, RectInt32 screen)
    {
        // Measured along the edge, and across it (from the screen's top or left).
        bool level = bar.Right - bar.Left > bar.Bottom - bar.Top;
        var (barFrom, barTo, near, far) = level ? (bar.Left, bar.Right, bar.Top, bar.Bottom) : (bar.Top, bar.Bottom, bar.Left, bar.Right);
        var (from, length, start, depth) = level ? (screen.X, screen.Width, screen.Y, screen.Height) : (screen.Y, screen.Height, screen.X, screen.Width);
        int along = Math.Min(barTo, from + length) - Math.Max(barFrom, from);
        int inside = Math.Min(far, start + depth) - Math.Max(near, start);
        if (along < length / 2 || inside <= 0)
            return null;
        bool atEnd = near + far > 2 * start + depth;

        // A hidden taskbar is moved off its screen, all but a sliver. With another screen beyond
        // that edge, most of it lies on that one, whose taskbar it isn't.
        if (inside < far - near && inside > (far - near) / 2)
        {
            int beyond = atEnd ? start + depth : start - 1, middle = from + length / 2;
            var point = level ? new PointInt32(middle, beyond) : new PointInt32(beyond, middle);
            if (DisplayArea.GetFromPoint(point, DisplayAreaFallback.None) is not null)
                return null;
        }
        return level ? (atEnd ? Edge.Bottom : Edge.Top) : (atEnd ? Edge.Right : Edge.Left);
    }

    private static bool IsTaskbarLeftAligned()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
        return key?.GetValue("TaskbarAl") is int value && value == 0;
    }

    // ---------------------------------------------------------------------------------------------
    // Closing when another program comes forward
    // ---------------------------------------------------------------------------------------------

    private static StartWindow? s_foregroundWatcher;

    /// <summary>
    /// Window activation alone misses a case: while a cascading submenu has focus, clicking
    /// another program doesn't always report the menu as deactivated again. The system's
    /// foreground-change event always fires.
    /// </summary>
    private unsafe void WatchForeground()
    {
        s_foregroundWatcher = this;
        Win32.SetWinEventHook(Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_FOREGROUND, 0,
            &OnForegroundEvent, 0, 0, Win32.WINEVENT_OUTOFCONTEXT);
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static void OnForegroundEvent(nint hook, uint eventType, nint hwnd, int objectId, int childId, uint thread, uint time)
    {
        try
        {
            // These arrive queued, so one from just before the menu opened can come after.
            // What counts is who has the foreground now.
            if (s_foregroundWatcher is { _shown: true } window && !IsOurs(Win32.GetForegroundWindow()))
                window.HideMenu();
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Foreground", ex); // Never unwind into native code.
        }
    }

    private static bool IsOurs(nint hwnd) =>
        hwnd != 0 && Win32.GetWindowThreadProcessId(hwnd, out uint pid) != 0 && pid == (uint)Environment.ProcessId;

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
            return;
        // A cascading submenu opens in a popup window of its own, and WinUI reports that as the
        // menu being deactivated. Only close once another program actually has the foreground.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsOurs(Win32.GetForegroundWindow()))
                HideMenu();
        });
    }

    // ---------------------------------------------------------------------------------------------
    // Keyboard
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Typing anywhere in the menu goes to the search box, as in the system Start menu; but not
    /// typing into a text box of its own, such as a tile group's or a folder's name.
    /// </summary>
    private void OnRootCharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        // Space is for what has the focus: it presses a button, and picks an item while selecting.
        if (_layout?.SearchBox is not { } box || char.IsControl(e.Character) || e.Character == ' ' ||
            FocusManager.GetFocusedElement(RootGrid.XamlRoot) is TextBox or PasswordBox or RichEditBox or AutoSuggestBox)
            return;
        box.Focus(FocusState.Keyboard);
        box.Text += e.Character;
        box.SelectionStart = box.Text.Length;
        e.Handled = true;
    }

    /// <summary>Ctrl+Z takes back what the undo bar offers; in a text box with text, it's the text's.</summary>
    private void OnRootPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Z || _context.Undo is null || !Windows11Layout.IsDown(VirtualKey.Control))
            return;
        if (FocusManager.GetFocusedElement(RootGrid.XamlRoot) is TextBox box && (box.Text.Length > 0 || box != _layout?.SearchBox))
            return;
        _context.RunUndo();
        e.Handled = true;
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape)
            return;
        // Something else used it: a right-click menu, flyout or pop-up that it closed (their keys
        // come through here as well), or a name box that it took out of editing.
        if (e.Handled && !ReferenceEquals(e.OriginalSource, _layout?.SearchBox))
            return;
        if (_context.Selection.IsActive)
        {
            _context.Selection.End(); // Escape leaves selecting first.
            e.Handled = true;
            return;
        }
        if (_layout?.SearchBox is { Text.Length: > 0 } box)
        {
            box.Text = string.Empty;
            box.Focus(FocusState.Keyboard);
        }
        else if (_layout?.HandleEscape() != true)
        {
            HideMenu();
        }
        e.Handled = true;
    }

    private void UpdateStatus()
    {
        if (_layout is null)
            return;
        // Errors always show; timing and counts only when diagnostics are on.
        if (!S.Layout.ShowDiagnostics)
        {
            _layout.SetStatus(_status ?? (_startButtonCount == 0 ? "Start button not found" : string.Empty));
            return;
        }

        var parts = new List<string>(4);
        if (_status is not null)
            parts.Add(_status);
        parts.Add($"{_catalog.Apps.Count} apps");
        if (_catalog.LastScanDuration > TimeSpan.Zero)
            parts.Add($"scan {_catalog.LastScanDuration.TotalMilliseconds:0} ms");
        if (_startButtonCount == 0)
            parts.Add("Start button not found");
        if (!double.IsNaN(_lastLatencyMs))
            parts.Add($"opened in {_lastLatencyMs:0.0} ms");
        _layout.SetStatus(string.Join(" · ", parts));
    }
}
