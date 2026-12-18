using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using DeviceMaster.App.Headless;
using DeviceMaster.Control;

namespace DeviceMaster.Core.Tests;

/// <summary>The in-process watchdog's decision (#177).</summary>
public sealed class WatchdogPolicyTests
{
    private const long Stale = WatchdogPolicy.StaleMs;
    private const long Check = WatchdogPolicy.CheckMs;

    private static WatchdogDecision Decide(long now, long? loop, long? ui, string? suppressed = null, long? lastCheck = null, long graceFrom = 0) =>
        WatchdogPolicy.Decide(now, lastCheck ?? now - Check, graceFrom, [("the control loop", loop), ("the UI thread", ui)], suppressed);

    [Fact]
    public void RecentProgressEverywhereIsOk() =>
        Assert.Equal(WatchdogVerdict.Ok, Decide(now: 1_000_000, loop: 999_000, ui: 990_000).Verdict);

    [Fact]
    public void AStuckControlLoopRestarts()
    {
        var d = Decide(now: 1_000_000, loop: 1_000_000 - Stale - 1, ui: 999_000);
        Assert.Equal(WatchdogVerdict.Restart, d.Verdict);
        Assert.Contains("control loop", d.Reason);
    }

    [Fact]
    public void AStuckUiThreadRestarts()
    {
        var d = Decide(now: 1_000_000, loop: 999_000, ui: 1_000_000 - Stale - 1);
        Assert.Equal(WatchdogVerdict.Restart, d.Verdict);
        Assert.Contains("UI thread", d.Reason);
    }

    [Fact]
    public void ExactlyTheLimitIsStillOk() =>
        Assert.Equal(WatchdogVerdict.Ok, Decide(now: 1_000_000, loop: 1_000_000 - Stale, ui: 1_000_000).Verdict);

    [Fact]
    public void APartThatIsNotRunningIsNotJudged() =>
        Assert.Equal(WatchdogVerdict.Ok, Decide(now: 1_000_000, loop: null, ui: 999_000).Verdict);

    [Theory]
    [InlineData("installing an update")]
    [InlineData("exiting")]
    public void NeverRestartsWhileUpdatingOrExiting(string why)
    {
        var d = Decide(now: 1_000_000, loop: 0, ui: 0, suppressed: why);
        Assert.Equal(WatchdogVerdict.Suppressed, d.Verdict);
        Assert.Equal(why, d.Reason);
    }

    [Fact]
    public void AResumeFromSleepIsNotAFreeze()
    {
        // the watchdog itself last ran an hour ago: the machine slept, so every beat looks old
        var d = Decide(now: 5_000_000, loop: 1_400_000, ui: 1_400_000, lastCheck: 1_400_000);
        Assert.Equal(WatchdogVerdict.Suppressed, d.Verdict);
        Assert.Contains("paused", d.Reason);
    }

    [Fact]
    public void ProgressCountsFromTheGraceStart()
    {
        // just resumed (grace from now - 10 s): the old beats get the full limit again
        Assert.Equal(WatchdogVerdict.Ok, Decide(now: 5_000_000, loop: 1_000_000, ui: 1_000_000, graceFrom: 4_990_000).Verdict);
        // and still nothing two minutes later: frozen
        Assert.Equal(WatchdogVerdict.Restart, Decide(now: 4_990_000 + Stale + 1, loop: 1_000_000, ui: 1_000_000, graceFrom: 4_990_000).Verdict);
    }

    [Fact]
    public void SystemdIsPingedOnlyAfterProgress()
    {
        Assert.True(WatchdogPolicy.ShouldPing(progress: 2, progressAtLastPing: 1, now: 20_000, lastPingAt: 10_000, everyMs: 5_000));
        Assert.False(WatchdogPolicy.ShouldPing(progress: 1, progressAtLastPing: 1, now: 20_000, lastPingAt: 10_000, everyMs: 5_000)); // no tick since
        Assert.False(WatchdogPolicy.ShouldPing(progress: 2, progressAtLastPing: 1, now: 12_000, lastPingAt: 10_000, everyMs: 5_000)); // too soon
    }
}

