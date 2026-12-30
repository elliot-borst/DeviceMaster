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
/// This PC's own fleet hub, for the Fleet page's fallback while the shared hub address is down (#238): where it
/// listens (loopback), its name and role, and the operator token header its dashboard writes need.
/// </summary>
public sealed record LocalFleetHub(Uri Start, string Self, bool SelfActive, string? ActiveHub, string Authorization)
{
    /// <summary>Never prints <see cref="Authorization"/> (a secret).</summary>
    public override string ToString() => $"LocalFleetHub {{ Start = {Start}, Self = {Self} }}";
}

/// <summary>
/// The app's home (#201): the hub's single-page fleet dashboard, the same page the phone and the wall
/// display show, embedded with WebView2 so all three are identical. It goes to the hub through
/// <c>tailscale serve</c>, so the hub knows the signed-in tailnet user (#170) and nothing here holds a token.
/// When the shared address doesn't answer (its hub host rebooting) and the app runs a hub of its own, the page shows
/// that hub instead (#238): it serves the same dashboard, forwards changes to the active hub, and gets this PC's
/// operator token added to its requests (that origin only). The shared address is checked every 15 s and the page
/// goes back to it once it answers. With nothing reachable it shows an offline panel with this PC's own status.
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
    private readonly Func<LocalFleetHub?> _localHub;

    private readonly Grid _root = new() { Background = Theme.Bg };
    private readonly Border _note = new() { Visibility = Visibility.Collapsed }; // "on this PC's hub" (#238)
    private TextBlock _noteText = null!;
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
    private ThemeChoice _theme = ThemeChoice.System;
    private Uri? _start;
    private bool _started, _busy, _online, _offline;
    private int _retryIn;
    private int _probeIn, _probeMisses; // while the page is up: is the hub still answering?
    private readonly Queue<long> _crashes = new(); // recoveries in the last few minutes, against a crash loop

    // #238: the shared address, which hub the view shows, and (on this PC's hub) its token for that origin only
    private Uri? _shared;
    private FleetSource _source = FleetSource.None;
    private LocalFleetHub? _local;
    private string? _filter; // the WebView2 request filter added for _local's origin
    private int _sharedStreak; // while on this PC's hub: the shared address's answers in a row

    public FleetPage(Func<string> getHubUrl, Action<string> setHubUrl, Func<ControlStatus?> localStatus, Func<int> expectedFans, Action openLocalDashboard,
        Func<LocalFleetHub?> localHub)
    {
        _localHub = localHub;
        _getHubUrl = getHubUrl;
        _setHubUrl = setHubUrl;
        _localStatus = localStatus;
        _openLocalDashboard = openLocalDashboard;
        _expectedFans = expectedFans;
    }

    public FrameworkElement Build()
    {
        // full-bleed under the header: the hub page brings its own padding
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        // its own row: the view is a native window and would paint over anything layered on it
        _noteText = new TextBlock { FontSize = Theme.NoteSize, Foreground = Theme.Dim, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var notePanel = new DockPanel();
        var glyph = Theme.Icon(Glyph.Fleet, 13, Theme.Warn);
        glyph.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(glyph, Dock.Left);
        notePanel.Children.Add(glyph);
        notePanel.Children.Add(_noteText);
        _note.Child = notePanel;
        _note.Background = Theme.Card;
        _note.BorderBrush = Theme.Line;
        _note.BorderThickness = new Thickness(0, 0, 0, 1);
        _note.Padding = new Thickness(24, 6, 24, 6);
        _root.Children.Add(_note);
        Grid.SetRow(_webHost, 1);
        _root.Children.Add(_webHost);
        var panel = BuildPanel();
        Grid.SetRow(panel, 1);
        _root.Children.Add(panel);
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
                _ = _source == FleetSource.Local ? CheckWhileOnLocalAsync() : ProbeWhileOnlineAsync();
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

    /// <summary>
    /// Two missed probes in a row while the shared hub's page is up: the hub is gone, so show this PC's hub if it
    /// answers (#238), else the offline panel.
    /// </summary>
    private async Task ProbeWhileOnlineAsync()
    {
        if (_start is not { } start)
        {
            return;
        }

        var failure = await ProbeAsync(start);
        if (failure is null)
        {
            _probeMisses = 0;
            return;
        }

        if (++_probeMisses >= 2 && _online && _source == FleetSource.Shared)
        {
            await FailOverAsync("Fleet hub offline", failure, start.AbsoluteUri);
        }
    }

    /// <summary>Null when the hub's fleet API answers, else why not.</summary>
    private static async Task<string?> ProbeAsync(Uri start)
    {
        try
        {
            using var response = await Http.GetAsync(FleetEmbed.ProbeUri(start));
            return response.IsSuccessStatusCode ? null : $"The hub answered {(int)response.StatusCode} {response.ReasonPhrase}.";
        }
        catch (Exception ex)
        {
            return $"Can't reach the hub ({ex.Message}).";
        }
    }

    /// <summary>The shared hub stopped answering: this PC's hub if it answers, else the offline panel (the retry probes and reloads).</summary>
    private async Task FailOverAsync(string title, string failure, string? address)
    {
        if (_busy)
        {
            Offline(title, failure, address);
            return;
        }

        _busy = true;
        try
        {
            if (!await TryLocalAsync())
            {
                Offline(title, failure, address);
            }
        }
        catch (Exception ex)
        {
            MainWindow.LogLine($"fleet page: {ex.Message}");
            Offline(title, failure, address);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Shows this PC's own hub when the app runs one and it answers (#238). False when there's none to show.</summary>
    private async Task<bool> TryLocalAsync()
    {
        if (_localHub() is not { } local || !FleetEmbed.IsLoopbackHub(local.Start))
        {
            return false;
        }

        if (await ProbeAsync(local.Start) is { } why)
        {
            MainWindow.LogLine($"fleet page: this PC's hub didn't answer either — {why}");
            return false;
        }

        MainWindow.LogLine($"fleet page: the shared hub address isn't answering — showing this PC's hub ({local.Start.AbsoluteUri})");
        await ShowHubAsync(FleetSource.Local, local.Start, local);
        return true;
    }

    /// <summary>
    /// On this PC's hub: is the shared address back (two answers in a row ⇒ go back to it), and does this PC's hub
    /// still answer (two misses ⇒ the offline panel, whose retry tries both again)?
    /// </summary>
    private async Task CheckWhileOnLocalAsync()
    {
        _busy = true;
        try
        {
            var shared = _shared ?? (await ResolveSharedAsync()).Start;
            _shared = shared;
            var sharedAnswers = shared is not null && await ProbeAsync(shared) is null;
            _sharedStreak = sharedAnswers ? _sharedStreak + 1 : 0;
            if (_source != FleetSource.Local)
            {
                return; // something else moved the page meanwhile
            }

            if (shared is not null && FleetEmbed.SwitchBack(_sharedStreak))
            {
                MainWindow.LogLine($"fleet page: the shared hub address answers again — back to {shared.AbsoluteUri}");
                await ShowHubAsync(FleetSource.Shared, shared, null);
                return;
            }

            var local = _localHub();
            var failure = local is null || _local is null || !FleetEmbed.SameOrigin(local.Start, _local.Start)
                ? "This PC's hub stopped."
                : await ProbeAsync(local.Start);
            if (failure is null)
            {
                _probeMisses = 0;
                _local = local; // its role can change (standby → active) while it is shown
                UpdateNote();
                return;
            }

            if (++_probeMisses >= 2 && _online)
            {
                Offline("Fleet hub offline", $"Neither the shared hub address nor this PC's hub answers ({failure})", address: shared?.AbsoluteUri);
            }
        }
        catch (Exception ex)
        {
            MainWindow.LogLine($"fleet page: check failed — {ex.Message}");
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Points the view at a hub: which one, the token filter for this PC's hub, the note, then the page itself.</summary>
    private async Task ShowHubAsync(FleetSource source, Uri start, LocalFleetHub? local)
    {
        await EnsureViewAsync();
        SetSource(source, local);
        _start = start; // before navigating: the allow-list follows the hub shown
        _probeMisses = 0; // a fresh count for the hub now shown
        _probeIn = (int)FleetEmbed.RetryInterval.TotalSeconds;
        UpdateNote();
        _web!.CoreWebView2.Navigate(start.AbsoluteUri);
    }

    /// <summary>
    /// Records which hub the view shows and keeps the WebView2 request filter in step: present for this PC's
    /// hub's origin only while that hub is shown, so the token handler doesn't even see other requests.
    /// </summary>
    private void SetSource(FleetSource source, LocalFleetHub? local)
    {
        _source = source;
        _local = source == FleetSource.Local ? local : null;
        _sharedStreak = 0;
        if (_web?.CoreWebView2 is not { } core)
        {
            _filter = null;
            return;
        }

        var wanted = _local is { } l ? FleetEmbed.RequestFilter(l.Start) : null;
        if (_filter == wanted)
        {
            return;
        }

        try
        {
            if (_filter is not null)
            {
                core.RemoveWebResourceRequestedFilter(_filter, CoreWebView2WebResourceContext.All);
            }

            if (wanted is not null)
            {
                core.AddWebResourceRequestedFilter(wanted, CoreWebView2WebResourceContext.All);
            }

            _filter = wanted;
        }
        catch (Exception ex)
        {
            MainWindow.LogLine($"fleet page: request filter — {ex.Message}");
        }
    }

    /// <summary>
    /// Adds this PC's operator token to the view's requests to this PC's hub, and to nothing else (#238): the hub's
    /// dashboard writes need it, and the hub reads <c>Authorization: Bearer …</c>. Never logged, never in a URL.
    /// </summary>
    private void OnWebResourceRequested(CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            var local = _local;
            var request = e.Request;
            var origin = request.Headers.Contains("Origin") ? request.Headers.GetHeader("Origin") : null;
            if (local is not null && FleetEmbed.AttachOperatorToken(local.Start, _source == FleetSource.Local, request.Uri, origin))
            {
                request.Headers.SetHeader("Authorization", local.Authorization);
            }
        }
        catch (Exception ex)
        {
            MainWindow.LogLine($"fleet page: couldn't authorise a request to this PC's hub — {ex.GetType().Name}");
        }
    }

    private void UpdateNote()
    {
        if (_local is { } local)
        {
            _noteText.Text = FleetEmbed.FallbackNote(local.Self, local.SelfActive, local.ActiveHub);
        }

        _note.Visibility = _online && _source == FleetSource.Local ? Visibility.Visible : Visibility.Collapsed;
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

            var showingLocal = _online && _source == FleetSource.Local;
            var shared = await ResolveSharedAsync(progress: !showingLocal);
            _shared = shared.Start;
            var (title, failure, address) = (shared.Title, shared.Message, shared.Address);
            if (shared.Start is { } start)
            {
                if (!showingLocal)
                {
                    ShowPanel("Fleet", "Connecting to the fleet hub…", start.AbsoluteUri);
                }

                if (await ProbeAsync(start) is not { } probeFailure)
                {
                    await ShowHubAsync(FleetSource.Shared, start, null);
                    return;
                }

                (title, failure, address) = ("Fleet hub offline", probeFailure, start.AbsoluteUri);
            }

            // the shared address doesn't answer: this PC's own hub, if the app runs one (#238)
            if (!await TryLocalAsync())
            {
                Offline(title, failure, address);
            }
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

    /// <summary>
    /// The shared hub address: from the settings file, else found on the tailnet (and remembered there).
    /// Start is null when there is none to try, with the offline panel's title, message and address saying why.
    /// </summary>
    private async Task<(Uri? Start, string Title, string Message, string? Address)> ResolveSharedAsync(bool progress = false)
    {
        var hub = _getHubUrl().Trim();
        if (hub.Length == 0)
        {
            if (progress)
            {
                ShowPanel("Fleet", "Looking for the fleet hub on your tailnet…", null);
            }

            var (found, suffix) = await DiscoverHubAsync();
            if (found is null)
            {
                return (null, "Fleet hub not found", suffix is null
                    ? "Tailscale isn't running here, so the fleet hub can't be found. Start Tailscale."
                    : $"No fleet hub answered at {FleetEmbed.HubHostName}.{suffix}.",
                    suffix is null ? null : $"{FleetEmbed.HubHostName}.{suffix}");
            }

            _setHubUrl(found); // remembered in the settings file (an address set there by hand wins)
            hub = found;
        }

        return FleetEmbed.StartUri(hub) is { } start
            ? (start, "", "", start.AbsoluteUri)
            : (null, "Fleet hub address isn't usable", "The hub address in the settings file isn't an http(s) address.", hub);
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
            // the window's own background before the first paint, not a white flash
            DefaultBackgroundColor = System.Drawing.Color.FromArgb(Theme.Bg.Color.R, Theme.Bg.Color.G, Theme.Bg.Color.B),
        };
        _web = web;
        _webHost.Child = web;
        var folder = FleetEmbed.UserDataFolder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        System.IO.Directory.CreateDirectory(folder);
        var environment = await CoreWebView2Environment.CreateAsync(browserExecutableFolder: null, userDataFolder: folder);
        await web.EnsureCoreWebView2Async(environment);
        var core = web.CoreWebView2;
        ApplyColorScheme(); // the hub's page follows prefers-color-scheme: match the app's choice (#267)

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
        core.WebResourceRequested += (_, e) => OnWebResourceRequested(e); // filtered to this PC's hub only while it is shown
        _filter = null;
        SetSource(_source, _local); // a rebuilt view gets the filter back if this PC's hub is shown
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

        var failure = e.HttpStatusCode > 0 ? $"The hub answered {e.HttpStatusCode}." : $"The hub page didn't load ({e.WebErrorStatus}).";
        if (_source == FleetSource.Shared)
        {
            _ = FailOverAsync("Fleet hub offline", failure, _start?.AbsoluteUri); // this PC's hub, if it answers (#238)
            return;
        }

        Offline("Fleet hub offline", failure, address: _start?.AbsoluteUri);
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
        _filter = null; // went with the view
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

    /// <summary>
    /// The app's light/dark choice for the embedded hub page (#267): its pages follow prefers-color-scheme, which
    /// WebView2 takes from Windows unless the profile says otherwise.
    /// </summary>
    public void SetColorScheme(ThemeChoice theme)
    {
        _theme = theme;
        ApplyColorScheme();
    }

    private void ApplyColorScheme()
    {
        if (_web?.CoreWebView2 is not { } core)
        {
            return;
        }

        try
        {
            core.Profile.PreferredColorScheme = _theme switch
            {
                ThemeChoice.Light => CoreWebView2PreferredColorScheme.Light,
                ThemeChoice.Dark => CoreWebView2PreferredColorScheme.Dark,
                _ => CoreWebView2PreferredColorScheme.Auto,
            };
            _web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(Theme.Bg.Color.R, Theme.Bg.Color.G, Theme.Bg.Color.B);
        }
        catch (Exception ex)
        {
            MainWindow.LogLine($"fleet page: colour scheme — {ex.Message}");
        }
    }

    // ---------- the panel: connecting / offline, with this PC's own status ----------

    /// <summary>What the header shows for the hub (#267): a word and its state colour.</summary>
    public (string Word, System.Windows.Media.Brush Colour) ConnectionState =>
        !_started ? ("Fleet hub not checked", Theme.Faint)
        : _online && _source == FleetSource.Local ? ("On this PC's hub", Theme.Warn)
        : _online ? ("Fleet hub online", Theme.Good)
        : _offline ? ("Fleet hub offline", Theme.Warn)
        : ("Connecting to the hub", Theme.Faint);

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
        UpdateNote();
    }

    private void ShowPanel(string title, string message, string? address)
    {
        _online = false;
        _offline = false;
        _note.Visibility = Visibility.Collapsed;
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
        SetSource(FleetSource.None, null); // no hub shown: the token filter goes too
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
        // the hub's card and this PC's own figures, side by side across the window
        var column = new Grid { Margin = new Thickness(24, 18, 24, 24), VerticalAlignment = VerticalAlignment.Top };
        column.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        column.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        column.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var card = Theme.CardShell(Glyph.Fleet, "Fleet", "the fleet hub's dashboard, the same page as on the phone and the wall display", out var body, out var head);
        _title = (TextBlock)((StackPanel)head.Children[1]).Children[0];
        _message = new TextBlock { FontSize = Theme.BodySize, Foreground = Theme.Dim, TextWrapping = TextWrapping.Wrap };
        body.Children.Add(_message);
        _address = new TextBlock { FontSize = Theme.DetailSize, FontFamily = Theme.Mono, Foreground = Theme.Dim, Margin = new Thickness(0, 10, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        body.Children.Add(_address);

        var actions = new DockPanel { Margin = new Thickness(0, 18, 0, 0), LastChildFill = true };
        var retry = Theme.Btn("Retry now", primary: true, () => _ = ConnectAsync(), Glyph.Refresh);
        DockPanel.SetDock(retry, Dock.Left);
        actions.Children.Add(retry);
        _downloadButton = Theme.Btn("Get WebView2", primary: false, () => OpenExternally(FleetEmbed.RuntimeDownloadUrl));
        _downloadButton.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(_downloadButton, Dock.Left);
        actions.Children.Add(_downloadButton);
        _countdown = new TextBlock { FontSize = Theme.DetailSize, Foreground = Theme.Faint, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        actions.Children.Add(_countdown);
        body.Children.Add(actions);
        column.Children.Add(card);

        // this PC keeps working without the hub: its own figures, so the app stays useful offline
        _localCard = Theme.CardShell(Glyph.Home, "This PC", "fan control runs here whether or not the hub is up", out var local, out var localHead);
        Grid.SetColumn(_localCard, 2);
        var open = Theme.Btn("Open this PC's dashboard", primary: false, _openLocalDashboard, compact: true);
        DockPanel.SetDock(open, Dock.Right);
        localHead.LastChildFill = false;
        localHead.Children.Add(open);
        _localState = new TextBlock { FontSize = Theme.DetailSize, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap };
        local.Children.Add(_localState);
        var figures = new UniformGrid { Columns = 3 };
        figures.Children.Add(Figure("CPU", out _cpu, out _cpuSub));
        figures.Children.Add(Figure("GPU", out _gpu, out _gpuSub));
        figures.Children.Add(Figure("Fans", out _fans, out _fansSub));
        local.Children.Add(figures);
        local.Children.Add(_localWarnings);
        column.Children.Add(_localCard);

        _panel.Children.Add(column);
        return _panel;
    }

    private static StackPanel Figure(string label, out TextBlock value, out TextBlock sub)
    {
        var tile = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        tile.Children.Add(new TextBlock { Text = label, FontSize = Theme.DetailSize, Foreground = Theme.Dim });
        value = new TextBlock { Text = "—", FontFamily = Theme.DisplayFont, FontSize = 32, FontWeight = FontWeights.SemiBold, Foreground = Theme.Text, Margin = new Thickness(0, 2, 0, 0) };
        tile.Children.Add(value);
        sub = new TextBlock { FontSize = Theme.NoteSize, Foreground = Theme.Faint };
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
            _localWarnings.Children.Add(Theme.WarningLine(warning));
        }
    }
}
