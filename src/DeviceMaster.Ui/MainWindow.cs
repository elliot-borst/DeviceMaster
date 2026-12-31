using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using DeviceMaster.Control;
using DeviceMaster.Core.Curves;
using DeviceMaster.Core.Lighting;
using DeviceMaster.Core.Conflicts;
using DeviceMaster.Core.Devices;
using DeviceMaster.Core.Discovery;
using DeviceMaster.Core.Platform;
using DeviceMaster.Core.Updating;
using DeviceMaster.Devices.CorsairLink;
using WinForms = System.Windows.Forms;

namespace DeviceMaster.Ui;

public sealed class MainWindow : Window
{
    /// <summary>Whole-number app version, derived from the assembly version major (csproj is the single source).</summary>
    public static string AppVersion { get; } =
        (Assembly.GetExecutingAssembly().GetName().Version?.Major ?? 0).ToString();

    public const string VersionDate = "2026-12-31";

    private readonly ControlSettings _controlSettings = ControlSettings.Load();
    private ControlLoop? _loop;
    private bool _uiReady;

    // ---------- diagnostics log (device-layer messages land here; readable post-mortem) ----------

    private static readonly object LogGate = new();
    private static readonly string LogPath = System.IO.Path.Combine(
        System.IO.Path.GetDirectoryName(ControlSettings.ConfigPath)!, "logs", "app.log");