/// <summary>The Windows watchdog's scripts (#177).</summary>
public sealed class WindowsWatchdogScriptTests
{
    private const string Schtasks = @"C:\Windows\System32\schtasks.exe";

    [Fact]
    public void TheRelaunchWaitsForTheFrozenProcessThenRunsTheStartupTask()
    {
        var script = WindowsWatchdog.RelaunchScript(4242, Schtasks, @"C:\Program Files\DeviceMaster\DeviceMaster.exe");
        Assert.Contains("Get-Process -Id 4242", script);
        Assert.Contains("WaitForExit(30000)", script);
        Assert.Contains("Stop-Process -Id $p.Id -Force", script);
        Assert.Contains($"& '{Schtasks}' /Run /TN 'DeviceMaster Startup'", script);
        Assert.Contains("'--minimized'", script); // fallback without the task: still in the tray
        Assert.True(script.IndexOf("WaitForExit", StringComparison.Ordinal) < script.IndexOf("/Run", StringComparison.Ordinal),
            "the single-instance lock is only free once the frozen process is gone");
    }

    [Fact]
    public void TheRelaunchQuotesPaths() =>
        Assert.Contains("'C:\\Users\\O''Brien\\DeviceMaster.exe'", WindowsWatchdog.RelaunchScript(1, Schtasks, @"C:\Users\O'Brien\DeviceMaster.exe"));

    [Fact]
    public void TheCheckerStandsAsideForExitUpdatesAndFreshBoots()
    {
        var script = WindowsWatchdog.CheckerScript(@"C:\Program Files\DeviceMaster\watchdog", Schtasks, @"PC\owner");
        Assert.Contains("'exited-by-user'", script);
        Assert.Contains("$u = Age 'updating'; if ($u -ne $null -and $u -lt 1800000) { exit 0 }", script);
        Assert.Contains("LastBootUpTime", script);
        Assert.Contains("if ($hbAt -lt $boot) { exit 0 }", script);
        Assert.True(script.IndexOf("exited-by-user", StringComparison.Ordinal) < script.IndexOf("Stop-Process", StringComparison.Ordinal));
    }

    [Fact]
    public void TheCheckerActsOnTheSecondBadCheckAtMostEveryTenMinutes()
    {
        var script = WindowsWatchdog.CheckerScript(@"C:\dir", Schtasks, @"PC\owner");
        Assert.Contains("-gt 300000", script);                    // heartbeat older than 5 min
        Assert.Contains("$_.Id -eq $hbPid", script);              // ...and the process that wrote it still runs
        Assert.Contains("Set-Content $suspect $bad; exit 0", script); // first strike only marks
        Assert.Contains("$last -lt 600000", script);              // 10 min between restarts
        Assert.Contains($"& $st /End /TN 'DeviceMaster Startup'", script);
        Assert.Contains($"& $st /Run /TN 'DeviceMaster Startup'", script);
        Assert.Contains($"$st = '{Schtasks}'", script);           // by absolute path (#156)
        Assert.DoesNotContain("Start-Process", script);           // as SYSTEM it never starts the app itself
    }

    [Fact]
    public void TheCheckerOnlyActsWhileTheOwnerIsSignedIn()
    {
        var script = WindowsWatchdog.CheckerScript(@"C:\dir", Schtasks, @"PC\owner");
        Assert.Contains("$user = 'PC\\owner'", script);
        Assert.Contains("Get-Process -Name explorer -IncludeUserName", script);
        Assert.True(script.IndexOf("explorer", StringComparison.Ordinal) < script.IndexOf("Stop-Process", StringComparison.Ordinal));
    }

