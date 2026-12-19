using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using DeviceMaster.Control;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace DeviceMaster.Ui;

/// <summary>
/// The app's home (#201): the hub's single-page fleet dashboard, the same page the phone and the wall
/// display show, embedded with WebView2 so all three are identical. It goes to the hub through
/// <c>tailscale serve</c>, so the hub knows the signed-in tailnet user (#170) and nothing here holds a token.
/// While the hub can't be reached it shows an offline panel with this PC's own status and retries every 15 s.
/// The view starts the first time the page is shown (the app usually starts hidden in the tray) and is
/// suspended whenever the page or the window is hidden.
/// </summary>
public sealed class FleetPage
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };

    private readonly Func<string> _getHubUrl;
    private readonly Action<string> _setHubUrl;
    private readonly Func<ControlStatus?> _localStatus;
    private readonly Action _openLocalDashboard;
    private readonly Func<int> _expectedFans;

    private readonly Grid _root = new() { Background = Theme.Bg };
    private readonly Border _webHost = new() { Visibility = Visibility.Collapsed };
    private readonly Grid _panel = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    // the offline panel
    private TextBlock _title = null!, _message = null!, _address = null!, _countdown = null!;
    private Border _downloadButton = null!;
    private Border _localCard = null!;
    private TextBlock _localState = null!;
    private TextBlock _cpu = null!, _cpuSub = null!, _gpu = null!, _gpuSub = null!, _fans = null!, _fansSub = null!;
    private readonly StackPanel _localWarnings = new();

    private WebView2? _web;
    private Uri? _start;
    private bool _started, _busy, _online, _offline;
    private int _retryIn;
    private int _probeIn, _probeMisses; // while the page is up: is the hub still answering?
    private readonly Queue<long> _crashes = new(); // recoveries in the last few minutes, against a crash loop

    public FleetPage(Func<string> getHubUrl, Action<string> setHubUrl, Func<ControlStatus?> localStatus, Func<int> expectedFans, Action openLocalDashboard)
    {
        _getHubUrl = getHubUrl;
        _setHubUrl = setHubUrl;
        _localStatus = localStatus;
        _openLocalDashboard = openLocalDashboard;
        _expectedFans = expectedFans;
    }

    public FrameworkElement Build()
    {
        // full-bleed: the hub page brings its own padding, so undo the page host's margin
        _root.Margin = new Thickness(-26, -22, -26, -16);
        _root.Children.Add(_webHost);
        _root.Children.Add(BuildPanel());
        _timer.Tick += (_, _) => Tick();
        _root.IsVisibleChanged += (_, e) => OnVisibleChanged((bool)e.NewValue);
        ShowPanel("Fleet", "Starting…", null);
        return _root;
    }

    // ---------- lifecycle ----------

    private void OnVisibleChanged(bool visible)
    {
        if (!visible)
        {
            _timer.Stop();
            // after the WebView2 control has hidden its own window (it must be invisible to suspend)
            _ = _root.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => _ = SuspendAsync()));
            return;
        }

        _timer.Start();
        if (!_started)
        {
            _started = true;
            _ = ConnectAsync();
            return;
        }

        Resume();
        if (!_online)
        {
            _ = ConnectAsync(); // shown again while offline: try now rather than wait out the countdown
        }

        RefreshLocal();
    }

    private async Task SuspendAsync()
    {
        if (_web?.CoreWebView2 is not { } core || _root.IsVisible)
        {
            return;
        }

        try
        {
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            await core.TrySuspendAsync();
        }
        catch (Exception ex)
        {
            MainWindow.LogLine($"fleet page: suspend failed — {ex.Message}");
        }
    }

    private void Resume()
    {
        if (_web?.CoreWebView2 is not { } core)
        {
            return;
        }

        try
        {
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            if (core.IsSuspended)
            {
                core.Resume();
            }
        }
        catch (Exception ex)
        {
            MainWindow.LogLine($"fleet page: resume failed — {ex.Message}");
        }
    }

    private void Tick()
    {
        if (_online)
        {
            // the page's own fetches fail quietly, so check the hub ourselves every RetryInterval
            if (--_probeIn <= 0 && !_busy)
            {
                _probeIn = (int)FleetEmbed.RetryInterval.TotalSeconds;
                _ = ProbeWhileOnlineAsync();
            }

            return;
        }

        if (!_offline)
        {
            return;
        }

        RefreshLocal();
        if (_busy)
        {
            return;
        }

        if (--_retryIn <= 0)
        {
            _ = ConnectAsync();
        }
        else
        {
            _countdown.Text = $"Trying again in {_retryIn} s";
        }
    }

    /// <summary>Two missed probes in a row while the page is up: the hub is gone, show the offline panel.</summary>
    private async Task ProbeWhileOnlineAsync()
    {
        if (_start is not { } start)
        {
            return;
        }

        string? failure;
        try
        {
            using var response = await Http.GetAsync(FleetEmbed.ProbeUri(start));
            failure = response.IsSuccessStatusCode ? null : $"The hub answered {(int)response.StatusCode} {response.ReasonPhrase}.";
        }
        catch (Exception ex)
        {
            failure = $"Can't reach the hub ({ex.Message}).";
        }

        if (failure is null)
        {
            _probeMisses = 0;
            return;
        }

        if (++_probeMisses >= 2 && _online)
        {
            // the retry probes it and navigates afresh (a reload) once it answers again
            Offline("Fleet hub offline", failure, address: start.AbsoluteUri);
        }
    }

    /// <summary>Finds the hub, checks it answers, then shows its page (creating the view the first time).</summary>
    private async Task ConnectAsync()
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        _countdown.Text = "Connecting…";
        try
        {
            if (!RuntimeAvailable(out var why))
            {
                Offline("WebView2 isn't installed",
                    $"The Fleet page shows the hub's dashboard with Microsoft Edge WebView2, which this PC doesn't have ({why}). "
                    + "Windows 11 includes it; on other systems install the Evergreen runtime, then press Retry.",
                    runtimeMissing: true);
                return;
            }

            var hub = _getHubUrl().Trim();
            if (hub.Length == 0)
            {
                ShowPanel("Fleet", "Looking for the fleet hub on your tailnet…", null);
                var (found, suffix) = await DiscoverHubAsync();
                if (found is null)
                {
                    Offline("Fleet hub not found", suffix is null
                        ? "Tailscale isn't running here, so the fleet hub can't be found. Start Tailscale."
                        : $"No fleet hub answered at {FleetEmbed.HubHostName}.{suffix}.",
                        address: suffix is null ? null : $"{FleetEmbed.HubHostName}.{suffix}");
                    return;
                }

                _setHubUrl(found); // remembered in the settings file (an address set there by hand wins)
                hub = found;
            }

            if (FleetEmbed.StartUri(hub) is not { } start)
            {
                Offline("Fleet hub address isn't usable", "The hub address in the settings file isn't an http(s) address.", address: hub);
                return;
            }

            _start = start;
            ShowPanel("Fleet", "Connecting to the fleet hub…", start.AbsoluteUri);
            try
            {
                using var response = await Http.GetAsync(FleetEmbed.ProbeUri(start));
                if (!response.IsSuccessStatusCode)
                {
                    Offline("Fleet hub offline", $"The hub answered {(int)response.StatusCode} {response.ReasonPhrase}.", address: start.AbsoluteUri);
                    return;
                }
            }
            catch (Exception ex)
            {
                Offline("Fleet hub offline", $"Can't reach the hub ({ex.Message}).", address: start.AbsoluteUri);
                return;
            }

            await EnsureViewAsync();
            _web!.CoreWebView2.Navigate(start.AbsoluteUri);
        }
        catch (Exception ex)
        {
            MainWindow.LogLine($"fleet page: {ex}");
            Offline("Fleet page failed to start", ex.Message, address: _start?.AbsoluteUri);
        }
        finally
        {
            _busy = false;
        }
    }

    private static bool RuntimeAvailable(out string why)
    {
        try
        {
            why = "";
            return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString());
        }
        catch (WebView2RuntimeNotFoundException)
        {
            why = "runtime not found";
            return false;
        }
        catch (Exception ex)
        {
            why = ex.Message;
            return false;
        }
    }

    private async Task EnsureViewAsync()
    {
        if (_web?.CoreWebView2 is not null)
        {
            return;
        }

        var web = new WebView2
        {
            // the page's own dark background before the first paint, not a white flash
            DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x0f, 0x11, 0x15),
        };
        _web = web;
        _webHost.Child = web;
        var folder = FleetEmbed.UserDataFolder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        System.IO.Directory.CreateDirectory(folder);
        var environment = await CoreWebView2Environment.CreateAsync(browserExecutableFolder: null, userDataFolder: folder);
        await web.EnsureCoreWebView2Async(environment);
        var core = web.CoreWebView2;

        var s = core.Settings;