    internal static void LogLine(string message)
    {
        try
        {
            lock (LogGate)
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(LogPath)!);
                if (System.IO.File.Exists(LogPath) && new System.IO.FileInfo(LogPath).Length > 2_000_000)
                {
                    System.IO.File.Move(LogPath, LogPath + ".old", overwrite: true);
                }

                System.IO.File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // diagnostics must never break the app
        }
    }

    // header / updater
    private Border _checkButton = null!;
    private TextBlock _checkLabel = null!;
    private UpdateInfo? _pendingUpdate;
    private bool _checkBusy;
    private bool _downloading;
    private int _downloadDots;

    // fan control card
    private readonly TextBlock _controlStatus = new() { FontSize = Theme.DetailSize, FontWeight = FontWeights.SemiBold, Foreground = Theme.Text, Margin = new Thickness(0, 14, 0, 10) };
    private readonly System.Windows.Controls.Primitives.UniformGrid _fanRows = new() { Columns = 2, Visibility = Visibility.Collapsed };
    private readonly StackPanel _fanWarnings = new();
    private readonly TextBlock _fanSummary = new() { FontSize = Theme.DetailSize, FontWeight = FontWeights.SemiBold, Foreground = Theme.Text, VerticalAlignment = VerticalAlignment.Center };
    private TextBlock _fanExpandLink = null!;
    private TextBlock _fanForgetLink = null!;
    private bool _fansExpanded;
    private Border _fanDot = null!;
    private TextBlock _fanBadge = null!;

    // hardware page — summary count up top, then pills auto-grouped by family, as many per row as fit
    private readonly StackPanel _hardwareRows = new();
    private readonly TextBlock _hwSummary = new() { FontSize = Theme.DetailSize, FontWeight = FontWeights.SemiBold, Foreground = Theme.Text, VerticalAlignment = VerticalAlignment.Center };
    private TextBlock _hwForgetLink = null!;
    private List<string> _lastHardwareKeys = [];
    private readonly TextBlock _conflictSummary = new() { FontSize = Theme.DetailSize, Foreground = Theme.Warn, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
    private Border _rescanButton = null!;

    // Button Art tab
    private readonly ButtonArtPage _buttonArtPage = new();

    // tray
    private WinForms.NotifyIcon? _trayIcon;
    private volatile bool _exitRequested;
    private bool _trayHintShown;

    // self-heal (#177): the in-app watchdog, the UI thread's last ping, and the update hand-off flag
    private ProgressWatchdog? _watchdog;
    private long _uiBeat = Environment.TickCount64;
    private volatile bool _updateInstalling;

    public MainWindow()
    {
        Title = $"DeviceMaster v{AppVersion}";
        Width = 1480;
        Height = 860;
        MinWidth = 1100;
        MinHeight = 640;
        WindowState = WindowState.Maximized; // full screen by default (owner preference)
        ApplyTheme(); // light, dark or following Windows, before anything is built (#267)
        Background = Theme.Bg;
        if (LoadAppIcon(256) is { } appIcon)
        {
            Icon = appIcon; // taskbar uses this instead of Windows' cached copy of the exe icon
        }

        // the app draws its own 34 px title bar (DESIGN.md); Windows keeps resizing, snapping and the caption drag
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = TitleBarHeight,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });

        // one font, with figures of equal width so changing numbers don't jitter (both inherit to every child)
        FontFamily = Theme.Font;
        FontSize = Theme.BodySize;
        Foreground = Theme.Text;
        System.Windows.Documents.Typography.SetNumeralAlignment(this, FontNumeralAlignment.Tabular);
        // Snap element positions and text baselines to whole device pixels so borders and glyph
        // edges don't blur across half-pixel boundaries (inherits to every child control).
        UseLayoutRounding = true;

        Grid.SetIsSharedSizeScope(_fanRows, true);
        Content = BuildLayout();
        if (Environment.GetEnvironmentVariable("DEVICEMASTER_PAGE") is { Length: > 0 } startPage
            && _pages.ContainsKey(startPage))
        {
            SelectPage(startPage); // development: screenshot a specific page directly
        }

        _uiReady = true;
        UpdateHeaderState();

        CreateTrayIcon();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            UpdateControlStatus();
            if (_downloading)
            {
                _checkLabel.Text = $"Updating to {_pendingUpdate?.Tag}" + new string('.', 1 + _downloadDots++ % 3);
            }

            UpdateHeaderState();
        };
        timer.Start();
        StartWatchdog();

        // Not tied to Loaded — with --minimized the window is never shown, but fan
        // control and the update check must still start.
        _ = Dispatcher.InvokeAsync(async () =>
        {
            ApplyControlState();
            StartAgentApi();
            StartFleetHub(); // only when this machine is configured as a failover hub (#68 step 4)
            await RefreshDevicesAsync();
            await CheckForUpdatesAsync(auto: true);

            // the app lives in the tray for days: keep checking, so a release lands without a restart
            var updateTimer = new DispatcherTimer { Interval = AutoUpdateInterval };
            updateTimer.Tick += async (_, _) => await CheckForUpdatesAsync(auto: true);
            updateTimer.Start();
        });

        SourceInitialized += (_, _) =>
        {
            ApplyWindowFrameColours();
            UpdateMaximizedLayout();
        };

        // follow Windows' light/dark app mode and high contrast while the app runs
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    // ---------- theme: light, dark or following Windows (#267) ----------

    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    /// <summary>Windows' "apps use light theme" setting; null when it can't be read.</summary>
    private static bool? WindowsAppsUseLight()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int value ? value != 0 : null;
        }
        catch
        {
            return null;
        }
    }

    private void ApplyTheme()
    {
        Theme.Apply(ThemeChoices.UseDark(_controlSettings.Theme, WindowsAppsUseLight()));
        ApplyWindowFrameColours();
        _fleetPage?.SetColorScheme(_controlSettings.Theme); // the embedded hub page matches (#267)
    }

    /// <summary>Windows changed its app mode, accent or high contrast: follow it (only matters while following Windows, or for high contrast).</summary>
    private void OnUserPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e) =>
        Dispatcher.BeginInvoke(ApplyTheme);

    /// <summary>Dark or light system parts (menus) and, on Windows 11, the window border in the line colour.</summary>
    private void ApplyWindowFrameColours()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var dark = Theme.IsDark ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
        var line = Theme.Line.Color;
        var border = line.R | (line.G << 8) | (line.B << 16); // COLORREF 0x00BBGGRR
        _ = DwmSetWindowAttribute(handle, 34, ref border, sizeof(int)); // DWMWA_BORDER_COLOR
        var round = 2;
        _ = DwmSetWindowAttribute(handle, 33, ref round, sizeof(int)); // DWMWA_WINDOW_CORNER_PREFERENCE: round
    }

    // ---------- layout: own title bar, the header with the tab menu, visibility-switched pages ----------

    private const double TitleBarHeight = 34;

    /// <summary>The menu's tabs in order; Ctrl+1 … Ctrl+7 pick them, Ctrl+8 (or Ctrl+,) opens Settings.</summary>
    private static readonly (string Key, string Label)[] Tabs =
    [
        ("fleet", "Fleet"), ("dashboard", "Dashboard"), ("cooling", "Cooling"), ("lighting", "Lighting"),
        ("turzx", "Turzx"), ("buttonart", "Button Art"), ("devices", "Devices"),
    ];

    private readonly Dictionary<string, UIElement> _pages = [];
    private FleetPage? _fleetPage;
    private readonly Dictionary<string, Border> _navButtons = [];
    private Border _settingsButton = null!;
    private string _activePage = "fleet"; // home: the whole fleet (#201)
    private Grid _root = null!;
    private TextBlock _maxGlyph = null!;
    private Border _hubDot = null!;
    private TextBlock _hubWord = null!;
    private StackPanel _updateState = null!;
    private TextBlock _updateWord = null!;

    private UIElement BuildLayout()
    {
        _root = new Grid { Background = Theme.Bg };
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TitleBarHeight) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.Children.Add(BuildTitleBar());
        var header = BuildHeader();
        Grid.SetRow(header, 1);
        _root.Children.Add(header);

        _fleetPage = new FleetPage(
            () => _controlSettings.HubUrl,
            url => { _controlSettings.HubUrl = url; TrySaveSettings(); },
            () => _loop?.Status,
            () => _controlSettings.SeenFanIds.Count,
            () => SelectPage("dashboard"),
            LocalFleetHubForPage);
        _fleetPage.SetColorScheme(_controlSettings.Theme);

        // ---- pages (visibility-switched so live updates keep flowing); none of them scrolls ----
        var host = new Grid();
        Grid.SetRow(host, 2);
        _pages["fleet"] = _fleetPage.Build(); // the hub's page, full-bleed: it brings its own padding
        _pages["dashboard"] = FitPage(BuildDashboardPage());
        _pages["cooling"] = FitPage(BuildCoolingPage());
        _pages["lighting"] = FitPage(BuildLightingPage());
        _pages["turzx"] = FitPage(BuildTurzxPage());
        _pages["buttonart"] = FitPage(_buttonArtPage.Build());
        _pages["devices"] = FitPage(BuildDevicesPage());
        _pages["settings"] = FitPage(BuildSettingsPage());
        foreach (var (key, page) in _pages)
        {
            page.Visibility = key == _activePage ? Visibility.Visible : Visibility.Collapsed;
            host.Children.Add(page);
        }

        _root.Children.Add(host);
        RefreshNavStyles();
        return _root;

        // 24 from the window's edges; a page too tall for the window is shrunk, never scrolled
        static UIElement FitPage(UIElement content) => new FitPanel { Margin = new Thickness(24, 18, 24, 24), Child = content };
    }

    /// <summary>The 34 px title bar: icon, name and version on the left; minimize, maximize and close (46 wide) on the right.</summary>
    private UIElement BuildTitleBar()
    {
        var bar = new DockPanel { LastChildFill = false, Background = Brushes.Transparent };
        var close = CaptionButton(Glyph.Close, "Close", Close, isClose: true);
        var max = CaptionButton(Glyph.Maximize, "Maximize", () =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
        _maxGlyph = (TextBlock)max.Child;
        var min = CaptionButton(Glyph.Minimize, "Minimize", () => WindowState = WindowState.Minimized);
        foreach (var button in new[] { close, max, min })
        {
            DockPanel.SetDock(button, Dock.Right);
            bar.Children.Add(button);
        }

        var left = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        if (LoadAppIcon(36) is { } frame)
        {
            var icon = new Image { Source = frame, Width = 18, Height = 18, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            left.Children.Add(icon);
        }

        left.Children.Add(new TextBlock { Text = $"DeviceMaster v{AppVersion}", FontSize = Theme.NoteSize, Foreground = Theme.Dim, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(left, Dock.Left);
        bar.Children.Add(left);
        StateChanged += (_, _) => UpdateMaximizedLayout();
        // the title bar (design guide): on the background colour with a 1 px line below
        return new Border { Background = Theme.Bg, BorderBrush = Theme.Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = bar };
    }

    private Border CaptionButton(string glyph, string tip, Action click, bool isClose = false)
    {
        var icon = Theme.Icon(glyph, 10, Theme.Text);
        var button = new Border { Width = 46, Height = TitleBarHeight - 1, Background = Brushes.Transparent, Child = icon, ToolTip = tip };
        WindowChrome.SetIsHitTestVisibleInChrome(button, true);
        button.MouseEnter += (_, _) =>
        {
            button.Background = isClose ? Theme.SolidRed : Theme.Hover;
            icon.Foreground = isClose ? Brushes.White : Theme.Text;
        };
        button.MouseLeave += (_, _) =>
        {
            button.Background = Brushes.Transparent;
            icon.Foreground = Theme.Text;
        };
        button.MouseLeftButtonUp += (_, _) => click();
        if (!isClose)
        {
            Theme.HoverPress(button, () => Brushes.Transparent, Theme.Hover, Theme.Pressed);
        }

        return button;
    }

    /// <summary>
    /// A maximized window with its own chrome reaches past the screen by the resize frame on every side: pad the content
    /// by that much so nothing is cut off. Also swaps the maximize and restore icons.
    /// </summary>
    private void UpdateMaximizedLayout()
    {
        var maximized = WindowState == WindowState.Maximized;
        _maxGlyph.Text = maximized ? Glyph.Restore : Glyph.Maximize;
        var inset = 0.0;
        if (maximized)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var frame = GetSystemMetricsForDpi(32, (uint)dpi.PixelsPerInchX) + GetSystemMetricsForDpi(92, (uint)dpi.PixelsPerInchX); // SM_CXSIZEFRAME + SM_CXPADDEDBORDER
            inset = frame / dpi.DpiScaleX;
        }

        _root.Margin = new Thickness(inset);
    }

    /// <summary>
    /// The header: the 38 px logo, the name with "Version N · date" under it, then the menu as tabs in one bar; on the far
    /// right the state bar (what the app is connected to, a dot and a word each), then Settings. The menu, the state and
    /// Settings are all bars 38 high with radius 12, the card colour and a 1 px line; a tab inside is 32 high, radius 9.
    /// </summary>
    private UIElement BuildHeader()
    {
        var grid = new Grid { Margin = new Thickness(24, 6, 24, 0) };
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }

        var brand = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(BuildLogoGlyph()); // the icon is its own rounded tile: no frame around it
        var brandText = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        brandText.Children.Add(new TextBlock { Text = "DeviceMaster", FontSize = Theme.AppNameSize, FontWeight = FontWeights.Bold, Foreground = Theme.Accent });
        brandText.Children.Add(new TextBlock { Text = $"Version {AppVersion} · {VersionDate}", FontSize = Theme.NoteSize, Foreground = Theme.Faint });
        brand.Children.Add(brandText);
        grid.Children.Add(brand);

        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < Tabs.Length; i++)
        {
            var (key, label) = Tabs[i];
            var button = NavButton(key, label, $"Ctrl+{i + 1}");
            _navButtons[key] = button;
            tabs.Children.Add(button);
        }

        var menu = HeaderBar(tabs, new Thickness(2));
        menu.Margin = new Thickness(32, 0, 0, 0);
        Grid.SetColumn(menu, 1);
        grid.Children.Add(menu);

        // an update that is installing: a note in the header, outside the state bar
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 0, 0, 0) };
        _updateState = Theme.StatusBadge("", Theme.Accent, out _, out _updateWord);
        _updateState.Margin = new Thickness(0, 0, 20, 0);
        _updateState.Visibility = Visibility.Collapsed;
        right.Children.Add(_updateState);

        // what the app is connected to, in one bar: a dot, its name and its state
        var state = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var hub = Theme.StatusBadge("Fleet hub", Theme.Faint, out _hubDot, out _hubWord);
        hub.Margin = new Thickness(0, 0, 20, 0);
        state.Children.Add(hub);
        state.Children.Add(Theme.StatusBadge("Fan control", Theme.Faint, out _fanDot, out _fanBadge));
        right.Children.Add(HeaderBar(state, new Thickness(14, 0, 16, 0)));
        Grid.SetColumn(right, 3);
        grid.Children.Add(right);

        _settingsButton = SettingsCapsule();
        Grid.SetColumn(_settingsButton, 4);
        grid.Children.Add(_settingsButton);

        PreviewKeyDown += OnShortcutKey;
        // a narrow window shrinks the header rather than cutting the menu off
        return new FitPanel { Horizontal = true, Child = grid };
    }

    private const double HeaderBarHeight = 38;

    /// <summary>A header bar: 38 high, radius 12, the card colour and a 1 px line.</summary>
    private static Border HeaderBar(UIElement child, Thickness padding) => new()
    {
        Height = HeaderBarHeight,
        Padding = padding,
        CornerRadius = new CornerRadius(12),
        Background = Theme.Card,
        BorderBrush = Theme.Line,
        BorderThickness = new Thickness(1),
        VerticalAlignment = VerticalAlignment.Center,
        Child = child,
    };

    private Border SettingsCapsule()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(Theme.Icon(Glyph.Settings, 14));
        row.Children.Add(new TextBlock { Text = "Settings", FontSize = Theme.DetailSize, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        var capsule = new Border
        {
            Height = HeaderBarHeight,
            Padding = new Thickness(14, 0, 16, 0),
            Margin = new Thickness(12, 0, 0, 0),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Ctrl+, or Ctrl+8",
            Child = row,
        };
        capsule.MouseLeftButtonUp += (_, _) => SelectPage("settings");
        Theme.Keyboard(capsule, () => SelectPage("settings"), 12);
        capsule.MouseEnter += (_, _) => { if (_activePage != "settings") capsule.Background = Theme.Hover; };
        capsule.MouseLeave += (_, _) => RefreshNavStyles();
        capsule.MouseLeftButtonDown += (_, _) => { if (_activePage != "settings") capsule.Background = Theme.Pressed; };
        return capsule;
    }

    /// <summary>Ctrl+1 … Ctrl+7 pick a tab; Ctrl+8 and Ctrl+, open Settings.</summary>
    private void OnShortcutKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.Control)
        {
            return;
        }

        var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
        var number = key is >= System.Windows.Input.Key.D1 and <= System.Windows.Input.Key.D9 ? key - System.Windows.Input.Key.D1 + 1
            : key is >= System.Windows.Input.Key.NumPad1 and <= System.Windows.Input.Key.NumPad9 ? key - System.Windows.Input.Key.NumPad1 + 1
            : 0;
        if (number >= 1 && number <= Tabs.Length)
        {
            SelectPage(Tabs[number - 1].Key);
            e.Handled = true;
        }
        else if (number == Tabs.Length + 1 || key == System.Windows.Input.Key.OemComma)
        {
            SelectPage("settings");
            e.Handled = true;
        }
    }

    private Border NavButton(string key, string label, string shortcut)
    {
        var button = new Border
        {
            Height = 32,
            Padding = new Thickness(16, 0, 16, 0),
            CornerRadius = new CornerRadius(9),
            Background = Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = shortcut,
            Child = new TextBlock { Text = label, FontSize = Theme.DetailSize, VerticalAlignment = VerticalAlignment.Center },
        };
        button.MouseLeftButtonUp += (_, _) => SelectPage(key);
        Theme.Keyboard(button, () => SelectPage(key), 9);
        button.MouseEnter += (_, _) => { if (key != _activePage) button.Background = Theme.Hover; };
        button.MouseLeave += (_, _) => { if (key != _activePage) button.Background = Brushes.Transparent; };
        button.MouseLeftButtonDown += (_, _) => { if (key != _activePage) button.Background = Theme.Pressed; };
        return button;
    }

    private void SelectPage(string key)
    {
        _activePage = key;
        foreach (var (pageKey, page) in _pages)
        {
            page.Visibility = pageKey == key ? Visibility.Visible : Visibility.Collapsed;
        }

        RefreshNavStyles();
    }

    /// <summary>The page on show has the gradient with dark semibold text; the others are secondary text.</summary>
    private void RefreshNavStyles()
    {
        foreach (var (key, button) in _navButtons)
        {
            var selected = key == _activePage;
            button.Background = selected ? Theme.Grad : Brushes.Transparent;
            var label = (TextBlock)button.Child;
            label.Foreground = selected ? Theme.Ink : Theme.Dim;
            label.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }

        var settings = _activePage == "settings";
        _settingsButton.Background = settings ? Theme.Grad : Theme.Card;
        _settingsButton.BorderBrush = settings ? Brushes.Transparent : Theme.Line;
        var row = (StackPanel)_settingsButton.Child;
        ((TextBlock)row.Children[0]).Foreground = settings ? Theme.Ink : Theme.Accent;
        ((TextBlock)row.Children[1]).Foreground = settings ? Theme.Ink : Theme.Text;
        ((TextBlock)row.Children[1]).FontWeight = settings ? FontWeights.SemiBold : FontWeights.Normal;
    }

    /// <summary>The header's connection state, refreshed every second: the fleet hub, and an update while one installs.</summary>
    private void UpdateHeaderState()
    {
        if (_fleetPage is null)
        {
            return;
        }

        var (word, colour) = _fleetPage.ConnectionState;
        _hubWord.Text = word;
        _hubDot.Background = colour;

        var updating = _downloading || (_checkBusy && _pendingUpdate is not null);
        _updateState.Visibility = updating ? Visibility.Visible : Visibility.Collapsed;
        if (updating)
        {
            _updateWord.Text = _checkLabel.Text;
        }
    }

    // ---------- pages ----------

    private TextBlock _dashStatus = null!;

    private TextBlock _tileFans = null!, _tileFansSub = null!;
    private TextBlock _tileDuty = null!, _tileDutySub = null!;

    // CPU and GPU sections — the same four figures each as the headless web dashboard
    private TextBlock _cpuName = null!, _gpuName = null!;
    private TextBlock _cpuTemp = null!, _cpuTempSub = null!, _cpuLoad = null!, _cpuLoadSub = null!;
    private TextBlock _cpuPower = null!, _cpuPowerSub = null!, _cpuRam = null!, _cpuRamSub = null!;
    private TextBlock _gpuTemp = null!, _gpuTempSub = null!, _gpuLoad = null!, _gpuLoadSub = null!;
    private TextBlock _gpuPower = null!, _gpuPowerSub = null!, _gpuVram = null!, _gpuVramSub = null!;
    private readonly StackPanel _dashWarnings = new();

    private readonly System.Windows.Controls.Primitives.UniformGrid _dashFanGrid = new() { Columns = 4, VerticalAlignment = VerticalAlignment.Top };

    private UIElement BuildDashboardPage()
    {
        // CPU | GPU on top, the fans below them taking the rest of the window
        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var processors = EqualColumns(2);
        var cpuCard = Theme.CardShell(Glyph.Cpu, "CPU", "", out var cpuBody, out var cpuHead);
        _cpuName = CardSubtitle(cpuHead);
        cpuBody.Children.Add(MiniStatRow(
            MiniStat("Temperature", out _cpuTemp, out _cpuTempSub), MiniStat("Load", out _cpuLoad, out _cpuLoadSub),
            MiniStat("Power", out _cpuPower, out _cpuPowerSub), MiniStat("RAM", out _cpuRam, out _cpuRamSub)));
        AddColumn(processors, cpuCard, 0);
        var gpuCard = Theme.CardShell(Glyph.Gpu, "GPU", "", out var gpuBody, out var gpuHead);
        _gpuName = CardSubtitle(gpuHead);
        gpuBody.Children.Add(MiniStatRow(
            MiniStat("Temperature", out _gpuTemp, out _gpuTempSub), MiniStat("Load", out _gpuLoad, out _gpuLoadSub),
            MiniStat("Power", out _gpuPower, out _gpuPowerSub), MiniStat("VRAM", out _gpuVram, out _gpuVramSub)));
        AddColumn(processors, gpuCard, 1);
        page.Children.Add(processors);

        // the fans: speed and how many report on the left, every fan with its live speed beside them
        var fanCard = Theme.CardShell(Glyph.Cooling, "Fans", "", out _, out var fanHead);
        _dashStatus = CardSubtitle(fanHead);
        fanCard.Margin = new Thickness(0, 18, 0, 0);
        var fanBody = new Grid();
        fanBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        fanBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var figures = new StackPanel();
        var duty = MiniStat("Speed", out _tileDuty, out _tileDutySub);
        duty.Margin = new Thickness(0, 0, 0, 10);
        figures.Children.Add(duty);
        var reporting = MiniStat("Reporting", out _tileFans, out _tileFansSub);
        reporting.Margin = new Thickness(0);
        figures.Children.Add(reporting);
        fanBody.Children.Add(figures);
        var list = new StackPanel { Margin = new Thickness(18, 0, 0, 0) };
        list.Children.Add(_dashFanGrid);
        list.Children.Add(_dashWarnings);
        Grid.SetColumn(list, 1);
        fanBody.Children.Add(list);
        Theme.Fill(fanCard, fanBody);
        Grid.SetRow(fanCard, 1);
        page.Children.Add(fanCard);
        return page;
    }

    /// <summary><paramref name="count"/> equal columns that share the width, 18 apart.</summary>
    private static Grid EqualColumns(int count) => Columns(Enumerable.Repeat(1.0, count).ToArray());

    /// <summary>Columns that share the width in these proportions, 18 apart.</summary>
    private static Grid Columns(params double[] stars)
    {
        var grid = new Grid();
        for (var i = 0; i < stars.Length; i++)
        {
            if (i > 0)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            }

            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(stars[i], GridUnitType.Star) });
        }

        return grid;
    }

    private static void AddColumn(Grid columns, UIElement card, int index)
    {
        Grid.SetColumn(card, index * 2);
        columns.Children.Add(card);
    }

    /// <summary>The subtitle line CardShell puts under the title (for live text such as the CPU name).</summary>
    private static TextBlock CardSubtitle(DockPanel head) => (TextBlock)((StackPanel)head.Children[1]).Children[1];

    private static System.Windows.Controls.Primitives.UniformGrid MiniStatRow(params Border[] stats)
    {
        var row = new System.Windows.Controls.Primitives.UniformGrid { Columns = stats.Length, Rows = 1, Margin = new Thickness(-5, 0, -5, 0) };
        foreach (var stat in stats)
        {
            row.Children.Add(stat);
        }

        return row;
    }

    /// <summary>A figure in a card: the label, the number large, a note under it; an inset tile.</summary>
    private static Border MiniStat(string label, out TextBlock value, out TextBlock sub)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = label, FontSize = Theme.DetailSize, Foreground = Theme.Dim });
        value = new TextBlock
        {
            Text = "—",
            FontFamily = Theme.DisplayFont,
            FontSize = 32,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Text,
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        stack.Children.Add(value);
        sub = new TextBlock { Text = "", FontSize = Theme.NoteSize, Foreground = Theme.Faint, TextTrimming = TextTrimming.CharacterEllipsis };
        stack.Children.Add(sub);
        return new Border
        {
            Margin = new Thickness(5, 0, 5, 0),
            Padding = new Thickness(16, 12, 16, 12),
            CornerRadius = new CornerRadius(12),
            Background = Theme.Inset,
            BorderBrush = Theme.Line,
            BorderThickness = new Thickness(1),
            Child = stack,
        };
    }

    /// <summary>Compact name → rpm pill for the dashboard fan grid.</summary>
    private static Border FanPill(string name, string value, Brush valueBrush)
    {
        var row = new DockPanel { LastChildFill = true };
        var val = new TextBlock
        {
            Text = value,
            Foreground = valueBrush,
            FontSize = Theme.DetailSize,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(val, Dock.Right);
        row.Children.Add(val);
        row.Children.Add(new TextBlock
        {
            Text = name,
            Foreground = Theme.Dim,
            FontSize = Theme.DetailSize,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return new Border
        {
            Margin = new Thickness(0, 0, 8, 8),
            Padding = new Thickness(14, 10, 14, 10),
            CornerRadius = new CornerRadius(10),
            Background = Theme.Inset,
            BorderBrush = Theme.Line,
            BorderThickness = new Thickness(1),
            Child = row,
        };
    }

    private FrameworkElement BuildCoolingPage()
    {
        // the fan control row on top; the curve and the temperature history side by side, filling the rest
        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        page.Children.Add(BuildFanCard());

        var charts = EqualColumns(2);
        charts.Margin = new Thickness(0, 18, 0, 0);
        AddColumn(charts, BuildCurveCard(), 0);
        AddColumn(charts, BuildHistoryCard(), 1);
        Grid.SetRow(charts, 1);
        page.Children.Add(charts);
        RefreshFanModeUi();
        return page;
    }

    private UIElement BuildLightingPage()
    {
        // the colour on the left, the switch and brightness on the right: the full width
        var page = Columns(3, 2);
        AddColumn(page, BuildRgbColourCard(), 0);
        AddColumn(page, BuildRgbControlCard(), 1);
        return page;
    }

    // ---------- Turzx 8.8" screen page ----------

    private static readonly (LcdMode Mode, string Label)[] TurzxModes = [(LcdMode.Off, "Off"), (LcdMode.Metrics, "On")];
    private DmSegmented _turzxModeBar = null!;
    private DmSegmented _turzxOrientationBar = null!;
    private readonly TextBlock _turzxStatus = new()
    {
        FontSize = Theme.DetailSize,
        Foreground = Theme.Dim,
        Margin = new Thickness(0, 12, 0, 0),
        TextWrapping = TextWrapping.Wrap,
    };
    private Border _turzxDot = null!;
    private TextBlock _turzxWord = null!;
    private DmSlider _turzxBrightnessSlider = null!;
    private TextBlock _turzxBrightnessLabel = null!;

    private UIElement BuildTurzxPage()
    {
        var page = Columns(3, 2);

        var card = Theme.CardShell(Glyph.Screen, "Turzx screen", "the 8.8\" ultrawide serial display", out var body, out _);
        _turzxModeBar = new DmSegmented(TurzxModes.Select(m => m.Label).ToList(), -1, partWidth: 72);
        _turzxModeBar.SelectionChanged += index =>
        {
            _controlSettings.TurzxScreen = TurzxModes[index].Mode;
            RebuildTurzxButtons();
            UpdateTurzxStatus(_loop?.Status);
            TrySaveSettings();
            _loop?.Apply(_controlSettings);
        };
        RebuildTurzxButtons();
        body.Children.Add(Theme.SettingRow("Screen", "On shows the CPU, FPS and GPU dashboard.", _turzxModeBar));

        _turzxOrientationBar = new DmSegmented(["Landscape", "Flipped"], _controlSettings.TurzxRotation == 180 ? 1 : 0, partWidth: 96);
        _turzxOrientationBar.SelectionChanged += index =>
        {
            _controlSettings.TurzxRotation = index == 1 ? 180 : 0;
            TrySaveSettings();
            _loop?.Apply(_controlSettings);
        };
        body.Children.Add(Theme.SettingRow("Orientation", "Flipped turns the picture upside down.", _turzxOrientationBar));

        var initialBrightness = Math.Clamp(_controlSettings.TurzxBrightness, 0, 100);
        _turzxBrightnessSlider = new DmSlider(0, 100, initialBrightness, 0);
        _turzxBrightnessLabel = SliderValue($"{initialBrightness}%");
        _turzxBrightnessSlider.ValueChanged += _ =>
        {
            _controlSettings.TurzxBrightness = (int)Math.Round(_turzxBrightnessSlider.Value);
            _turzxBrightnessLabel.Text = $"{_controlSettings.TurzxBrightness}%";
            TrySaveSettings();
            _loop?.Apply(_controlSettings);
        };
        body.Children.Add(SliderRow("Brightness", _turzxBrightnessSlider, _turzxBrightnessLabel));
        AddColumn(page, card, 0);

        var statusCard = Theme.CardShell(Glyph.Info, "Status", "what the screen is doing now", out var statusBody, out _);
        var badge = Theme.StatusBadge("", Theme.Faint, out _turzxDot, out _turzxWord);
        _turzxWord.FontSize = Theme.BodySize;
        _turzxWord.FontWeight = FontWeights.SemiBold;
        statusBody.Children.Add(badge);
        statusBody.Children.Add(_turzxStatus);
        UpdateTurzxStatus(_loop?.Status);
        AddColumn(page, statusCard, 1);
        return page;
    }

    private void RebuildTurzxButtons() =>
        _turzxModeBar.Select(Array.FindIndex(TurzxModes, m => m.Mode == _controlSettings.TurzxScreen));

    private void UpdateTurzxStatus(ControlStatus? status)
    {
        if (status?.TurzxInfo is { } info)
        {
            var connected = info.StartsWith("Connected", StringComparison.Ordinal);
            _turzxStatus.Text = info;
            _turzxWord.Text = connected ? "Connected" : "Not connected";
            _turzxDot.Background = connected ? Theme.Good : Theme.Warn;
        }
        else if (_controlSettings.TurzxScreen == LcdMode.Unmanaged)
        {
            _turzxStatus.Text = "DeviceMaster leaves the screen alone. Choose Off or On to take control of it.";
            _turzxWord.Text = "Not managed";
            _turzxDot.Background = Theme.Faint;
        }
        else
        {
            _turzxStatus.Text = "Looking for the Turzx screen…";
            _turzxWord.Text = "Searching";
            _turzxDot.Background = Theme.Faint;
        }
    }

    private UIElement BuildDevicesPage() => BuildHardwareCard();

    // ---------- Settings page (#267): what used to sit at the foot of the sidebar, and the theme ----------

    private DmSegmented _themeBar = null!;

    private UIElement BuildSettingsPage()
    {
        var page = EqualColumns(3);

        var general = Theme.CardShell(Glyph.Settings, "General", "how DeviceMaster starts and runs", out var generalBody, out _);
        generalBody.Children.Add(Theme.SettingRow("Start with Windows", null, Theme.Toggle(_controlSettings.StartWithWindows, on =>
        {
            _controlSettings.StartWithWindows = on;
            TrySaveSettings();
            ElevationBroker.SetStartWithWindows(on);
        })));
        generalBody.Children.Add(Theme.SettingRow("Start hidden", "When it starts with Windows, it stays in the tray.", Theme.Toggle(_controlSettings.StartHidden, on =>
        {
            _controlSettings.StartHidden = on;
            TrySaveSettings();
        })));
        AddColumn(page, general, 0);

        var appearance = Theme.CardShell(Glyph.Personalize, "Appearance", "light, dark or the same as Windows", out var appearanceBody, out _);
        _themeBar = new DmSegmented(["Follow Windows", "Light", "Dark"], (int)_controlSettings.Theme, partWidth: 0);
        _themeBar.SelectionChanged += index =>
        {
            _controlSettings.Theme = (ThemeChoice)index;
            TrySaveSettings();
            ApplyTheme();
        };
        appearanceBody.Children.Add(Theme.SettingRow("Theme", "Follow Windows switches with Windows' own light or dark mode.", _themeBar, below: true));
        AddColumn(page, appearance, 1);

        var updates = Theme.CardShell(Glyph.Sync, "Updates", "new releases install by themselves", out var updatesBody, out _);
        updatesBody.Children.Add(new TextBlock { Text = $"Version {AppVersion}", FontFamily = Theme.DisplayFont, FontSize = Theme.PageTitleSize, FontWeight = FontWeights.SemiBold, Foreground = Theme.Text });
        updatesBody.Children.Add(new TextBlock { Text = $"Released {VersionDate}", FontSize = Theme.DetailSize, Foreground = Theme.Dim, Margin = new Thickness(0, 2, 0, 0) });
        updatesBody.Children.Add(new TextBlock
        {
            Text = "DeviceMaster looks for a new release every 15 minutes and installs it when the PC isn't busy with a game.",
            FontSize = Theme.NoteSize,
            Foreground = Theme.Faint,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 16),
        });
        _checkButton = Theme.Btn(CheckForUpdatesText, primary: true, () => _ = CheckForUpdatesAsync(auto: false), Glyph.Sync);
        _checkButton.HorizontalAlignment = HorizontalAlignment.Left;
        _checkLabel = Theme.ButtonLabel(_checkButton);
        updatesBody.Children.Add(_checkButton);

        // DeviceMaster's own settings come after General, Appearance and Updates (design guide): under Updates, so
        // three columns keep the width the theme bar needs on a narrow window
        var lighting = Theme.CardShell(Glyph.Lighting, "Lights and screens", "every LED and screen at once", out var lightingBody, out _);
        // movie mode: every LED and screen dark with one flick, restored on the way back
        lightingBody.Children.Add(Theme.SettingRow("Blackout", "Every LED and screen dark. Switch it off to bring them back.",
            Theme.Toggle(_controlSettings.BlackoutActive, SetBlackout)));
        var third = new Grid();
        third.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        third.RowDefinitions.Add(new RowDefinition { Height = new GridLength(18) });
        third.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        third.Children.Add(updates);
        Grid.SetRow(lighting, 2);
        third.Children.Add(lighting);
        AddColumn(page, third, 2);
        return page;
    }

    private const string CheckForUpdatesText = "Check for updates";

    private const double LogoSize = 38;

    private UIElement BuildLogoGlyph()
    {
        if (LoadAppIcon((int)Math.Ceiling(LogoSize * 2)) is { } frame) // 2x so it stays sharp on high-DPI screens
        {
            var image = new Image { Source = frame, Width = LogoSize, Height = LogoSize, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            return image;
        }

        return Theme.Icon(Glyph.Devices, 30);
    }

    /// <summary>
    /// The smallest frame of the embedded DeviceMaster.ico that is at least <paramref name="minPixels"/>
    /// wide (else the largest). Read from the app's own resources, not the shell — Windows' icon
    /// cache keeps showing an old icon after an in-place update.
    /// </summary>
    internal static BitmapFrame? LoadAppIcon(int minPixels)
    {
        try
        {
            var decoder = new IconBitmapDecoder(new Uri("pack://application:,,,/DeviceMaster.ico"),
                BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var frames = decoder.Frames.OrderBy(f => f.PixelWidth).ToList();
            return frames.FirstOrDefault(f => f.PixelWidth >= minPixels) ?? frames.LastOrDefault();
        }
        catch
        {
            return null; // fall back to the glyph / shell icon
        }
    }

    // the curve source and the curve editor — the web dashboard's Cooling page mirrors these. There is
    // no fixed mode (#116): a constant speed is a curve with both points at the same duty
    private TextBlock _fanSubtitle = null!;
    private DmSegmented _sourceBar = null!;
    private readonly TextBlock _curveReadout = new() { FontSize = Theme.DetailSize, FontWeight = FontWeights.SemiBold, Foreground = Theme.Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly CurveEditor _curveEditor = new();
    private TextBlock _curveSubtitle = null!;

    private static readonly (CurveSource Source, string Label)[] CurveSources =
        [(CurveSource.Cpu, "CPU"), (CurveSource.Gpu, "GPU"), (CurveSource.Hottest, "CPU/GPU")];

    /// <summary>"Cpu" → "CPU" etc. for display (status carries the enum name).</summary>
    private static string SourceLabel(string sourceName) =>
        CurveSources.FirstOrDefault(s => s.Source.ToString() == sourceName).Label ?? sourceName;

    private void RefreshFanModeUi()
    {
        _sourceBar.Select(Array.FindIndex(CurveSources, s => s.Source == _controlSettings.Source));

        var sourceLabel = CurveSources.FirstOrDefault(s => s.Source == _controlSettings.Source).Label ?? "CPU/GPU";
        _fanSubtitle.Text = $"Curve on {sourceLabel} · every fan in the system";
        _curveSubtitle.Text = (_controlSettings.Source == CurveSource.Hottest ? "Hotter of CPU and GPU" : sourceLabel)
            + " temperature → fan speed · drag a point to change it";
        _curveEditor.SetCurve(_controlSettings.CurvePoints);
    }

    private Border BuildCurveCard()
    {
        var card = Theme.CardShell(Glyph.Curve, "Fan curve", "", out _, out var head);
        _curveSubtitle = CardSubtitle(head);
        var reset = Theme.Btn("Reset", primary: false, () =>
        {
            _controlSettings.SetCurve(CurveRules.Default);
            RefreshFanModeUi();
            OnControlSettingChanged();
        }, Glyph.Undo, compact: true);
        DockPanel.SetDock(reset, Dock.Right);
        head.Children.Add(reset);

        _curveEditor.CurveEdited += points =>
        {
            if (_controlSettings.SetCurve(points))
            {
                OnControlSettingChanged();
            }
        };
        Theme.Fill(card, _curveEditor);
        return card;
    }

    // temperature history card (#113): ~10 minutes of CPU/GPU readings from the 1 Hz status refresh
    private readonly TemperatureHistory _tempHistory = TemperatureHistory.OneHour();
    private readonly TemperatureChart _tempChart = new();
    private DmSegmented _historyRangeBar = null!;
    private static readonly (TimeSpan Window, string Label)[] HistoryRanges =
        [(TimeSpan.FromMinutes(1), "1m"), (TimeSpan.FromMinutes(5), "5m"), (TimeSpan.FromMinutes(10), "10m"),
         (TimeSpan.FromMinutes(15), "15m"), (TimeSpan.FromMinutes(30), "30m"), (TimeSpan.FromHours(1), "1h")];
    private TimeSpan _historyWindow = TimeSpan.FromMinutes(10);

    private Border BuildHistoryCard()
    {
        var card = Theme.CardShell(Glyph.History, "Temperature history", "", out _, out var head);
        // the legend, with the current readings, is the line under the title
        var titles = (StackPanel)head.Children[1];
        _tempChart.Legend.Margin = new Thickness(0, 2, 0, 0);
        titles.Children.Add(_tempChart.Legend);

        _historyRangeBar = new DmSegmented(HistoryRanges.Select(r => r.Label).ToList(),
            Array.FindIndex(HistoryRanges, r => r.Window == _historyWindow), partWidth: 34, compact: true);
        _historyRangeBar.SelectionChanged += i =>
        {
            _historyWindow = HistoryRanges[i].Window;
            RedrawTemperatureHistory();
        };
        DockPanel.SetDock(_historyRangeBar, Dock.Right);
        head.Children.Add(_historyRangeBar);
        _tempChart.IsVisibleChanged += (_, _) => RedrawTemperatureHistory();
        Theme.Fill(card, _tempChart);
        return card;
    }

    private void RedrawTemperatureHistory()
    {
        if (_tempChart.IsVisible)
        {
            _tempChart.Show(_tempHistory, DateTimeOffset.Now, _historyWindow);
        }
    }

    private Border BuildFanCard()
    {
        // one row (#113): title, Follows + live readout, CPU/GPU, fans reporting + links; wraps on a narrow window.
        // The running/failsafe state is in the header.
        var card = Theme.CardShell(Glyph.Cooling, "Fan control", "", out var body, out var head);
        _fanSubtitle = CardSubtitle(head);
        head.Margin = new Thickness(0);
        head.LastChildFill = true;

        var controls = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(32, 0, 0, 0) };
        var itemMargin = new Thickness(0, 4, 32, 4);

        var sourceRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = itemMargin, VerticalAlignment = VerticalAlignment.Center };
        sourceRow.Children.Add(Theme.SmallLabel("Follows"));
        _sourceBar = new DmSegmented(CurveSources.Select(s => s.Label).ToList(),
            Array.FindIndex(CurveSources, s => s.Source == _controlSettings.Source), partWidth: 64, compact: true);
        _sourceBar.SelectionChanged += i =>
        {
            if (_controlSettings.SetSource(CurveSources[i].Source))
            {
                RefreshFanModeUi();
                OnControlSettingChanged();
            }
        };
        sourceRow.Children.Add(_sourceBar);
        sourceRow.Children.Add(_curveReadout);
        controls.Children.Add(sourceRow);

        _controlStatus.Margin = itemMargin;
        _controlStatus.VerticalAlignment = VerticalAlignment.Center;
        controls.Children.Add(_controlStatus);

        // rolled-up by default: one "N/N fans" line; details expand below the row on demand
        var summaryRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = itemMargin, VerticalAlignment = VerticalAlignment.Center };
        summaryRow.Children.Add(_fanSummary);
        _fanForgetLink = LinkText("Forget missing", () =>
        {
            var status = _loop?.Status;
            var present = (status?.Devices ?? [])
                .Select(f => f.Id ?? f.Name).ToHashSet();
            _controlSettings.SeenFanIds.RemoveAll(id => !present.Contains(id));
            TrySaveSettings();
        });
        _fanForgetLink.Visibility = Visibility.Collapsed;
        summaryRow.Children.Add(_fanForgetLink);
        _fanExpandLink = LinkText("Show details", () =>
        {
            _fansExpanded = !_fansExpanded;
            _fanRows.Visibility = _fansExpanded ? Visibility.Visible : Visibility.Collapsed;
            _fanExpandLink.Text = _fansExpanded ? "Hide details" : "Show details";
        });
        summaryRow.Children.Add(_fanExpandLink);
        controls.Children.Add(summaryRow);
        head.Children.Add(controls); // fills the space beside the title

        _fanRows.Margin = new Thickness(0, 14, -8, 0);
        body.Children.Add(_fanRows);
        body.Children.Add(_fanWarnings); // warnings stay visible even when collapsed
        return card;
    }

    private static TextBlock LinkText(string text, Action onClick)
    {
        var block = Theme.Link(text, onClick);
        block.Margin = new Thickness(16, 0, 0, 0);
        return block;
    }

    /// <summary>Label column width shared by stacked slider rows, so their bars line up end to end.</summary>
    private const double SliderLabelWidth = 84;

    private static TextBlock SliderValue(string text) => new()
    {
        Text = text,
        FontSize = Theme.DetailSize,
        Foreground = Theme.Text,
        FontWeight = FontWeights.SemiBold,
        VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Right,
        Margin = new Thickness(14, 0, 0, 0),
        MinWidth = 58,
    };

    /// <summary>A slider row: the label, the slider taking the width, the value on the right.</summary>
    private static Border SliderRow(string label, DmSlider slider, TextBlock value)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SliderLabelWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var caption = new TextBlock { Text = label, FontSize = Theme.BodySize, Foreground = Theme.Text, VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(caption);
        Grid.SetColumn(slider, 1);
        grid.Children.Add(slider);
        Grid.SetColumn(value, 2);
        grid.Children.Add(value);
        var row = Theme.InsetRow(grid);
        row.MinHeight = 52;
        return row;
    }

    /// <summary>A 0–100 brightness slider row with a live "%" value.</summary>
    private static Border BrightnessRow(int initial, Action<int> onChange, Action<Action<int>>? exposeSetter = null)
    {
        var value = Math.Clamp(initial, 0, 100);
        var slider = new DmSlider(0, 100, value, 0);
        var label = SliderValue($"{value}%");
        slider.ValueChanged += _ =>
        {
            var v = (int)Math.Round(slider.Value);
            label.Text = $"{v}%";
            onChange(v);
        };
        exposeSetter?.Invoke(v => { slider.Value = v; label.Text = $"{Math.Clamp(v, 0, 100)}%"; });
        return SliderRow("Brightness", slider, label);
    }

    private void TrySaveSettings()
    {
        try
        {
            _controlSettings.Save();
        }
        catch
        {
            // non-fatal — settings just won't persist
        }
    }

    // lighting cards
    private readonly WrapPanel _swatchPanel = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
    private readonly TextBlock _rgbStatus = new() { FontSize = Theme.DetailSize, Foreground = Theme.Dim, Margin = new Thickness(2, 6, 0, 0), TextWrapping = TextWrapping.Wrap };

    // fully saturated primaries — pastel tones look washed out on LEDs
    // the one shared colour list (Core ColorPalette): the same colours on every DeviceMaster surface
    private static readonly IReadOnlyList<DeviceMaster.Core.Lighting.NamedColor> SwatchColors =
        DeviceMaster.Core.Lighting.ColorPalette.All;

    /// <summary>
    /// One lighting swatch, in the real LED colour. Selected = a tick in contrasting ink plus a ring in the text colour
    /// with a gap, so it shows on every colour. Same footprint either way, so the row doesn't shift when the selection moves.
    /// </summary>
    private static Border Swatch(Brush fill, bool selected, Brush ink, string? idleGlyph, string tooltip, Action onPick)
    {
        var tile = new Border
        {
            Width = 40,
            Height = 40,
            CornerRadius = new CornerRadius(10),
            Background = fill,
            BorderBrush = selected ? Brushes.Transparent : Theme.Line2,
            BorderThickness = new Thickness(1),
            Child = selected
                ? Theme.Icon(Glyph.Check, 18, ink)
                : idleGlyph is null ? null : Theme.Icon(idleGlyph, 16, Theme.Dim),
        };
        var ring = new Border
        {
            Width = 50,
            Height = 50,
            CornerRadius = new CornerRadius(13),
            BorderBrush = selected ? Theme.Text : Brushes.Transparent,
            BorderThickness = new Thickness(2),
            Padding = new Thickness(3),
            Margin = new Thickness(0, 0, 8, 8),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = tooltip,
            Child = tile,
        };
        ring.MouseLeftButtonUp += (_, _) => onPick();
        Theme.Keyboard(ring, onPick, 13);
        return ring;
    }

    private Border BuildRgbColourCard()
    {
        var card = Theme.CardShell(Glyph.Lighting, "Colour", "a static colour or an effect across every LED", out var body, out _);

        // a dropdown, not a pick-one bar: the effect list keeps growing (#214)
        _effectDrop = new DmDropdown(Enum.GetValues<RgbEffect>().Select(RainbowEffect.DisplayName), (int)_controlSettings.RgbEffect, 180);
        _effectDrop.SelectionChanged += i =>
        {
            _controlSettings.RgbEffect = (RgbEffect)i;
            if (i != 0)
            {
                _controlSettings.RgbOff = false; // "lights out" and an effect are opposites
            }

            RefreshRgbEffectUi();
            RebuildSwatches();
            OnControlSettingChanged();
        };
        body.Children.Add(Theme.SettingRow("Effect", null, _effectDrop));

        RebuildSwatches();
        body.Children.Add(_swatchPanel);

        // effect speed 1–5, shown only while a moving effect is picked
        _rgbSpeedSlider = new DmSlider(RainbowEffect.MinSpeed, RainbowEffect.MaxSpeed, _controlSettings.RgbSpeed, 0, step: 1);
        var speedLabel = SliderValue("");
        void ShowSpeed() => speedLabel.Text = SpeedName(_controlSettings.RgbSpeed);
        ShowSpeed();
        _rgbSpeedSlider.ValueChanged += _ =>
        {
            _controlSettings.RgbSpeed = (int)Math.Round(_rgbSpeedSlider.Value);
            ShowSpeed();
            OnControlSettingChanged();
        };
        _rgbSpeedRow = SliderRow("Speed", _rgbSpeedSlider, speedLabel);
        body.Children.Add(_rgbSpeedRow);
        RefreshRgbEffectUi();
        return card;
    }

    private Border BuildRgbControlCard()
    {
        var card = Theme.CardShell(Glyph.Power, "Lighting control", "every LED in the system", out var body, out _);
        var toggle = Theme.Toggle(_controlSettings.RgbEnabled, on =>
        {
            _controlSettings.RgbEnabled = on;
            OnControlSettingChanged();
        });
        body.Children.Add(Theme.SettingRow("Control the lighting", "Off: every device keeps its own colours.", toggle));

        body.Children.Add(BrightnessRow(_controlSettings.RgbBrightness, v =>
        {
            _controlSettings.RgbBrightness = v;
            OnControlSettingChanged(); // saves + re-applies the (now dimmed) color to every LED
        }, set => _setRgbBrightness = set));
        body.Children.Add(_rgbStatus);
        UpdateRgbStatusText();
        return card;
    }

    private DmDropdown _effectDrop = null!;
    private DmSlider _rgbSpeedSlider = null!;
    private Border _rgbSpeedRow = null!;

    private static string SpeedName(int speed) => Math.Clamp(speed, 1, 5) switch
    {
        1 => "Slowest",
        2 => "Slow",
        3 => "Medium",
        4 => "Fast",
        _ => "Fastest",
    };

    /// <summary>Static shows the colour swatches; a moving effect dims them and shows the speed (the web page does the same).</summary>
    private void RefreshRgbEffectUi()
    {
        var rainbow = _controlSettings.RgbEffect != RgbEffect.Static; // any moving effect
        _effectDrop.Select((int)_controlSettings.RgbEffect);
        _rgbSpeedRow.Visibility = rainbow ? Visibility.Visible : Visibility.Collapsed;
        _swatchPanel.Opacity = rainbow ? 0.45 : 1.0;
    }

    private void RebuildSwatches()
    {
        _swatchPanel.Children.Clear();

        // "lights out" tile — actively paints every LED black (≠ the toggle, which stops
        // writing and lets devices fall back to their own effects)
        _swatchPanel.Children.Add(Swatch(
            new SolidColorBrush(Color.FromRgb(10, 10, 14)), _controlSettings.RgbOff, Brushes.White, Glyph.Blocked,
            "Lights out — every LED off", () =>
            {
                _controlSettings.RgbOff = true;
                _controlSettings.RgbEffect = RgbEffect.Static;
                RefreshRgbEffectUi();
                RebuildSwatches();
                OnControlSettingChanged();
            }));

        foreach (var c in SwatchColors)
        {
            var selected = !_controlSettings.RgbOff && _controlSettings.RgbEffect == RgbEffect.Static
                && _controlSettings.RgbR == c.R && _controlSettings.RgbG == c.G && _controlSettings.RgbB == c.B;
            _swatchPanel.Children.Add(Swatch(
                new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B)), selected, c.DarkInk ? Brushes.Black : Brushes.White, null,
                c.Name, () =>
                {
                    _controlSettings.RgbOff = false;
                    _controlSettings.RgbEffect = RgbEffect.Static; // picking a colour means a static colour
                    RefreshRgbEffectUi();
                    _controlSettings.RgbR = c.R;
                    _controlSettings.RgbG = c.G;
                    _controlSettings.RgbB = c.B;
                    RebuildSwatches();
                    OnControlSettingChanged();
                }));
        }
    }

    private void UpdateRgbStatusText()
    {
        if (!_controlSettings.RgbEnabled)
        {
            _rgbStatus.Text = "Lighting control off — devices keep their own colors.";
        }
        else if (_controlSettings.Mode == ControlMode.Off)
        {
            _rgbStatus.Text = "Waiting for fan control to start before applying lighting.";
        }
        else if (_controlSettings.RgbOff)
        {
            _rgbStatus.Text = "Lights out — every LED on Corsair, Lian Li, motherboard ARGB, RAM and GPU is dark.";
        }
        else if (_controlSettings.RgbEffect == RgbEffect.Rainbow)
        {
            _rgbStatus.Text = $"Rainbow ({SpeedName(_controlSettings.RgbSpeed).ToLowerInvariant()}) on Corsair, Lian Li, motherboard ARGB, RAM and GPU LEDs.";
        }
        else if (_controlSettings.RgbEffect == RgbEffect.Gta6)
        {
            _rgbStatus.Text = $"GTA 6 ({SpeedName(_controlSettings.RgbSpeed).ToLowerInvariant()}): the GTA VI logo's stripes, orange to blue, on Corsair, "
                + "Lian Li, motherboard ARGB, RAM and GPU LEDs.";
        }
        else if (_controlSettings.RgbEffect == RgbEffect.Christmas)
        {
            _rgbStatus.Text = $"Christmas ({SpeedName(_controlSettings.RgbSpeed).ToLowerInvariant()}): red, green, blue and orange bulbs that twinkle (one colour per Corsair fan, switching in step), "
                + "on Corsair, Lian Li, motherboard ARGB, RAM and GPU LEDs.";
        }
        else
        {
            _rgbStatus.Text = $"Static color #{_controlSettings.RgbR:X2}{_controlSettings.RgbG:X2}{_controlSettings.RgbB:X2} "
                + "on Corsair, Lian Li, motherboard ARGB, RAM and GPU LEDs.";
        }
    }

    private Border BuildHardwareCard()
    {
        var card = Theme.CardShell(Glyph.Devices, "Detected hardware", "every device with its unique id", out var body, out var head);
        _rescanButton = Theme.Btn("Rescan", primary: false, () => _ = RefreshDevicesAsync(), Glyph.Refresh, compact: true);
        DockPanel.SetDock(_rescanButton, Dock.Right);
        head.Children.Add(_rescanButton);

        var summaryRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        _hwForgetLink = LinkText("Forget missing", () =>
        {
            _controlSettings.SeenDeviceIds.RemoveAll(id => !_lastHardwareKeys.Contains(id));
            TrySaveSettings();
            _ = RefreshDevicesAsync();
        });
        _hwForgetLink.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_hwForgetLink, Dock.Right);
        summaryRow.Children.Add(_hwForgetLink);
        summaryRow.Children.Add(_hwSummary);
        body.Children.Add(summaryRow);

        body.Children.Add(_hardwareRows);
        body.Children.Add(_conflictSummary);
        return card;
    }

    /// <summary>Compact chip for the hardware inventory.</summary>
    private static Border HardwarePill(string name, string? id, string tag)
    {
        var stack = new StackPanel();
        var top = new DockPanel { LastChildFill = true };
        var badge = new TextBlock
        {
            Text = tag,
            Foreground = Theme.Dim,
            FontSize = Theme.NoteSize,
            Margin = new Thickness(8, 0, 0, 0),
        };
        DockPanel.SetDock(badge, Dock.Right);
        top.Children.Add(badge);
        top.Children.Add(new TextBlock
        {
            Text = name,
            Foreground = Theme.Text,
            FontSize = Theme.DetailSize,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        stack.Children.Add(top);
        stack.Children.Add(new TextBlock
        {
            Text = id ?? "?",
            Foreground = Theme.Faint,
            FontFamily = Theme.Mono,
            FontSize = Theme.NoteSize,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0),
        });

        return new Border
        {
            Margin = new Thickness(0, 0, 8, 8),
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(10),
            Background = Theme.Inset,
            BorderBrush = Theme.Line,
            BorderThickness = new Thickness(1),
            Child = stack,
        };
    }

    /// <summary>A softly pulsing placeholder row shown while a scan/startup is in flight.</summary>
    private static TextBlock LoadingRow(string text)
    {
        var block = new TextBlock
        {
            Text = text,
            Foreground = Theme.Dim,
            FontSize = Theme.DetailSize,
            Margin = new Thickness(2, 6, 0, 6),
        };
        if (SystemParameters.ClientAreaAnimation) block.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1.0, 0.3, TimeSpan.FromMilliseconds(700))
        {
            AutoReverse = true,
            RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
        });
        return block;
    }

    // Rows are 3-column grids; the id and value columns share size groups (scoped per card
    // panel) so every row's full device id lines up in one central column.
    private static Border DeviceRow(string name, string? id, string value, Brush valueBrush)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "DeviceId" });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "DeviceValue" });

        row.Children.Add(new TextBlock { Text = name, Foreground = Theme.Text, FontSize = Theme.DetailSize, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

        if (id is { Length: > 0 })
        {
            var idBlock = new TextBlock
            {
                Text = id,
                Foreground = Theme.Faint,
                FontFamily = Theme.Mono,
                FontSize = Theme.NoteSize,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 1, 14, 0),
            };
            Grid.SetColumn(idBlock, 1);
            row.Children.Add(idBlock);
        }

        var right = new TextBlock
        {
            Text = value,
            Foreground = valueBrush,
            FontSize = Theme.DetailSize,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        Grid.SetColumn(right, 2);
        row.Children.Add(right);
        var inset = Theme.InsetRow(row);
        inset.Margin = new Thickness(0, 0, 8, 8); // two per line
        return inset;
    }

    // ---------- system tray ----------

    private void CreateTrayIcon()
    {
        _trayIcon = new WinForms.NotifyIcon { Text = "DeviceMaster", Visible = true };
        try
        {
            _trayIcon.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        }
        catch
        {
            // no icon in odd hosting scenarios — the tray entry still works
        }

        // single left-click opens the window; right-click keeps the context menu
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                ShowFromTray();
            }
        };
        // the tray menu (design guide): drawn like the app's other menus, at 14; "Open DeviceMaster", Settings, then Exit,
        // with a line between the groups
        var menu = new WinForms.ContextMenuStrip { Renderer = new TrayMenuRenderer(), Padding = new WinForms.Padding(4), ShowImageMargin = false };
        menu.Items.Add("Open DeviceMaster", null, (_, _) => ShowFromTray());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Settings", null, (_, _) => { ShowFromTray(); SelectPage("settings"); });
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitApplication());
        menu.Opening += (_, _) => TrayMenuRenderer.Style(menu);
        _trayIcon.ContextMenuStrip = menu;
    }

    internal void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Maximized;
        Activate();
    }

    /// <summary>The window close button hides to the tray — fan control keeps running.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exitRequested)
        {
            e.Cancel = true;
            Hide();
            if (!_trayHintShown && _trayIcon is not null)
            {
                _trayHintShown = true;
                _trayIcon.ShowBalloonTip(2500, "DeviceMaster",
                    "Still running in the tray — fan control stays active. Right-click the icon to exit.",
                    WinForms.ToolTipIcon.Info);
            }

            return;
        }

        base.OnClosing(e);
    }

    /// <summary>Releases the tray icon and hardware; the caller decides what happens next.</summary>
    private void PrepareExit()
    {
        _exitRequested = true;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        // each step logged (#175): a step that hangs here once stranded an auto-update
        LogLine("exit: stopping the fleet hub");
        StopFleetHub(); // a standby hub elsewhere takes over
        LogLine("exit: stopping the agent API");
        _agentServer?.Dispose(); // no fleet writes while shutting down
        _agentServer = null;
        LogLine("exit: stopping the control loop");
        _loop?.Stop(); // Corsair hubs back to hardware mode; SL V3 reverts on its own
        _loop = null;
        LogLine("exit: ready");
    }

    /// <summary>
    /// Ends the process after <paramref name="after"/> even if shutdown hangs (#175), on a background thread
    /// so a blocked UI thread can't stop it. Used on the auto-update path, where the installer waits for us.
    /// </summary>
    private void StartExitWatchdog(TimeSpan after)
    {
        var watchdog = new Thread(() =>
        {
            Thread.Sleep(after);
            try { LogLine($"exit: still running after {after.TotalSeconds:0} s — forcing exit"); } catch { /* logging must not block exit */ }
            Environment.Exit(0);
        }) { IsBackground = true, Name = "DeviceMaster exit watchdog" };
        watchdog.Start();
    }

    private void ExitApplication()
    {
        // the external watchdog leaves a deliberately exited app alone (#177); a hung exit still ends (#175)
        ElevationBroker.SetWatchdogFile(WindowsWatchdog.ExitedByUserFile, DateTime.UtcNow.ToString("O"));
        StartExitWatchdog(TimeSpan.FromSeconds(30));
        PrepareExit();
        Application.Current.Shutdown();
    }

    // ---------- self-heal: the in-app watchdog (#177) ----------

    /// <summary>
    /// Watches the control loop's tick, the UI thread and, while this machine runs a fleet hub, the hub's poll round and
    /// failover heartbeats. If any makes no progress for 2 minutes (the app once
    /// sat frozen for 8 hours: alive, but no fan control and offline in the fleet), it logs, leaves a marker,
    /// starts a hidden relaunch and exits. Healthy, it writes the heartbeat the external watchdog task reads.
    /// Never while an update installs or the app is exiting.
    /// </summary>
    private void StartWatchdog()
    {
        if (NoControl)
        {
            return; // development sandbox
        }

        // this start ends whatever the last run left behind: a watchdog restart, an Exit, an update
        if (ElevationBroker.ReadWatchdogFile(WindowsWatchdog.RestartMarkerFile) is { } why)
        {
            LogLine($"watchdog: started again after the watchdog restarted DeviceMaster ({why.Trim()})");
        }

        foreach (var marker in new[] { WindowsWatchdog.RestartMarkerFile, WindowsWatchdog.ExitedByUserFile, WindowsWatchdog.UpdatingFile })
        {
            ElevationBroker.SetWatchdogFile(marker, null);
        }

        var pid = Environment.ProcessId;
        _watchdog = new ProgressWatchdog(
            [
                ("the control loop", () => _loop?.LastTickAt),
                ("the UI thread", () =>
                {
                    // ping: the UI thread stamps the time when it gets to it; a frozen one never does
                    Dispatcher.BeginInvoke(() => Interlocked.Exchange(ref _uiBeat, Environment.TickCount64));
                    return Interlocked.Read(ref _uiBeat);
                }),
                // while this machine runs a fleet hub (#68): its poll round and failover heartbeats too
                ("the fleet hub", () => _fleetHub?.LastRoundAt),
                ("the hub failover", () => _hubFailover is { HasPeers: true } failover ? failover.LastRoundAt : null),
            ],
            suppressed: () => _updateInstalling ? "installing an update" : _exitRequested ? "exiting" : null,
            onStale: RestartFrozen,
            onHealthy: () => ElevationBroker.SetWatchdogFile(WindowsWatchdog.HeartbeatFile, WindowsWatchdog.HeartbeatLine(pid, DateTimeOffset.UtcNow)),
            log: LogLine);
        _watchdog.Start();
    }

    /// <summary>On the watchdog thread: the app is frozen. Relaunch through the startup task, hand the fans back, exit.</summary>
    private void RestartFrozen(string reason)
    {
        ElevationBroker.SetWatchdogFile(WindowsWatchdog.RestartMarkerFile, $"{DateTime.UtcNow:O} {reason}");
        try
        {
            // the relaunch waits for this process to end (the single-instance lock), then runs the startup task
            StartHiddenPowerShell(WindowsWatchdog.RelaunchScript(Environment.ProcessId, SystemExecutables.Path("schtasks.exe"), Environment.ProcessPath ?? "DeviceMaster.exe"));
        }
        catch (Exception ex)
        {
            LogLine($"watchdog: could not start the relaunch ({ex.Message}) — the watchdog task restarts DeviceMaster instead");
        }

        var loop = _loop;
        if (loop is not null && !ProgressWatchdog.TryBounded(loop.Stop, TimeSpan.FromSeconds(20)))
        {
            LogLine("watchdog: handing the fans back to the hardware timed out — exiting anyway");
        }

        ProgressWatchdog.ExitNow(1);
    }

    /// <summary>Runs a PowerShell script hidden and detached (Windows PowerShell by its absolute path, #156).</summary>
    private static void StartHiddenPowerShell(string script)
    {
        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        Process.Start(new ProcessStartInfo(SystemExecutables.PowerShell, $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand {encoded}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        });
    }

    // ---------- device scan ----------

    private async Task RefreshDevicesAsync()
    {
        _rescanButton.IsHitTestVisible = false;
        _rescanButton.IsEnabled = false;   // 40 % and out of the Tab order while it scans (design guide)
        if (_hardwareRows.Children.Count == 0)
        {
            _hwSummary.Text = "Scanning for devices…";
            _hwSummary.Foreground = Theme.Dim;
            _hardwareRows.Children.Add(LoadingRow("Scanning for devices…"));
        }

        var hardwareKeys = new List<string>();
        var pills = new List<(string Group, Border Pill)>();

        void AddPill(string group, string name, string? displayId, string tag, string? key = null)
        {
            hardwareKeys.Add(key ?? displayId ?? name);
            pills.Add((group, HardwarePill(name, displayId, tag)));
        }

        static string ChainGroup(string name) =>
            name.StartsWith("Corsair", StringComparison.OrdinalIgnoreCase) ? "Corsair"
            : name.StartsWith("Lian Li", StringComparison.OrdinalIgnoreCase) ? "Lian Li"
            : name.StartsWith("Motherboard", StringComparison.OrdinalIgnoreCase) ? "Motherboard"
            : name.StartsWith("GPU", StringComparison.OrdinalIgnoreCase) ? "GPU"
            : "Other";

        try
        {
            // Link-chain devices (fans) aren't USB devices — take them from the running
            // control loop, or do a one-shot chain scan while control is off.
            var chainRows = new List<(string Name, string? Id, string Tag)>();
            var chainPending = false;
            var snapshot = _loop?.Status;
            if (snapshot is { Running: true })
            {
                foreach (var device in snapshot.Devices)
                {
                    var tag = device.Family switch
                    {
                        "Corsair" => "fan",
                        "Lian Li" => "wireless",
                        "Motherboard" => "header",
                        "GPU" => "fan",
                        _ => "?",
                    };
                    chainRows.Add(($"{device.Family} · {device.Name}", device.Id, tag));
                }
            }
            else if (_controlSettings.Mode != ControlMode.Off)
            {
                chainPending = true; // the loop is still starting — rows appear automatically
            }
            else if (Environment.GetEnvironmentVariable("DEVICEMASTER_NO_CHAINSCAN") is { Length: > 0 })
            {
                chainPending = true; // development: never touch the hubs from a second instance
            }

            var (scan, conflicts) = await Task.Run(() =>
            {
                var result = (Scan: DeviceScanner.ScanAll(), Conflicts: ConflictingSoftwareChecker.FindConflicts());
                if (chainRows.Count == 0 && !chainPending)
                {
                    // control is off — safe to open the hubs briefly for a chain scan
                    foreach (var hidDevice in LinkHub.FindHubDevices())
                    {
                        try
                        {
                            using var hub = LinkHub.Open(hidDevice);
                            hub.EnumerateChannels(allowEnterSoftwareMode: true);
                            foreach (var channel in hub.Channels)
                            {
                                chainRows.Add(($"Corsair · {channel.Name} (ch{channel.Channel})", channel.Id,
                                    channel.IsKnown ? "fan" : "?"));
                            }

                            if (hub.InSoftwareMode)
                            {
                                hub.EnterHardwareMode();
                            }
                        }
                        catch
                        {
                            // hub busy or unplugged — USB-level rows still show it
                        }
                    }
                }

                return result;
            });

            _hardwareRows.Children.Clear();

            foreach (var hub in scan.HidDevices
                .Where(d => d.Kind == DeviceKind.CorsairLinkHub && d.MaxOutputReportLength > 0)
                .OrderBy(d => d.SerialNumber, StringComparer.Ordinal))
            {
                AddPill("Corsair", "Corsair iCUE LINK hub", Shorten(hub.SerialNumber), "HID", hub.SerialNumber);
            }

            foreach (var (name, id, tag) in chainRows)
            {
                AddPill(ChainGroup(name), name, Shorten(id), tag, id ?? name);
            }

            if (chainPending)
            {
                _hardwareRows.Children.Add(new TextBlock
                {
                    Text = "Link chain devices appear once fan control has started…",
                    Foreground = Theme.Faint,
                    FontSize = Theme.NoteSize,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 4, 0, 7),
                });
            }

            foreach (var dongle in scan.UsbTree
                .Where(n => n.IsPhysicalDevice && n.UsbId is { } id
                    && KnownDeviceRegistry.Identify(id)?.Kind == DeviceKind.LianLiSlv3Controller)
                .OrderBy(n => n.UsbId!.Value.Pid))
            {
                var role = dongle.UsbId!.Value.Pid == 0x8040 ? "TX · control" : "RX · telemetry";
                AddPill("Lian Li", $"Lian Li SL V3 dongle ({role})", dongle.UsbId.ToString(), "WinUSB");
            }

            foreach (var screen in scan.SerialPorts.Where(p => p.Identification?.Kind == DeviceKind.TurzxScreen))
            {
                AddPill("Other", "Turzx/Turing screen", screen.SerialHint, screen.ComPort);
            }

            foreach (var aura in scan.HidDevices.Where(d => d.Kind == DeviceKind.MotherboardRgbController)
                .DistinctBy(d => d.UsbId))
            {
                AddPill("Motherboard", "ASUS Aura LED controller", aura.UsbId.ToString(), "HID");
            }

            foreach (var gpu in _loop?.GpuInventory ?? [])
            {
                AddPill("GPU",
                    gpu.Gpu.Name,
                    $"{gpu.Gpu.SubVendor:X4}:{gpu.Gpu.SubDevice:X4} · {gpu.Partner}",
                    gpu.Ene is not null ? "RGB" : "GPU",
                    $"{gpu.Gpu.SubVendor:X4}:{gpu.Gpu.SubDevice:X4}");
            }

            foreach (var stick in _loop?.RamInventory ?? [])
            {
                AddPill("RAM",
                    $"RAM · {stick.Manufacturer} {stick.PartNumber}",
                    $"SPD 0x{stick.SpdAddress:X2} · {stick.BusName}",
                    "SMBus");
            }

            // roll-up: learn new identities, flag remembered ones that vanished
            _lastHardwareKeys = hardwareKeys;
            var learned = false;
            foreach (var key in hardwareKeys)
            {
                if (!_controlSettings.SeenDeviceIds.Contains(key))
                {
                    _controlSettings.SeenDeviceIds.Add(key);
                    learned = true;
                }
            }

            if (learned)
            {
                TrySaveSettings();
            }

            var missingDevices = _controlSettings.SeenDeviceIds.Except(hardwareKeys).ToList();
            _hwSummary.Text = $"{hardwareKeys.Count}/{_controlSettings.SeenDeviceIds.Count} devices detected"
                + (chainPending ? " · fan chain still starting" : "");
            _hwSummary.Foreground = missingDevices.Count > 0 ? Theme.Warn : Theme.Text;
            _hwForgetLink.Visibility = missingDevices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var key in missingDevices)
            {
                pills.Add(("Missing", HardwarePill("Remembered device — not detected", Shorten(key), "missing")));
            }

            // auto-grouped rendering: family headers with counts, three pills per row
            foreach (var group in new[] { "Missing", "Corsair", "Lian Li", "Motherboard", "RAM", "GPU", "Other" })
            {
                var members = pills.Where(p => p.Group == group).Select(p => p.Pill).ToList();
                if (members.Count == 0)
                {
                    continue;
                }

                _hardwareRows.Children.Add(new TextBlock
                {
                    Text = $"{group} · {members.Count}",
                    FontSize = Theme.DetailSize,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = group == "Missing" ? Theme.Warn : Theme.Dim,
                    Margin = new Thickness(2, 12, 0, 8),
                });
                var wrap = new WrapPanel();
                foreach (var pill in members)
                {
                    pill.Width = 306; // fixed pill width — the panel wraps to fill the window
                    wrap.Children.Add(pill);
                }

                _hardwareRows.Children.Add(wrap);
            }

            if (pills.Count == 0)
            {
                _hardwareRows.Children.Add(new TextBlock { Text = "Supported fan hubs, lighting and screens show up here once they are plugged in. Plug one in, then press Rescan.", Foreground = Theme.Dim, FontSize = Theme.BodySize, TextWrapping = TextWrapping.Wrap });
            }

            if (conflicts.Count > 0)
            {
                _conflictSummary.Text = "Vendor software is running and may fight over devices: "
                    + string.Join(", ", conflicts.Select(c => c.Name).Distinct());
                _conflictSummary.Visibility = Visibility.Visible;
            }
            else
            {
                _conflictSummary.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            _hardwareRows.Children.Clear();
            _hardwareRows.Children.Add(new TextBlock { Text = $"Scan failed: {ex.Message}", Foreground = Theme.Danger, FontSize = Theme.BodySize, TextWrapping = TextWrapping.Wrap });
        }
        finally
        {
            _rescanButton.IsHitTestVisible = true;
            _rescanButton.IsEnabled = true;
        }
    }

    private static string? Shorten(string? id) =>
        id is { Length: > 14 } ? id[..14] + "…" : id;

    // ---------- fan control wiring ----------

    // ---------- fleet agent API (#33) ----------

    private AgentServer? _agentServer;

    /// <summary>The window as the agent API's host: every read and write hops onto the UI thread.</summary>
    private sealed class AgentHost(MainWindow window) : IAgentHost
    {
        public ControlStatus Status => window._loop?.Status ?? new ControlStatus();

        public TurzxPreview? TurzxPreview => window._loop?.TurzxPreview;

        public FleetProfile ReadProfile() => window.Dispatcher.Invoke(() => FleetProfile.From(window._controlSettings));

        public bool ApplyProfile(FleetProfile profile) => window.Dispatcher.Invoke(() => window.ApplyRemoteProfile(profile));

        // a fleet "power off": Windows' own clean shutdown after a 60 s grace (cancellable)
        public string? RequestShutdown(string reason)
        {
            LogLine($"fleet: shutdown requested ({reason}) — Windows shuts down in 60 s");
            return RunShutdown("/s /t 60 /c \"DeviceMaster fleet: shutting down in 60 seconds\"") ? "Windows shutdown in 60 s" : null;
        }

        // a fleet "reboot": Windows' own clean restart after the same 60 s grace (cancellable)
        public string? RequestReboot(string reason)
        {
            LogLine($"fleet: reboot requested ({reason}) — Windows restarts in 60 s");
            return RunShutdown("/r /t 60 /c \"DeviceMaster fleet: restarting in 60 seconds\"") ? "Windows restart in 60 s" : null;
        }

        public bool CancelShutdown() => RunShutdown("/a");

        private static bool RunShutdown(string args)
        {
            try
            {
                using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(SystemExecutables.Path("shutdown.exe"), args) { CreateNoWindow = true, UseShellExecute = false })!;
                p.WaitForExit(5_000);
                return p.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        public string? ReadSettingsJson() =>
            window.Dispatcher.Invoke(() => System.Text.Json.JsonSerializer.Serialize(window._controlSettings, AgentApi.Json));

        // the full per-server page on the hub edits this machine through here; the window re-syncs
        public IReadOnlyList<string>? PatchSettings(string patchJson, out bool invalid)
        {
            var bad = false;
            var applied = window.Dispatcher.Invoke(() =>
            {
                var changes = ConfigPatcher.ApplyPatch(window._controlSettings, patchJson, out bad);
                if (changes.Count > 0)
                {
                    window.TrySaveSettings();
                    window.ReloadControlsFromSettings();
                    window._loop?.Apply(window._controlSettings);
                }

                return changes;
            });
            invalid = bad;
            return applied;
        }

        // installs the waiting Windows updates from the fleet (#193); never restarts Windows
        public string? RequestOsUpdate(string reason) => window._loop?.StartOsUpdateInstall(reason);

        // now = false: the 15-minute check's path (installs silently, but waits while a game runs);
        // now = true: exactly the Check for Updates button, pressed from the fleet hub (#110)
        public bool RequestUpdateCheck(bool now)
        {
            if (now)
            {
                LogLine("update: Check for Updates pressed from the fleet hub");
            }

            _ = window.Dispatcher.InvokeAsync(() => window.CheckForUpdatesAsync(auto: !now));
            return true;
        }
    }

    private void StartAgentApi()
    {
        if (NoControl || _agentServer is not null)
        {
            return;
        }

        try
        {
            var tokenPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ControlSettings.ConfigPath)!, "agent-token");
            var api = new AgentApi(new AgentHost(this), AgentToken.LoadOrCreate(tokenPath, LogLine), LogLine);
            _agentServer = new AgentServer(api, LogLine);
            if (!_agentServer.Start())
            {
                _agentServer.Dispose();
                _agentServer = null;
            }
            else if (_agentServer.Listening.Count > 1)
            {
                EnsureAgentFirewallRule();
            }
        }
        catch (Exception ex)
        {
            LogLine($"agent api: not started ({ex.Message})"); // fleet control unavailable; local control unaffected
        }
    }

    // ---- fleet hub in the failover group (#68 step 4) ----
    // Runs only when %LOCALAPPDATA%\DeviceMaster\hub\hub.json exists (same format as the Linux
    // hubs': Self, Priority, Peers, PeerTokenFile, PeerPort, Agents with absolute TokenFile paths).
    // Lowest in the failover order, so it only takes over when every Linux hub is down.
    private FleetHub? _fleetHub;
    private HubFailover? _hubFailover;
    private HubOperatorToken? _hubOperatorToken;
    private const int LocalHubPort = 27080; // loopback only; tailscale serve can front it
    private DeviceMaster.Hub.HubWebServer? _hubWeb;
    private const string HubFirewallRule = "DeviceMaster fleet hub peers";

    private void StartFleetHub()
    {
        if (NoControl || _fleetHub is not null)
        {
            return;
        }

        var dir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ControlSettings.ConfigPath)!, "hub");
        var configPath = System.IO.Path.Combine(dir, "hub.json");
        if (!System.IO.File.Exists(configPath))
        {
            return; // no hub on this machine
        }

        try
        {
            var config = HubConfig.Load(configPath);
            string? Resolve(string? path) => path is null ? null : System.IO.Path.IsPathRooted(path) ? path : System.IO.Path.Combine(dir, path);
            var tokenFile = Resolve(config.PeerTokenFile);
            var peerToken = tokenFile is not null && System.IO.File.Exists(tokenFile) ? System.IO.File.ReadAllText(tokenFile).Trim() : null;
            if (config.Peers.Count > 0 && (config.Self is null || peerToken is null))
            {
                LogLine("fleet hub: hub.json has Peers but no Self or readable PeerTokenFile — not started");
                return;
            }

            var store = new FleetStore(System.IO.Path.Combine(dir, "fleet-state.json"));
            _fleetHub = new FleetHub(config with { Agents = config.Agents.Select(a => a with { TokenFile = Resolve(a.TokenFile)! }).ToList(), Displays = config.Displays.Select(d => d with { TokenFile = Resolve(d.TokenFile)! }).ToList() }, LogLine, store: store);
            _hubFailover = new HubFailover(config.Self ?? Environment.MachineName, config.Priority, config.Peers, store, peerToken, LogLine);
            var hub = _fleetHub;
            hub.IsActive = () => _hubFailover.IsActive;
            // self-heal (#177): this Windows hub can't restart its own host's services, but it heals the group's
            _hubFailover.LocalAgent = config.LocalAgent;
            if (_hubFailover.HasPeers)
            {
                hub.SelfHeal.Peers = _hubFailover;
            }
            _hubFailover.RoleChanged += role =>
            {
                if (role == HubRole.Active)
                {
                    hub.ForgetPushes(); // re-assert the fleet settings: the previous hub's pushes aren't ours to trust
                    hub.Nudge();
                }
            };

            // automations (#83): bearer tokens that may change settings/power, audited under their own names
            var automations = HubAutomations.Load(config.Automations.Select(x => x with { TokenFile = Resolve(x.TokenFile) ?? "" }), LogLine);
            // operator token (#145): a human's dashboard writes carry this (the Tailscale-User-Login header is forgeable)
            var operatorTokenPath = Resolve(config.OperatorTokenFile) ?? System.IO.Path.Combine(dir, "operator-token");
            var operatorToken = HubOperatorToken.LoadOrCreate(operatorTokenPath, LogLine);
            _hubWeb = new DeviceMaster.Hub.HubWebServer(hub, LocalHubPort, LogLine, ["127.0.0.1"], _hubFailover, config.PeerPort, automations, operatorToken);
            _hubOperatorToken = operatorToken; // the Fleet page's fallback adds it to its requests to this hub (#238)
            hub.Start();
            _hubFailover.Start();
            _hubWeb.Start();
            if (_watchdog is not null)
            {
                _watchdog.StaleMs = hub.WatchdogStaleMs; // a long poll interval must not look like a freeze
            }
            if (_hubFailover.HasPeers)
            {
                EnsureFirewallRule(HubFirewallRule, config.PeerPort, "fleet hub peers");
            }
        }
        catch (Exception ex)
        {
            LogLine($"fleet hub: not started ({ex.Message})");
            StopFleetHub();
        }
    }

    private void StopFleetHub()
    {
        _hubWeb?.Dispose();
        _hubFailover?.Dispose();
        _fleetHub?.Dispose();
        _hubWeb = null;
        _hubFailover = null;
        _hubOperatorToken = null;
        _fleetHub = null;
    }

    /// <summary>
    /// This PC's own hub for the Fleet page to fall back to while the shared hub address is down (#238), or null
    /// when the app runs none. A standby hub serves the same dashboard and forwards every change to the active hub.
    /// </summary>
    private LocalFleetHub? LocalFleetHubForPage()
    {
        if (_hubWeb is not null && _hubFailover is { } failover && _hubOperatorToken is { } token)
        {
            return new LocalFleetHub(FleetEmbed.LocalHubUri(LocalHubPort), failover.Self, failover.IsActive, failover.ActivePeer?.Name,
                token.AuthorizationHeader());
        }

#if DEBUG
        // development sandbox (DEVICEMASTER_NO_CONTROL runs no hub): fall back to a hub already running on this PC,
        // "<port>;<operator token file>". Read-only: the token file is never created or changed from here.
        if (Environment.GetEnvironmentVariable("DEVICEMASTER_FLEET_LOCAL_HUB") is { Length: > 0 } spec
            && spec.Split(';', 2) is [var portText, var tokenFile]
            && int.TryParse(portText, out var port)
            && System.IO.File.Exists(tokenFile)
            && System.IO.File.ReadAllText(tokenFile).Trim() is { Length: >= HubOperatorToken.MinimumTokenLength } devToken)
        {
            return new LocalFleetHub(FleetEmbed.LocalHubUri(port), "dev override", false, null, "Bearer " + devToken);
        }
#endif

        return null;
    }

    private const string AgentFirewallRule = "DeviceMaster fleet agent";

    /// <summary>
    /// Inbound allow for the agent port from Tailscale addresses only (100.64.0.0/10) — never the
    /// LAN. The app runs elevated; the installer does not, so the rule is added here, once.
    /// </summary>
    private void EnsureAgentFirewallRule() => EnsureFirewallRule(AgentFirewallRule, AgentServer.DefaultPort, "agent api");

    /// <summary>Inbound allow on one TCP port from Tailscale addresses only (100.64.0.0/10), added once.</summary>
    private void EnsureFirewallRule(string ruleName, int port, string what)
    {
        static (int Code, string Output) Netsh(string args)
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(SystemExecutables.Path("netsh.exe"), args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
            })!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(10_000);
            return (p.ExitCode, output);
        }

        _ = Task.Run(() =>
        {
            try
            {
                if (Netsh($"advfirewall firewall show rule name=\"{ruleName}\"").Code == 0)
                {
                    return; // already there
                }

                var (code, output) = Netsh($"advfirewall firewall add rule name=\"{ruleName}\" dir=in action=allow "
                    + $"protocol=TCP localport={port} remoteip=100.64.0.0/10 profile=any");
                LogLine(code == 0
                    ? $"{what}: firewall rule added (TCP {port} from Tailscale addresses only)"
                    : $"{what}: could not add the firewall rule ({output.Trim()}) — other machines may not reach this one");
            }
            catch (Exception ex)
            {
                LogLine($"{what}: firewall rule check failed: {ex.Message}");
            }
        });
    }

    // slider setters for the brightness rows (built by BrightnessRow, which keeps its own slider)
    private Action<int>? _setRgbBrightness;

    /// <summary>
    /// Fleet (#33): applies a profile pushed by the hub through the agent API. Runs on the UI
    /// thread: the profile lands in the same settings object the pages edit, is saved, goes to the
    /// loop, and every control is re-synced so the window shows what the machine now runs.
    /// </summary>
    internal bool ApplyRemoteProfile(FleetProfile profile)
    {
        if (!profile.ApplyTo(_controlSettings))
        {
            return false;
        }

        TrySaveSettings();
        ReloadControlsFromSettings();
        _loop?.Apply(_controlSettings);
        return true;
    }

    private void ReloadControlsFromSettings()
    {
        _rgbSpeedSlider.Value = _controlSettings.RgbSpeed;
        _turzxBrightnessSlider.Value = Math.Clamp(_controlSettings.TurzxBrightness, 0, 100);
        _turzxBrightnessLabel.Text = $"{Math.Clamp(_controlSettings.TurzxBrightness, 0, 100)}%";
        _setRgbBrightness?.Invoke(_controlSettings.RgbBrightness);
        RefreshFanModeUi();
        RefreshRgbEffectUi();
        RebuildSwatches();
        RebuildTurzxButtons();
        _turzxOrientationBar.Select(_controlSettings.TurzxRotation == 180 ? 1 : 0);
        UpdateRgbStatusText();
    }

    private void OnControlSettingChanged()
    {
        if (!_uiReady)
        {
            return;
        }

        try
        {
            _controlSettings.Save();
        }
        catch
        {
            // non-fatal — settings just won't persist
        }

        UpdateRgbStatusText();
        ApplyControlState();
    }

    /// <summary>
    /// Movie mode: blacks out every LED (actively — Lian Li fans would rainbow if we merely
    /// stopped) and turns the Turzx screen's backlight off; toggling back restores what was set.
    /// </summary>
    private void SetBlackout(bool on)
    {
        if (!_controlSettings.SetBlackout(on))
        {
            return;
        }

        TrySaveSettings();
        RebuildSwatches();
        RebuildTurzxButtons();
        UpdateRgbStatusText();
        _loop?.Apply(_controlSettings);
    }

    /// <summary>Development sandbox: never start the control loop (screenshot iteration).</summary>
    private static readonly bool NoControl =
        Environment.GetEnvironmentVariable("DEVICEMASTER_NO_CONTROL") is { Length: > 0 };

    private void ApplyControlState()
    {
        // fan control is always on, following the curve (a constant speed is a flat curve, #116).
        // Off stays retired from the UI (the enum survives in settings for config compatibility).
        if (_controlSettings.Mode == ControlMode.Off)
        {
            _controlSettings.Mode = ControlMode.Curve;
            TrySaveSettings();
        }

        if (NoControl)
        {
            UpdateControlStatus();
            return;
        }

        if (_loop is null)
        {
            _loop = new ControlLoop(_controlSettings, LogLine);
            _loop.Start();
        }
        else
        {
            _loop.Apply(_controlSettings);
        }
    }

    private bool _chainRowsLive;
    private bool _showingStartupSearch;

    private void UpdateControlStatus()
    {
        var status = _loop?.Status;
        if (status is { Running: true } && !_chainRowsLive)
        {
            // first tick after the loop came up — refresh the hardware list so chain devices appear
            _chainRowsLive = true;
            _ = RefreshDevicesAsync();
        }

        UpdateDashboard(status);
        UpdateTurzxStatus(status);

        if (status is { Running: true })
        {
            _tempHistory.Add(DateTimeOffset.Now, status.CpuTemperatureC, status.GpuTemperatureC);
        }

        RedrawTemperatureHistory(); // every tick, so the time axis keeps moving through a gap

        if (status is null || !status.Running)
        {
            _chainRowsLive = false;
            if (_loop is not null && _controlSettings.Mode != ControlMode.Off)
            {
                // the loop is starting: hubs, dongles and sensors take a few seconds to open
                if (!_showingStartupSearch)
                {
                    _showingStartupSearch = true;
                    SetBadge("Fans starting", Theme.Faint);
                    _controlStatus.Text = "Starting fan control…";
                    _controlStatus.Foreground = Theme.Dim;
                    _fanSummary.Text = "Searching for fans…";
                    _fanSummary.Foreground = Theme.Dim;
                    _fanForgetLink.Visibility = Visibility.Collapsed;
                    _fanRows.Children.Clear();
                    _fanRows.Children.Add(LoadingRow("Searching for fans…"));
                    _fanWarnings.Children.Clear();
                }

                return;
            }

            _showingStartupSearch = false;
            SetBadge("Fan control off", Theme.Faint);
            _controlStatus.Text = "Control off — devices follow their own hardware/firmware curves.";
            _controlStatus.Foreground = Theme.Dim;
            _fanSummary.Text = "";
            _fanForgetLink.Visibility = Visibility.Collapsed;
            _fanRows.Children.Clear();
            _fanWarnings.Children.Clear();
            return;
        }

        _showingStartupSearch = false;

        var temp = status.SourceTemperatureC is { } t ? $"{t:F1} °C" : "—";
        if (status.FailsafeActive)
        {
            SetBadge("Failsafe: fans at 100%", Theme.Danger);
            _controlStatus.Text = $"{status.SourceName} unavailable — all fans at 100%";
            _controlStatus.Foreground = Theme.Warn;
        }
        else
        {
            SetBadge("Fan control running", Theme.Good);
            _curveReadout.Text = $"{temp} → {status.TargetDutyPercent}%";
            _controlStatus.Text =
                $"CPU {(status.CpuTemperatureC is { } ct ? $"{ct:F0} °C" : "—")}"
                + $"   ·   GPU {(status.GpuTemperatureC is { } gt ? $"{gt:F0} °C" : "—")}";
            _controlStatus.Foreground = Theme.Text;
        }

        // the "now" marker: where the curve puts the fans right now
        var curveTemp = _controlSettings.Source switch
        {
            CurveSource.Cpu => status.CpuTemperatureC,
            CurveSource.Gpu => status.GpuTemperatureC,
            CurveSource.Hottest => status.SourceTemperatureC, // the loop's smoothed value
            _ => null,
        };
        _curveEditor.SetLive(status.FailsafeActive ? null : curveTemp, status.TargetDutyPercent);
        _curveEditor.SetSensors(status.CpuTemperatureC, status.GpuTemperatureC);

        var fans = status.Devices.ToList();
        var presentIds = fans.Select(f => f.Id ?? f.Name).Distinct().ToList();
        var learnedNew = false;
        foreach (var id in presentIds)
        {
            if (!_controlSettings.SeenFanIds.Contains(id))
            {
                _controlSettings.SeenFanIds.Add(id);
                learnedNew = true;
            }
        }

        if (learnedNew)
        {
            TrySaveSettings();
        }

        var missingIds = _controlSettings.SeenFanIds.Except(presentIds).ToList();
        var noRpm = fans.Count(f => f.Rpm is null);
        _fanSummary.Text = $"{presentIds.Count}/{_controlSettings.SeenFanIds.Count} fan devices reporting"
            + (noRpm > 0 ? $" · {noRpm} without rpm" : "");
        _fanSummary.Foreground = missingIds.Count > 0 ? Theme.Warn : Theme.Text;
        _fanForgetLink.Visibility = missingIds.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        _fanRows.Children.Clear();
        foreach (var device in fans)
        {
            var rpm = device.Rpm is { } r ? $"{r} rpm" : "no rpm";
            var brush = device.Rpm is null ? Theme.Faint : Theme.Text;
            _fanRows.Children.Add(DeviceRow($"{device.Family} · {device.Name}", device.Id, $"{rpm} @ {device.AppliedDutyPercent}%", brush));
        }

        foreach (var id in missingIds)
        {
            _fanRows.Children.Add(DeviceRow("Remembered fan device — not detected", Shorten(id), "missing", Theme.Warn));
        }

        _fanWarnings.Children.Clear();
        foreach (var warning in status.Warnings)
        {
            _fanWarnings.Children.Add(Theme.WarningLine(warning));
        }

        if (_trayIcon is not null)
        {
            var tip = status.FailsafeActive
                ? "DeviceMaster — FAILSAFE, fans 100%"
                : $"DeviceMaster — {status.SourceName} {temp} → {status.TargetDutyPercent}%";
            _trayIcon.Text = tip.Length > 63 ? tip[..63] : tip;
        }
    }

    private void SetBadge(string text, Brush color)
    {
        _fanBadge.Text = text;
        _fanBadge.Foreground = color == Theme.Danger ? Theme.Danger : Theme.Text; // a failsafe reads red as well
        _fanDot.Background = color;
    }

    private void UpdateDashboard(ControlStatus? status)
    {
        if (status is null || !status.Running)
        {
            _dashStatus.Text = _loop is not null && _controlSettings.Mode != ControlMode.Off
                ? "Starting fan control…"
                : "Control off — devices follow their own hardware/firmware curves.";
            _dashStatus.Foreground = Theme.Dim;
            foreach (var (tile, sub) in new[]
            {
                (_tileFans, _tileFansSub), (_tileDuty, _tileDutySub),
                (_cpuTemp, _cpuTempSub), (_cpuLoad, _cpuLoadSub), (_cpuPower, _cpuPowerSub), (_cpuRam, _cpuRamSub),
                (_gpuTemp, _gpuTempSub), (_gpuLoad, _gpuLoadSub), (_gpuPower, _gpuPowerSub), (_gpuVram, _gpuVramSub),
            })
            {
                tile.Text = "—";
                sub.Text = "";
            }

            _dashFanGrid.Children.Clear();
            _dashWarnings.Children.Clear();
            return;
        }

        _dashStatus.Text = status.FailsafeActive
            ? $"{status.SourceName} unavailable — failsafe, all fans at 100%"
            : $"Following the curve on {SourceLabel(status.SourceName)}";
        _dashStatus.Foreground = status.FailsafeActive ? Theme.Warn : Theme.Dim;

        UpdateProcessorSections(status);

        var fans = status.Devices.ToList();
        _tileFans.Text = $"{fans.Count}/{Math.Max(_controlSettings.SeenFanIds.Count, fans.Count)}";
        var silent = fans.Count(f => f.Rpm is null);
        _tileFansSub.Text = silent > 0 ? $"{silent} without rpm" : "all reporting";

        _tileDuty.Text = $"{status.TargetDutyPercent}%";
        _tileDutySub.Text = "from the curve";

        _dashFanGrid.Children.Clear();
        foreach (var fan in fans)
        {
            var name = fan.Name.Contains('(') ? fan.Name[..fan.Name.IndexOf('(')].Trim() : fan.Name;
            _dashFanGrid.Children.Add(FanPill(
                $"{fan.Family} · {name}",
                fan.Rpm is { } r ? $"{r} rpm" : "no rpm",
                fan.Rpm is null ? Theme.Faint : Theme.Text));
        }

        _dashWarnings.Children.Clear();
        foreach (var warning in status.Warnings)
        {
            _dashWarnings.Children.Add(Theme.WarningLine(warning));
        }
    }

    /// <summary>CPU and GPU sections; the headless web dashboard renders the same figures the same way.</summary>
    private void UpdateProcessorSections(ControlStatus status)
    {
        static string Deg(double? v) => v is { } t ? $"{t:F0}°" : "—";
        static string Pct(double? v) => v is { } p ? $"{p:F0}%" : "—";
        static string Watts(double? v) => v is { } w ? $"{w:F0} W" : "—";
        static string Gb(double? v) => v is { } g ? $"{g:F1} GB" : "—";

        _cpuName.Text = status.CpuName ?? "processor";
        _cpuTemp.Text = Deg(status.CpuTemperatureC);
        _cpuTempSub.Text = "package";
        _cpuLoad.Text = Pct(status.CpuLoadPercent);
        _cpuLoadSub.Text = "all cores";
        _cpuPower.Text = Watts(status.CpuPowerW);
        _cpuPowerSub.Text = "package";
        _cpuRam.Text = Gb(status.RamUsedGb);
        _cpuRamSub.Text = status.RamTotalGb is { } ram ? $"of {ram:F0} GB" : "in use";

        _gpuName.Text = status.GpuName ?? "graphics card";
        _gpuTemp.Text = Deg(status.GpuTemperatureC);
        _gpuTempSub.Text = "core";
        _gpuLoad.Text = Pct(status.GpuLoadPercent);
        _gpuLoadSub.Text = "utilization";
        _gpuPower.Text = Watts(status.GpuPowerW);
        _gpuPowerSub.Text = "board";
        _gpuVram.Text = Gb(status.VramUsedGb);
        _gpuVramSub.Text = status.VramTotalGb is { } vram ? $"of {vram:F0} GB" : "in use";
    }

    // ---------- updates ----------

    /// <summary>How often the running app looks for a new release (it installs them by itself).</summary>
    private static readonly TimeSpan AutoUpdateInterval = TimeSpan.FromMinutes(15);

    /// <summary>GPU load above which an automatic update waits (a game is running): the restart blips fans and lighting.</summary>
    private const double AutoUpdateBusyGpuLoadPercent = 40;

    private string? _deferredUpdateLogged;

    private async Task CheckForUpdatesAsync(bool auto)
    {
        if (_checkBusy || _downloading)
        {
            return;
        }

        if (!auto)
        {
            _checkBusy = true;
            _checkButton.IsHitTestVisible = false;
            _checkButton.IsEnabled = false;
            _checkLabel.Text = "Checking…";
        }

        var info = await Updater.CheckLatestAsync();

        var current = WholeVersion.Parse(AppVersion);
        if (info is not null && WholeVersion.Compare(info.Version, current) > 0 && info.SetupUrl is not null)
        {
            // an automatic install restarts the app (fans briefly to hardware control, lighting
            // blips): never in the middle of a game — wait for the next check when the GPU is idle
            if (auto && _loop?.Status.GpuLoadPercent is { } gpuLoad && gpuLoad >= AutoUpdateBusyGpuLoadPercent)
            {
                if (_deferredUpdateLogged != info.Tag)
                {
                    _deferredUpdateLogged = info.Tag;
                    LogLine($"auto-update: {info.Tag} is available — waiting until the GPU is idle (now {gpuLoad:F0} %)");
                }

                return;
            }

            // updates are hands-off: download and install silently, then relaunch in the
            // tray. Status shows INSIDE the pill — it keeps its place and look throughout.
            _pendingUpdate = info;
            _checkBusy = true;
            _checkButton.IsHitTestVisible = false;
            _checkLabel.Text = $"Updating to {info.Tag}…";
            await StartUpdateAsync(auto);
            return;
        }

        if (!auto)
        {
            // brief feedback in the button itself, then revert
            _checkLabel.Text = info is null ? Updater.LastError : "Up to date";
            await Task.Delay(3000);
            RestoreCheckButton();
        }
    }

    private void RestoreCheckButton()
    {
        _checkBusy = false;
        _checkButton.IsHitTestVisible = true;
        _checkButton.IsEnabled = true;
        _checkLabel.Text = CheckForUpdatesText;
    }

    private async Task StartUpdateAsync(bool auto = false)
    {
        if (_downloading || _pendingUpdate?.SetupUrl is null)
        {
            return;
        }

        if (auto && _pendingUpdate.Tag == Updater.BlockedTag)
        {
            return; // definitely failed its signature check this session (wrong signer/tampered): don't re-download it
        }

        _downloading = true;
        var running = WholeVersion.Parse(AppVersion);
        var installerPath = await Updater.DownloadInstallerAsync(_pendingUpdate, running);
        if (installerPath is null && Updater.LastDownloadError.Length > 0)
        {
            // downloaded but failed the signature check: never run it, and don't open the releases page (it may
            // offer the same file). A definite failure (wrong signer, tampered) blocks this release for the
            // session; a network/chain problem is retried at the next check.
            _downloading = false;
            if (Updater.LastDownloadDefinite) Updater.BlockedTag = _pendingUpdate.Tag;
            var verdict = Updater.LastDownloadDefinite ? "blocked" : "not installed yet (will retry)";
            LogLine($"auto-update: {_pendingUpdate.Tag} {verdict}: {Updater.LastDownloadError}");
            _checkLabel.Text = $"Update {_pendingUpdate.Tag} {verdict}: {Updater.LastDownloadError}";
            await Task.Delay(5000);
            RestoreCheckButton();
            return;
        }

        if (installerPath is null)
        {
            _downloading = false;
            if (auto)
            {
                // background check: no browser popping up — just try again at the next one
                LogLine($"auto-update: download of {_pendingUpdate.Tag} failed — retrying at the next check");
                RestoreCheckButton();
                return;
            }

            _checkLabel.Text = "Download failed — opening the releases page";
            Process.Start(new ProcessStartInfo(_pendingUpdate.PageUrl) { UseShellExecute = true });
            await Task.Delay(3000);
            RestoreCheckButton();
            return;
        }

        _downloading = false;
        _checkLabel.Text = $"Installing {_pendingUpdate.Tag}…";
        // re-check right before running it, off the UI thread (WinVerifyTrust can block on the network)
        var path = installerPath;
        var tag = _pendingUpdate.Version;
        var (signedOk, why, definite) = await Task.Run(() => (Updater.VerifyInstaller(path, tag, running, out var r, out var d), r, d));
        if (!signedOk)
        {
            if (definite) Updater.BlockedTag = _pendingUpdate.Tag;
            LogLine($"auto-update: {_pendingUpdate.Tag} {(definite ? "blocked" : "not installed yet (will retry)")}: {why}");
            try { System.IO.File.Delete(installerPath); } catch { /* best effort */ }
            _checkLabel.Text = $"Update {_pendingUpdate.Tag} {(definite ? "blocked" : "not installed yet")}: {why}";
            await Task.Delay(5000);
            RestoreCheckButton();
            return;
        }

        if (Updater.LastVerifyNote.Length > 0) LogLine($"auto-update: {_pendingUpdate.Tag} signature OK ({Updater.LastVerifyNote})");
        LogLine($"auto-update: installing {_pendingUpdate.Tag}");
        // the waiter starts FIRST (#175): it waits for us to exit (force-stopping us after 60 s), runs setup,
        // and relaunches us if setup fails (#140), so a shutdown that hangs can never strand the update
        // the watchdogs stand aside while the update installs (#177); the marker expires after 30 min
        _updateInstalling = true;
        ElevationBroker.SetWatchdogFile(WindowsWatchdog.UpdatingFile, $"{DateTime.UtcNow:O} {_pendingUpdate.Tag}");
        try
        {
            StartHiddenPowerShell(Updater.InstallWaiterScript(Environment.ProcessId, installerPath, Environment.ProcessPath ?? "DeviceMaster.exe"));
        }
        catch (Exception ex)
        {
            // no hand-off, no shutdown (#179): keep running (fans controlled, still watched) and try again on the next check
            _updateInstalling = false;
            ElevationBroker.SetWatchdogFile(WindowsWatchdog.UpdatingFile, null);
            LogLine($"auto-update: {_pendingUpdate.Tag} not installed — couldn't start the installer hand-off: {ex.Message}");
            _checkLabel.Text = $"Update {_pendingUpdate.Tag} not installed yet: couldn't start the installer";
            await Task.Delay(5000);
            RestoreCheckButton();
            return;
        }

        StartExitWatchdog(TimeSpan.FromSeconds(30));
        PrepareExit(); // release devices and the tray icon before the installer replaces us
        Application.Current.Shutdown();
    }
}