    [Fact]
    public void TheTaskCommandRunsTheScriptHidden()
    {
        var command = WindowsWatchdog.TaskCommand(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", @"C:\Program Files\DeviceMaster\watchdog\watchdog.ps1");
        Assert.StartsWith("\"C:\\Windows\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\"", command);
        Assert.Contains("-WindowStyle Hidden -File \"C:\\Program Files\\DeviceMaster\\watchdog\\watchdog.ps1\"", command);
        Assert.True(command.Length < 261, "schtasks /TR is limited to 261 characters");
    }

    [Fact]
    public void TheHeartbeatNamesTheProcessAndTheTime() =>
        Assert.Equal("77 1700000000000", WindowsWatchdog.HeartbeatLine(77, DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000)));

    [Fact]
    public void WindowsPowerShellResolvesToAFileThatExists()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // System32\powershell.exe doesn't exist: launching through it threw, so no update could install
        Assert.EndsWith(@"WindowsPowerShell\v1.0\powershell.exe", DeviceMaster.Core.Platform.SystemExecutables.PowerShell);
        Assert.True(File.Exists(DeviceMaster.Core.Platform.SystemExecutables.PowerShell));
    }
}

/// <summary>Self-heal's decision on the active hub (#177).</summary>
public sealed class SelfHealPolicyTests
{
    private static readonly DateTime T0 = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

    private static HealInput Input(TimeSpan silentFor, bool? listening = true, bool canRestart = true, bool windows = false) =>
        new(T0 + silentFor, T0, listening, canRestart, windows);

    [Fact]
    public void NotSilentIsHealthy()
    {
        Assert.Equal(HealState.Healthy, SelfHealPolicy.Decide(Input(TimeSpan.FromMinutes(2)), new()).State);
        Assert.Equal(HealState.Healthy, SelfHealPolicy.Decide(new HealInput(T0, null, true, true, false), new()).State);
    }

    [Fact]
    public void SilentWithThePortNotTakingConnectionsIsNotFrozen()
    {
        // refused (stopped) or silent (host off, split): never restarted
        Assert.Equal(new HealDecision(HealState.NotListening, HealAction.None, ""), SelfHealPolicy.Decide(Input(TimeSpan.FromMinutes(30), listening: false), new()));
        Assert.Equal(HealState.NotListening, SelfHealPolicy.Decide(Input(TimeSpan.FromMinutes(30), listening: null), new()).State);
    }

    [Fact]
    public void SilentThreeMinutesWhileThePortAcceptsIsFrozenAndRestarted()
    {
        var d = SelfHealPolicy.Decide(Input(TimeSpan.FromMinutes(3)), new());
        Assert.Equal(HealState.Frozen, d.State);
        Assert.Equal(HealAction.Restart, d.Action);
        Assert.Contains("frozen 3 min", d.Text);
    }

    [Fact]
    public void AFrozenWindowsAppIsOnlyNotedOnce()
    {
        var d = SelfHealPolicy.Decide(Input(TimeSpan.FromMinutes(4), windows: true), new());
        Assert.Equal(HealAction.Note, d.Action);
        Assert.Contains("its local watchdog will restart it", d.Text);
        Assert.Equal(HealAction.None, SelfHealPolicy.Decide(Input(TimeSpan.FromMinutes(9), windows: true), new(Noted: true)).Action);
    }

    [Fact]
    public void NoRestartPathIsNotedNotRetried()
    {
        var d = SelfHealPolicy.Decide(Input(TimeSpan.FromMinutes(4), canRestart: false), new());
        Assert.Equal(HealAction.Note, d.Action);
        Assert.Contains("no remote restart path", d.Text);
    }

    [Fact]
    public void AtMostOneRestartPerTenMinutes()
    {
        var history = new HealHistory().After(HealAction.Restart, T0 + TimeSpan.FromMinutes(3));
        Assert.Equal(HealAction.None, SelfHealPolicy.Decide(Input(TimeSpan.FromMinutes(12)), history).Action);
        Assert.Equal(HealAction.Restart, SelfHealPolicy.Decide(Input(TimeSpan.FromMinutes(13)), history).Action);
    }