#if DEBUG
        const bool debug = true;
#else
        const bool debug = false;
#endif
        s.AreDevToolsEnabled = debug;
        s.AreDefaultContextMenusEnabled = debug;
        s.IsStatusBarEnabled = false;
        s.AreHostObjectsAllowed = false; // nothing of the app is reachable from page script
        s.IsWebMessageEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;

        // only the hub's own pages stay in the view; other links go to the system browser
        core.NavigationStarting += (_, e) =>
        {
            var verdict = _start is null ? EmbedNavigation.Block : FleetEmbed.Classify(_start, e.Uri);
            if (verdict == EmbedNavigation.Allow)
            {
                return;
            }

            e.Cancel = true;
            if (verdict == EmbedNavigation.OpenExternally && e.IsUserInitiated)
            {
                OpenExternally(e.Uri);
            }
        };
        core.FrameNavigationStarting += (_, e) =>
        {
            if (_start is null || FleetEmbed.Classify(_start, e.Uri) != EmbedNavigation.Allow)
            {
                e.Cancel = true; // no foreign frames
            }
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true; // never a second browser window
            var verdict = _start is null ? EmbedNavigation.Block : FleetEmbed.Classify(_start, e.Uri);
            if (verdict == EmbedNavigation.Allow)
            {
                core.Navigate(e.Uri);
            }
            else if (verdict == EmbedNavigation.OpenExternally && e.IsUserInitiated)
            {
                OpenExternally(e.Uri);
            }
        };
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny; // camera, location, …
        core.NavigationCompleted += (_, e) => OnNavigationCompleted(e);
        core.ProcessFailed += (_, e) => OnProcessFailed(e);
    }

    private void OnNavigationCompleted(CoreWebView2NavigationCompletedEventArgs e)
    {
        if (e.IsSuccess)
        {
            ShowWeb();
            return;
        }

        if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled)
        {
            if (!_online)
            {
                // the first load was cancelled by our own allow-list (a redirect off the hub's address):
                // nothing to show, so go offline and let the retry try again
                Offline("Fleet page didn't load", "The hub sent the page somewhere outside its own address.", address: _start?.AbsoluteUri);
            }

            return; // a cancel while the page is up is our own (a link sent to the browser): it stays as it was
        }

        // the hub's own 4xx pages stay visible; no answer at all, or 5xx from tailscale serve, is offline
        if (e.HttpStatusCode is > 0 and < 500)
        {
            ShowWeb();
            return;
        }

        Offline("Fleet hub offline",
            e.HttpStatusCode > 0 ? $"The hub answered {e.HttpStatusCode}." : $"The hub page didn't load ({e.WebErrorStatus}).",
            address: _start?.AbsoluteUri);
    }

    /// <summary>WebView2 crashed: reload the page, or rebuild the view when the browser process itself died.</summary>
    private void OnProcessFailed(CoreWebView2ProcessFailedEventArgs e)
    {
        var kind = e.ProcessFailedKind;
        MainWindow.LogLine($"fleet page: WebView2 {kind} ({e.Reason}, exit {e.ExitCode})");
        var fatal = kind == CoreWebView2ProcessFailedKind.BrowserProcessExited;
        if (!fatal
            && kind != CoreWebView2ProcessFailedKind.RenderProcessExited
            && kind != CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
        {
            return; // GPU and utility processes: WebView2 restarts those itself
        }

        var now = Environment.TickCount64;
        _crashes.Enqueue(now);
        while (_crashes.Count > 0 && now - _crashes.Peek() > 120_000)
        {
            _crashes.Dequeue();
        }

        if (fatal)
        {
            DropView();
        }

        if (_crashes.Count > 3)
        {
            // a crash loop: stop hammering it, show the offline panel and let the 15 s retry rebuild the view
            DropView();
            Offline("Fleet page keeps crashing", $"WebView2 failed {_crashes.Count} times in two minutes ({kind}).", address: _start?.AbsoluteUri);
            return;
        }

        if (fatal)
        {
            _ = ConnectAsync();
        }
        else
        {
            try
            {
                _web?.CoreWebView2?.Reload();
            }
            catch (Exception ex)
            {
                MainWindow.LogLine($"fleet page: reload failed — {ex.Message}");
                DropView();
                _ = ConnectAsync();
            }
        }
    }

    private void DropView()
    {
        if (_web is null)
        {
            return;
        }

        var web = _web;
        _web = null;
        _webHost.Child = null;
        try
        {
            web.Dispose();
        }
        catch
        {
            // a dead browser process can make teardown throw; the control is gone either way
        }
    }

    /// <summary>
    /// Opens a link in the user's browser. The app runs elevated, and a browser started directly from it
    /// would be too, so it goes through Explorer (absolute System32-side path, #156), which hands it to the
    /// already-running, non-elevated shell.
    /// </summary>
    internal static void OpenExternally(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("https" or "http" or "mailto"))
        {
            return;
        }

        try
        {
            var explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(explorer) { ArgumentList = { uri.AbsoluteUri }, UseShellExecute = false });
        }
        catch (Exception ex)
        {
            MainWindow.LogLine($"fleet page: couldn't open {uri.AbsoluteUri} — {ex.Message}");
        }
    }

    // ---------- hub discovery (moved from the old Servers page, #33) ----------

    /// <summary>
    /// This machine's tailnet DNS suffix (e.g. "example-tailnet.ts.net"): from the Tailscale
    /// adapter's connection-specific DNS suffix, or failing that from <c>tailscale status --json</c>.
    /// </summary>
    public static string? TailnetSuffix()
    {
        try
        {
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                var props = nic.GetIPProperties();
                if (props.UnicastAddresses.Any(a => AgentServer.IsTailnet(a.Address))
                    && props.DnsSuffix is { Length: > 0 } suffix && suffix.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase))
                {
                    return suffix.Trim('.');
                }
            }
        }
        catch
        {
            // fall through to the CLI
        }

        try
        {
            var exe = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe");
            if (!System.IO.File.Exists(exe))
            {
                return null;
            }

            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "status --json")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
            })!;
            var json = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5_000);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("MagicDNSSuffix", out var s) && s.GetString() is { Length: > 0 } suffix ? suffix.Trim('.') : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Finds the hub at devicemaster.&lt;tailnet&gt; and checks it really is one. Null when not found.</summary>
    private static async Task<(string? Url, string? Suffix)> DiscoverHubAsync()
    {
        var suffix = await Task.Run(TailnetSuffix);
        if (suffix is null)
        {
            return (null, null);
        }

        var url = FleetEmbed.ConventionalHubUrl(suffix);
        try
        {
            using var response = await Http.GetAsync(FleetEmbed.ProbeUri(FleetEmbed.StartUri(url)!));
            return (response.IsSuccessStatusCode ? url : null, suffix);
        }
        catch
        {
            return (null, suffix);
        }
    }

    // ---------- the panel: connecting / offline, with this PC's own status ----------

    private void ShowWeb()
    {
        if (!_online)
        {
            _probeIn = (int)FleetEmbed.RetryInterval.TotalSeconds;
            _probeMisses = 0;
        }

        _online = true;
        _offline = false;
        _panel.Visibility = Visibility.Collapsed;
        _webHost.Visibility = Visibility.Visible;
    }

    private void ShowPanel(string title, string message, string? address)
    {
        _online = false;
        _offline = false;
        _webHost.Visibility = Visibility.Collapsed; // the view is a native window: it would cover the panel
        _panel.Visibility = Visibility.Visible;
        _title.Text = title;
        _message.Text = message;
        _message.Foreground = Theme.Dim;
        _address.Text = address ?? "";
        _address.Visibility = address is null ? Visibility.Collapsed : Visibility.Visible;
        _downloadButton.Visibility = Visibility.Collapsed;
        _localCard.Visibility = Visibility.Collapsed;
    }

    private void Offline(string title, string message, string? address = null, bool runtimeMissing = false)
    {
        ShowPanel(title, message, address);
        _offline = true;
        _message.Foreground = Theme.Warn;
        _downloadButton.Visibility = runtimeMissing ? Visibility.Visible : Visibility.Collapsed;
        _localCard.Visibility = Visibility.Visible;
        _retryIn = (int)FleetEmbed.RetryInterval.TotalSeconds;
        _countdown.Text = $"Trying again in {_retryIn} s";
        RefreshLocal();
    }

    private UIElement BuildPanel()
    {
        var column = new StackPanel { MaxWidth = 760, Margin = new Thickness(26, 22, 26, 16), VerticalAlignment = VerticalAlignment.Center };

        var card = Theme.CardShell("⇄", "Fleet", "the fleet hub's dashboard, the same page as on the phone and the wall display", out var body, out var head);
        card.Padding = new Thickness(24, 20, 24, 22);
        _title = (TextBlock)((StackPanel)head.Children[1]).Children[0];
        _message = new TextBlock { FontSize = 14, Foreground = Theme.Dim, TextWrapping = TextWrapping.Wrap };
        body.Children.Add(_message);
        _address = new TextBlock { FontSize = 13, FontFamily = Theme.Mono, Foreground = Theme.Dim, Margin = new Thickness(0, 10, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        body.Children.Add(_address);

        var actions = new DockPanel { Margin = new Thickness(0, 18, 0, 0), LastChildFill = true };
        var retry = Theme.Btn("↻  Retry now", primary: true, () => _ = ConnectAsync());
        DockPanel.SetDock(retry, Dock.Left);
        actions.Children.Add(retry);
        _downloadButton = Theme.Btn("Get WebView2", primary: false, () => OpenExternally(FleetEmbed.RuntimeDownloadUrl));
        _downloadButton.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(_downloadButton, Dock.Left);
        actions.Children.Add(_downloadButton);
        _countdown = new TextBlock { FontSize = 12.5, Foreground = Theme.Faint, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        actions.Children.Add(_countdown);
        body.Children.Add(actions);
        column.Children.Add(card);

        // this PC keeps working without the hub: its own figures, so the app stays useful offline
        _localCard = Theme.CardShell("⌂", "This PC", "fan control runs here whether or not the hub is up", out var local, out var localHead);
        _localCard.Margin = new Thickness(0, 16, 0, 0);
        _localCard.Padding = new Thickness(24, 20, 24, 22);
        var open = Theme.Btn("Open this PC's dashboard", primary: false, _openLocalDashboard);
        DockPanel.SetDock(open, Dock.Right);
        localHead.LastChildFill = false;
        localHead.Children.Add(open);
        _localState = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap };
        local.Children.Add(_localState);
        var figures = new UniformGrid { Columns = 3 };
        figures.Children.Add(Figure("CPU", out _cpu, out _cpuSub));
        figures.Children.Add(Figure("GPU", out _gpu, out _gpuSub));
        figures.Children.Add(Figure("FANS", out _fans, out _fansSub));
        local.Children.Add(figures);
        local.Children.Add(_localWarnings);
        column.Children.Add(_localCard);

        _panel.Children.Add(column);
        return _panel;
    }

    private static StackPanel Figure(string label, out TextBlock value, out TextBlock sub)
    {
        var tile = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        tile.Children.Add(new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.Faint });
        value = new TextBlock { Text = "—", FontSize = 32, FontWeight = FontWeights.Bold, Foreground = Theme.Text, Margin = new Thickness(0, 2, 0, 0) };
        tile.Children.Add(value);
        sub = new TextBlock { FontSize = 12, Foreground = Theme.Dim };
        tile.Children.Add(sub);
        return tile;
    }

    private void RefreshLocal()
    {
        if (_localCard is null || _localCard.Visibility != Visibility.Visible)
        {
            return;
        }

        var status = _localStatus();
        static string Deg(double? v) => v is { } d ? $"{d:F0} °C" : "—";
        static string Load(double? v) => v is { } p ? $"{p:F0}% load" : "load —";
        var running = status is { Running: true };
        _cpu.Text = running ? Deg(status!.CpuTemperatureC) : "—";
        _cpuSub.Text = running ? Load(status!.CpuLoadPercent) : "";
        _gpu.Text = running ? Deg(status!.GpuTemperatureC) : "—";
        _gpuSub.Text = running ? Load(status!.GpuLoadPercent) : "";
        _fans.Text = running ? $"{status!.TargetDutyPercent}%" : "—";
        // the Cooling page's roll-up: fan devices reporting now, of every one ever seen here
        var reporting = running ? status!.Devices.Select(d => d.Id ?? d.Name).Distinct().Count() : 0;
        var expected = Math.Max(reporting, _expectedFans());
        _fansSub.Text = running ? (expected > 0 ? $"{reporting}/{expected} fan devices reporting" : "no fans") : "";

        (_localState.Text, _localState.Foreground) = status switch
        {
            { Running: true, FailsafeActive: true } => ($"Failsafe: {status.SourceName} unreadable, all fans at 100%", Theme.Danger),
            { Running: true } => ($"Fan control running · following {status.SourceName}", Theme.Good),
            _ => ("Fan control isn't running — devices follow their own hardware curves.", Theme.Dim),
        };

        _localWarnings.Children.Clear();
        foreach (var warning in (status?.Warnings ?? []).Take(3))
        {
            _localWarnings.Children.Add(new TextBlock { Text = "⚠  " + warning, Foreground = Theme.Warn, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        }
    }
}