    [Fact]
    public void AfterThreeAttemptsItAlertsOnceThenBacksOff()
    {
        var at = T0 + TimeSpan.FromMinutes(3);
        var history = new HealHistory();
        for (var i = 0; i < SelfHealPolicy.MaxAttempts; i++)
        {
            history = history.After(HealAction.Restart, at + TimeSpan.FromMinutes(10 * i));
        }

        var last = history.LastAttemptUtc!.Value;
        var alert = SelfHealPolicy.Decide(Input(last - T0 + TimeSpan.FromMinutes(10)), history);
        Assert.Equal(HealAction.Alert, alert.Action);
        Assert.Contains("still frozen after 3 restarts", alert.Text);

        history = history.After(HealAction.Alert, last + TimeSpan.FromMinutes(10));
        Assert.Equal(HealAction.None, SelfHealPolicy.Decide(Input(last - T0 + TimeSpan.FromHours(5)), history).Action); // backing off
        Assert.Equal(HealAction.Restart, SelfHealPolicy.Decide(Input(last - T0 + TimeSpan.FromHours(6)), history).Action); // the long retry
    }

    [Fact]
    public void HistoryCountsWhatWasDone()
    {
        var h = new HealHistory().After(HealAction.Note, T0);
        Assert.True(h.Noted);
        Assert.True(h.Any);
        Assert.False(new HealHistory().After(HealAction.None, T0).Any);
        Assert.Equal(1, new HealHistory().After(HealAction.Restart, T0).Attempts);
    }
}

/// <summary>Self-heal's helpers and its round on the active hub (#177).</summary>
public sealed class SelfHealerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dm-selfheal-" + Guid.NewGuid().ToString("N")[..8]);

    public SelfHealerTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* temp */ }
    }

    private static readonly DateTime Now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>A machine that has given no HTTP answer for <paramref name="silentFor"/> (zero = answering).</summary>
    private static MachineSnapshot Machine(string name, TimeSpan silentFor, string platform = "linux") => new()
    {
        Name = name,
        Url = "http://100.64.0.9:27004",
        Online = silentFor < TimeSpan.FromSeconds(10),
        LastSeenUtc = Now - silentFor,
        SilentSinceUtc = silentFor > TimeSpan.Zero ? Now - silentFor : null,
        Status = new ControlStatus { Capabilities = new MachineCapabilities { Platform = platform } },
    };

    private static Func<string, int, Task<PortProbe>> Port(PortProbe result) => (_, _) => Task.FromResult(result);

    private sealed class FakePeers(params PeerHealthView[] peers) : IHealPeers
    {
        public readonly List<(string Peer, string Reason)> Asked = [];

        public IReadOnlyList<PeerHealthView> PeerHealth() => peers;

        public Task<bool> RestartPeerAgentAsync(string peer, string reason)
        {
            Asked.Add((peer, reason));
            return Task.FromResult(true);
        }
    }

    private static Task<(int, string)> NoForward(string m, HttpMethod method, string route) => throw new InvalidOperationException("unexpected agent call");

    private string Request => Path.Combine(_dir, RestartRequest.FileName);

    [Fact]
    public async Task AFrozenAgentOnThisHubsHostIsRestartedThroughItsOwnFolder()
    {
        var healer = new SelfHealer(new HubConfig { LocalAgent = "box-a", RestartRequestDir = _dir }, null) { Probe = Port(PortProbe.Accepted) };
        var audit = new List<(string Who, string What)>();
        await healer.RoundAsync([Machine("box-a", TimeSpan.FromMinutes(4))], NoForward, (w, x) => audit.Add((w, x)), Now, default);

        Assert.Contains("self-heal: box-a's agent frozen 4 min", File.ReadAllText(Request));
        var (who, what) = Assert.Single(audit);
        Assert.Equal(SelfHealer.AuditName, who);
        Assert.Equal("restarted box-a's agent (frozen 4 min, attempt 1)", what);
        Assert.Equal("frozen 4 min — restart requested (1/3)", healer.StatusOf("box-a"));
        Assert.Equal(what, Assert.Single(healer.Events).What);

        // a minute later: still waiting, no second request
        File.Delete(Request);
        await healer.RoundAsync([Machine("box-a", TimeSpan.FromMinutes(5))], NoForward, (w, x) => audit.Add((w, x)), Now + TimeSpan.FromMinutes(1), default);
        Assert.False(File.Exists(Request));
        Assert.Single(audit);

        // it answers again: recovered, the remark goes
        await healer.RoundAsync([Machine("box-a", TimeSpan.Zero)], NoForward, (w, x) => audit.Add((w, x)), Now + TimeSpan.FromMinutes(2), default);
        Assert.Null(healer.StatusOf("box-a"));
        Assert.Equal("box-a's agent answers again", audit[^1].What);
    }

    [Fact]
    public async Task AnAgentThatAnswersWithAnErrorIsNotFrozen()
    {
        // a 401 (token mismatch) or a 500 for an hour: offline on the page, but alive, so never restarted
        var healer = new SelfHealer(new HubConfig { LocalAgent = "box-a", RestartRequestDir = _dir }, null) { Probe = Port(PortProbe.Accepted) };
        var erroring = Machine("box-a", TimeSpan.FromHours(1)) with { SilentSinceUtc = null, Error = "agent answered 401" };
        var audit = new List<string>();
        await healer.RoundAsync([erroring], NoForward, (_, x) => audit.Add(x), Now, default);
        Assert.Empty(audit);
        Assert.False(File.Exists(Request));
    }

    [Fact]
    public async Task AFrozenAgentElsewhereIsRestartedThroughThePeerHubOnItsHost()
    {
        var peers = new FakePeers(new PeerHealthView("hub-b", "http://100.64.0.8:27081", Now - TimeSpan.FromSeconds(3), null, "box-b", CanRestartAgent: true));
        var healer = new SelfHealer(new HubConfig(), null) { Peers = peers, Probe = Port(PortProbe.Accepted) };
        await healer.RoundAsync([Machine("box-b", TimeSpan.FromMinutes(6))], NoForward, (_, _) => { }, Now, default);

        var (peer, reason) = Assert.Single(peers.Asked);
        Assert.Equal("hub-b", peer);
        Assert.Contains("box-b's agent frozen 6 min", reason);
    }

    [Theory]
    [InlineData(PortProbe.Refused)] // stopped: a restart would also restart the other services on that host
    [InlineData(PortProbe.Silent)]  // host off or out of reach
    public async Task AnAgentWhosePortDoesNotAcceptIsLeftAlone(PortProbe port)
    {
        var healer = new SelfHealer(new HubConfig { LocalAgent = "box-a", RestartRequestDir = _dir }, null) { Probe = Port(port) };
        var audit = new List<string>();
        await healer.RoundAsync([Machine("box-a", TimeSpan.FromHours(2))], NoForward, (_, x) => audit.Add(x), Now, default);
        Assert.Empty(audit);
        Assert.False(File.Exists(Request));
        Assert.Null(healer.StatusOf("box-a"));
    }

    [Fact]
    public async Task AFrozenWindowsAppIsNotedOnceNotRestarted()
    {
        var healer = new SelfHealer(new HubConfig(), null) { Probe = Port(PortProbe.Accepted) };
        var audit = new List<string>();
        await healer.RoundAsync([Machine("gaming-pc", TimeSpan.FromMinutes(4), "windows")], NoForward, (_, x) => audit.Add(x), Now, default);
        await healer.RoundAsync([Machine("gaming-pc", TimeSpan.FromMinutes(4), "windows")], NoForward, (_, x) => audit.Add(x), Now + TimeSpan.FromMinutes(1), default);
        Assert.Equal("gaming-pc's agent is frozen 4 min — its local watchdog will restart it", Assert.Single(audit));
        Assert.Equal("frozen 5 min — its local watchdog will restart it", healer.StatusOf("gaming-pc"));
    }

    private static PeerHealthView SilentPeer(TimeSpan silentFor) =>
        new("hub-c", "http://100.64.0.7:27081", Now - silentFor, Now - silentFor, "box-c", CanRestartAgent: false);

    private static async Task<(List<(string Machine, string Route)> Calls, List<string> Audit, SelfHealer Healer)> HealPeer(PeerHealthView peer, PortProbe port)
    {
        var healer = new SelfHealer(new HubConfig(), null) { Peers = new FakePeers(peer), Probe = Port(port) };
        var calls = new List<(string Machine, string Route)>();
        var audit = new List<string>();
        await healer.RoundAsync([Machine("box-c", TimeSpan.Zero)], (m, method, route) =>
        {
            calls.Add((m, route));
            return Task.FromResult((202, "{}"));
        }, (_, x) => audit.Add(x), Now, default);
        return (calls, audit, healer);
    }

    [Fact]
    public async Task AFrozenPeerHubIsRestartedThroughTheAgentBesideIt()
    {
        var (calls, audit, healer) = await HealPeer(SilentPeer(TimeSpan.FromMinutes(5)), PortProbe.Accepted);
        Assert.Equal(("box-c", "service/restart"), Assert.Single(calls));
        Assert.Equal("restarted hub hub-c (frozen 5 min, attempt 1)", Assert.Single(audit));
        Assert.Contains("hub hub-c", healer.Current.Keys);
    }

    [Theory]
    [InlineData(PortProbe.Refused)] // the hub was stopped on purpose
    [InlineData(PortProbe.Silent)]  // a network split: the two hubs can't see each other
    public async Task APeerHubWhosePortDoesNotAcceptIsLeftAlone(PortProbe port)
    {
        var (calls, audit, _) = await HealPeer(SilentPeer(TimeSpan.FromMinutes(30)), port);
        Assert.Empty(calls);
        Assert.Empty(audit);
    }

    [Fact]
    public async Task APeerHubThatRefusesOurTokenIsNotHealed()
    {
        // its heartbeats answer 401 (peer token mismatch): no transport silence, so not frozen
        var mismatch = SilentPeer(TimeSpan.FromMinutes(30)) with { SilentSinceUtc = null };
        var (calls, audit, _) = await HealPeer(mismatch, PortProbe.Accepted);
        Assert.Empty(calls);
        Assert.Empty(audit);
    }

    [Fact]
    public async Task ResetForgetsEverything()
    {
        var healer = new SelfHealer(new HubConfig { LocalAgent = "box-a", RestartRequestDir = _dir }, null) { Probe = Port(PortProbe.Accepted) };
        await healer.RoundAsync([Machine("box-a", TimeSpan.FromMinutes(4))], NoForward, (_, _) => { }, Now, default);
        Assert.NotNull(healer.StatusOf("box-a"));
        healer.Reset();
        Assert.Empty(healer.Current);
    }

    [Fact]
    public async Task TheProbeTellsAcceptedRefusedAndSilentApart()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var open = ((IPEndPoint)listener.LocalEndpoint).Port;
        var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var closedPort = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop(); // nothing listens there now: the stack refuses

        Assert.Equal(PortProbe.Accepted, await HostProbe.ProbeAsync("127.0.0.1", open, HostProbe.Timeout, default));
        // Windows retries a refused connect for about 2 s before giving up; the probe's timeout allows for it
        Assert.Equal(PortProbe.Refused, await HostProbe.ProbeAsync("127.0.0.1", closedPort, HostProbe.Timeout, default));
        // TEST-NET-1 (RFC 5737) is never routed: the connect times out or has no route
        Assert.Equal(PortProbe.Silent, await HostProbe.ProbeAsync("192.0.2.1", 27004, TimeSpan.FromMilliseconds(300), default));
        listener.Stop();
    }

    [Fact]
    public void TheRestartRequestIsWrittenForTheHelper()
    {
        Assert.True(RestartRequest.Write(_dir, "self-heal: x\nsecond line"));
        var text = File.ReadAllText(Request);
        Assert.EndsWith(" self-heal: x second line\n", text);
        Assert.False(RestartRequest.Write(Path.Combine(_dir, "missing"), "x"));
    }

    [Fact]
    public void SystemdSocketPaths()
    {
        Assert.Null(SdNotify.EndpointPath(null));
        Assert.Null(SdNotify.EndpointPath(""));
        Assert.Equal("/run/systemd/notify", SdNotify.EndpointPath("/run/systemd/notify"));
        Assert.Equal("\0abstract", SdNotify.EndpointPath("@abstract"));
    }
}

/// <summary>The failover group's side of self-heal (#177): who can restart which agent.</summary>
public sealed class SelfHealPeerTests : IDisposable
{
    private const string Token = "peer-token-peer-token-peer-token";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dm-healpeer-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<(string Route, string Body)> _posted = [];

    public SelfHealPeerTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* temp */ }
    }

    private sealed class FakeNet(SelfHealPeerTests owner, HubHeartbeat beat) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var route = request.RequestUri!.AbsolutePath["/api/hub/v1/".Length..];
            if (request.Method == HttpMethod.Post)
            {
                owner._posted.Add((route, await request.Content!.ReadAsStringAsync(token)));
                return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = new StringContent("{}") };
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(beat, AgentApi.Json), Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task PeersAdvertiseTheAgentBesideThemAndTakeRestartRequests()
    {
        var beat = new HubHeartbeat("hub-b", 2, HubRole.Standby, 1, "box-b", CanRestartAgent: true);
        var peer = new HubPeer { Name = "hub-b", Url = "http://hub-b:27081", Priority = 2 };
        using var failover = new HubFailover("hub-a", 1, [peer], null, Token, handler: new FakeNet(this, beat));
        await failover.RoundAsync();

        var view = Assert.Single(failover.PeerHealth());
        Assert.Equal("box-b", view.LocalAgent);
        Assert.True(view.CanRestartAgent);
        Assert.NotNull(view.LastOkUtc);

        Assert.True(await failover.RestartPeerAgentAsync("hub-b", "box-b's agent frozen 4 min"));
        var (route, body) = Assert.Single(_posted);
        Assert.Equal("restart-agent", route);
        Assert.Contains("frozen 4 min", body);
        Assert.False(await failover.RestartPeerAgentAsync("nobody", "x"));
    }

    private sealed class StatusNet(HttpStatusCode? status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            status is { } code
                ? Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent("{}") })
                : throw new HttpRequestException("no route to host"); // transport failure: no HTTP answer
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, false)] // peer token mismatch: alive, never healed
    [InlineData(HttpStatusCode.InternalServerError, false)]
    [InlineData(null, true)]                          // no HTTP answer at all
    public async Task OnlyTransportSilenceCountsForAPeer(HttpStatusCode? status, bool silent)
    {
        var peer = new HubPeer { Name = "hub-b", Url = "http://hub-b:27081", Priority = 2 };
        using var failover = new HubFailover("hub-a", 1, [peer], null, Token, handler: new StatusNet(status));
        await failover.RoundAsync();
        Assert.Equal(silent, Assert.Single(failover.PeerHealth()).SilentSinceUtc is not null);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, false)] // agent token mismatch: alive, never healed
    [InlineData(HttpStatusCode.InternalServerError, false)]
    [InlineData(null, true)]
    public async Task OnlyTransportSilenceCountsForAnAgent(HttpStatusCode? status, bool silent)
    {
        var token = Path.Combine(_dir, "agent-token");
        File.WriteAllText(token, "t");
        using var hub = new FleetHub(new HubConfig { Agents = [new HubAgent { Name = "box-a", Url = "http://box-a:27004", TokenFile = token }] }, handler: new StatusNet(status));
        await hub.PollOnce();
        var m = hub.Machine("box-a")!;
        Assert.False(m.Online);
        Assert.Equal(silent, m.SilentSinceUtc is not null);
    }

    [Fact]
    public async Task AnUnreadableTokenFileIsNotSilence()
    {
        using var hub = new FleetHub(new HubConfig { Agents = [new HubAgent { Name = "box-a", Url = "http://box-a:27004", TokenFile = Path.Combine(_dir, "missing") }] }, handler: new StatusNet(null));
        await hub.PollOnce();
        Assert.Null(hub.Machine("box-a")!.SilentSinceUtc);
    }

    [Fact]
    public void AnOlderHubsHeartbeatStillReads()
    {
        var beat = JsonSerializer.Deserialize<HubHeartbeat>("""{"Name":"old","Priority":3,"Role":"Active","StateVersion":7}""", AgentApi.Json)!;
        Assert.Null(beat.LocalAgent);
        Assert.False(beat.CanRestartAgent);
    }

    [Fact]
    public void AHubAdvertisesWhatItCanRestart()
    {
        using var failover = new HubFailover("hub-a", 1, [], null, Token) { LocalAgent = "box-a", CanRestartAgent = () => true };
        Assert.Equal("box-a", failover.Heartbeat().LocalAgent);
        Assert.True(failover.Heartbeat().CanRestartAgent);
    }

    [Fact]
    public void AHubRestartsTheAgentOnItsHostAtMostEveryFiveMinutes()
    {
        using var hub = new FleetHub(new HubConfig { LocalAgent = "box-a", RestartRequestDir = _dir });
        Assert.True(hub.CanRestartLocalAgent);
        var (ok, message) = hub.RestartLocalAgent("asked by a peer hub: frozen");
        Assert.True(ok);
        Assert.Equal("restart of box-a requested", message);
        File.Delete(Path.Combine(_dir, RestartRequest.FileName));

        (ok, message) = hub.RestartLocalAgent("again");
        Assert.True(ok);
        Assert.Contains("less than 5 minutes ago", message);
        Assert.False(File.Exists(Path.Combine(_dir, RestartRequest.FileName)));

        using var plain = new FleetHub(new HubConfig());
        Assert.False(plain.CanRestartLocalAgent);
        Assert.False(plain.RestartLocalAgent("x").Ok);
    }
}

/// <summary>The agent's service restart route (#177): the frozen-hub path.</summary>
public sealed class AgentServiceRestartTests : IDisposable
{
    private const string Token = "fedcbafedcbafedcbafedcbafedcbafe";
    private readonly List<HttpListener> _listeners = [];
    private readonly HttpClient _client = new();

    private sealed class Host(string? how) : IAgentHost
    {
        public string? Reason;
        public ControlStatus Status { get; } = new();
        public FleetProfile ReadProfile() => new();
        public bool ApplyProfile(FleetProfile profile) => false;

        public string? RequestServiceRestart(string reason)
        {
            Reason = reason;
            return how;
        }
    }

    private sealed class WindowsHost : IAgentHost // the interface default: no restart helper
    {
        public ControlStatus Status { get; } = new();
        public FleetProfile ReadProfile() => new();
        public bool ApplyProfile(FleetProfile profile) => false;
    }

    private string Serve(IAgentHost host)
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        _listeners.Add(listener);
        var api = new AgentApi(host, Token);
        new Thread(() =>
        {
            while (listener.IsListening)
            {
                try { api.TryHandle(listener.GetContext()); } catch { break; }
            }
        }) { IsBackground = true }.Start();
        return $"http://localhost:{port}{AgentApi.Prefix}service/restart";
    }

    private Task<HttpResponseMessage> Post(string url, string? token = Token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent("") };
        request.Headers.Add("X-DeviceMaster-Reason", "fleet hub self-heal");
        if (token is not null)
        {
            request.Headers.Authorization = new("Bearer", token);
        }

        return _client.SendAsync(request);
    }

    [Fact]
    public async Task ALinuxAgentHandsTheRestartToItsHost()
    {
        var host = new Host("host restart helper");
        var response = await Post(Serve(host));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("fleet hub self-heal", host.Reason);
    }

    [Fact]
    public async Task WithoutAHelperItAnswers501() =>
        Assert.Equal(HttpStatusCode.NotImplemented, (await Post(Serve(new WindowsHost()))).StatusCode);

    [Fact]
    public async Task ItNeedsTheToken()
    {
        var host = new Host("host restart helper");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(Serve(host), token: null)).StatusCode);
        Assert.Null(host.Reason);
    }

    public void Dispose()
    {
        foreach (var l in _listeners)
        {
            l.Close();
        }

        _client.Dispose();
    }
}
