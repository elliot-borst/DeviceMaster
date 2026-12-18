using System.Net.Sockets;

namespace DeviceMaster.Control;

/// <summary>How a watched machine (or peer hub) looks to self-heal (#177).</summary>
public enum HealState
{
    /// <summary>It answers, or hasn't been silent long enough to judge.</summary>
    Healthy,

    /// <summary>Silent, but its port doesn't take connections (stopped, or the host is off or out of reach): not frozen.</summary>
    NotListening,

    /// <summary>Silent at the transport level for <see cref="SelfHealPolicy.FrozenAfter"/> while its port still accepts connections.</summary>
    Frozen,
}

/// <summary>What the active hub does about it this round.</summary>
public enum HealAction
{
    None,

    /// <summary>Frozen but nothing to do from here (Windows, or no restart path): say so once in the audit.</summary>
    Note,

    /// <summary>Ask its host to restart it.</summary>
    Restart,

    /// <summary>Restarts didn't help: alert once (audit + log), then retry only on the long back-off.</summary>
    Alert,
}

/// <summary>Self-heal's memory of one freeze: reset when the machine answers again.</summary>
public sealed record HealHistory(int Attempts = 0, DateTime? LastAttemptUtc = null, bool Noted = false, bool Alerted = false)
{
    /// <summary>The history after acting on <paramref name="action"/> at <paramref name="nowUtc"/>.</summary>
    public HealHistory After(HealAction action, DateTime nowUtc) => action switch
    {
        HealAction.Restart => this with { Attempts = Attempts + 1, LastAttemptUtc = nowUtc },
        HealAction.Note => this with { Noted = true },
        HealAction.Alert => this with { Alerted = true },
        _ => this,
    };

    public bool Any => Attempts > 0 || Noted || Alerted;
}

/// <summary>The facts self-heal decides on for one machine or peer hub.</summary>
/// <param name="NowUtc">Now.</param>
/// <param name="SilentSinceUtc">
/// Since when it has been silent at the TRANSPORT level (no HTTP response at all); null = not silent. Any HTTP
/// answer, even a 401 or a 500 or unreadable JSON, means the process is alive and resets this.
/// </param>
/// <param name="StillListening">
/// Whether its own port still accepts a TCP connection: a frozen process's socket does, a stopped one is refused,
/// an unreachable host is silent. Null = not probed yet.
/// </param>
/// <param name="CanRestart">Whether a remote restart path exists (a Linux host with the restart helper in reach).</param>
/// <param name="IsWindows">A Windows machine: the hub can't restart its app; the app's own watchdogs do.</param>
public sealed record HealInput(DateTime NowUtc, DateTime? SilentSinceUtc, bool? StillListening, bool CanRestart, bool IsWindows)
{
    public TimeSpan Silent => SilentSinceUtc is { } since ? NowUtc - since : TimeSpan.Zero;
}

public sealed record HealDecision(HealState State, HealAction Action, string Text);

/// <summary>
/// Self-heal's decision (#177), pure for tests. A machine (or hub) is frozen when it has given no HTTP answer at
/// all for 3 minutes while its own port still accepts connections: the process is there but stuck. A refused or
/// silent port is a stopped service or an unreachable host, never frozen. The active hub restarts a frozen Linux
/// agent (or hub) through its host's restart helper at most every 10 minutes; after 3 attempts it alerts once and
/// backs off to one try every 6 hours. A frozen Windows app can't be restarted from outside: its own watchdogs
/// restart it, and the hub only notes it.
/// </summary>
public static class SelfHealPolicy
{
    public static readonly TimeSpan FrozenAfter = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan BackOff = TimeSpan.FromHours(6);
    public const int MaxAttempts = 3;

    public static HealDecision Decide(HealInput input, HealHistory history)
    {
        var silent = input.Silent;
        if (silent < FrozenAfter)
        {
            return new(HealState.Healthy, HealAction.None, "");
        }

        if (input.StillListening != true)
        {
            return new(HealState.NotListening, HealAction.None, "");
        }

        var minutes = (int)silent.TotalMinutes;
        if (input.IsWindows || !input.CanRestart)
        {
            var why = input.IsWindows
                ? $"frozen {minutes} min — its local watchdog will restart it"
                : $"frozen {minutes} min — no remote restart path here; its local watchdog restarts it";
            return new(HealState.Frozen, history.Noted ? HealAction.None : HealAction.Note, why);
        }

        var since = history.LastAttemptUtc is { } last ? input.NowUtc - last : TimeSpan.MaxValue;
        if (history.Attempts >= MaxAttempts)
        {
            if (!history.Alerted)
            {
                return new(HealState.Frozen, HealAction.Alert, $"frozen {minutes} min — still frozen after {history.Attempts} restarts");
            }

            return since >= BackOff
                ? new(HealState.Frozen, HealAction.Restart, $"frozen {minutes} min — retrying after the back-off (restart {history.Attempts + 1})")
                : new(HealState.Frozen, HealAction.None, $"frozen {minutes} min — {history.Attempts} restarts didn't help; next try in {(int)Math.Ceiling((BackOff - since).TotalMinutes)} min");
        }

        if (since < MinInterval)
        {
            return new(HealState.Frozen, HealAction.None, $"frozen {minutes} min — restart requested ({history.Attempts}/{MaxAttempts}), waiting");
        }

        return new(HealState.Frozen, HealAction.Restart, $"frozen {minutes} min — restarting ({history.Attempts + 1}/{MaxAttempts})");
    }
}

/// <summary>What one TCP connect to a port shows.</summary>
public enum PortProbe
{
    /// <summary>The connection was accepted: something is listening (a frozen process's socket still accepts).</summary>
    Accepted,

    /// <summary>Actively refused: the host is up but nothing listens there (the service is stopped).</summary>
    Refused,

    /// <summary>No answer in time, or no route: the host is off, out of reach, or a firewall drops it.</summary>
    Silent,
}

/// <summary>
/// "Is the process still there?" (#177): one TCP connect to the service's own port. Only an accepted connection that
/// then gives no HTTP answer counts as frozen; a refusal is a stopped service and silence an unreachable host, and
/// self-heal leaves both alone (a restart would also restart the other services on that host).
/// </summary>
public static class HostProbe
{
    /// <summary>Windows takes about 2 s to report a refused connect (it retries), so a little more.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    public static async Task<PortProbe> ProbeAsync(string host, int port, TimeSpan timeout, CancellationToken token)
    {
        using var client = new TcpClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(timeout);
        try
        {
            await client.ConnectAsync(host, port, cts.Token);
            return PortProbe.Accepted;
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
        {
            return PortProbe.Refused;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException && !token.IsCancellationRequested)
        {
            return PortProbe.Silent;
        }
    }
}

/// <summary>What a peer hub looks like to self-heal: from the failover heartbeats.</summary>
/// <param name="Name">The peer hub.</param>
/// <param name="Url">Its peer API URL (its port is the one probed).</param>
/// <param name="LastOkUtc">When it last answered a heartbeat; null = not since this hub started.</param>
/// <param name="SilentSinceUtc">Since when it gave no HTTP answer at all (a 401 from a token mismatch is an answer); null = not silent.</param>
/// <param name="LocalAgent">The agent on the same host, as the peer last advertised it (null = unknown).</param>
/// <param name="CanRestartAgent">The peer can restart that agent through its host's restart helper.</param>
public sealed record PeerHealthView(string Name, string Url, DateTime? LastOkUtc, DateTime? SilentSinceUtc, string? LocalAgent, bool CanRestartAgent);

/// <summary>The failover group as self-heal needs it (implemented by <see cref="HubFailover"/>).</summary>
public interface IHealPeers
{
    IReadOnlyList<PeerHealthView> PeerHealth();

    /// <summary>Asks a peer hub to restart the agent on its host. True when it took the request.</summary>
    Task<bool> RestartPeerAgentAsync(string peer, string reason);
}

/// <summary>One self-heal event for the Servers page (it is also in the fleet audit log, as "self-heal").</summary>
public sealed record HealEvent(DateTime AtUtc, string What);

/// <summary>
/// The active hub's self-heal round (#177), run after every poll round by <see cref="FleetHub"/>. For every
/// machine and peer hub it gathers the facts, asks <see cref="SelfHealPolicy"/>, and acts: a frozen Linux agent
/// is restarted through the restart helper of its host — directly when this hub runs there
/// (<see cref="HubConfig.RestartRequestDir"/>), else through the peer hub that does; a frozen peer hub is
/// restarted through the agent on its host (<c>POST /api/v1/service/restart</c>). Every action is audited as
/// "self-heal" and shown on the Servers page.
/// </summary>
public sealed class SelfHealer
{
    public const string AuditName = "self-heal";
    private const int KeptEvents = 20;
    private static readonly TimeSpan ProbeEvery = TimeSpan.FromSeconds(60);

    private readonly HubConfig _config;
    private readonly Action<string>? _log;
    private readonly object _gate = new();
    private readonly Dictionary<string, HealHistory> _history = [];
    private readonly Dictionary<string, (DateTime At, PortProbe Result)> _probes = [];
    private readonly Dictionary<string, string> _status = [];
    private readonly Dictionary<string, string> _peerAgents = []; // peer hub -> agent on its host (last advertised)
    private readonly LinkedList<HealEvent> _events = new();

    public SelfHealer(HubConfig config, Action<string>? log)
    {
        _config = config;
        _log = log;
    }

    /// <summary>The failover group (null = a lone hub: only its own machines).</summary>
    public IHealPeers? Peers { get; set; }

    /// <summary>Probe override for tests: (host, port) → what a connect shows.</summary>
    public Func<string, int, Task<PortProbe>>? Probe { get; set; }

    /// <summary>What self-heal says about a machine right now ("frozen 4 min — restarting (1/3)"); null = nothing.</summary>
    public string? StatusOf(string subject)
    {
        lock (_gate)
        {
            return _status.GetValueOrDefault(subject);
        }
    }

    /// <summary>Every current self-heal remark (machines and "hub X"), for the Servers page.</summary>
    public IReadOnlyDictionary<string, string> Current
    {
        get
        {
            lock (_gate)
            {
                return new Dictionary<string, string>(_status);
            }
        }
    }

    /// <summary>This hub's recent self-heal events, newest first (kept in memory; the audit log has the full history).</summary>
    public IReadOnlyList<HealEvent> Events
    {
        get
        {
            lock (_gate)
            {
                return _events.ToList();
            }
        }
    }

    /// <summary>Forgets every freeze and remark: this hub stopped being the active one, so its view isn't the one acted on.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _history.Clear();
            _status.Clear();
            _probes.Clear();
        }
    }

    /// <summary>
    /// One round. <paramref name="machines"/> are the hub's snapshots; <paramref name="forward"/> sends an agent
    /// API request (the hub's <see cref="FleetHub.ForwardAsync"/>); <paramref name="audit"/> records an event.
    /// </summary>
    public async Task RoundAsync(IReadOnlyList<MachineSnapshot> machines, Func<string, HttpMethod, string, Task<(int Status, string Body)>> forward,
        Action<string, string> audit, DateTime nowUtc, CancellationToken token)
    {
        var peers = Peers?.PeerHealth() ?? [];
        lock (_gate)
        {
            foreach (var p in peers.Where(p => p.LocalAgent is { Length: > 0 }))
            {
                _peerAgents[p.Name] = p.LocalAgent!;
            }
        }

        // in parallel: a probe can take seconds and must not hold up the others (or the poll round)
        await Task.WhenAll(machines.Select(m => HealMachine(m, peers, audit, nowUtc, token))
            .Concat(peers.Select(p => HealPeerHub(p, machines, forward, audit, nowUtc, token))));
    }

    private static bool IsWindows(MachineSnapshot? m) =>
        m?.Status?.Capabilities.Platform is { } platform && platform.StartsWith("Windows", StringComparison.OrdinalIgnoreCase);

    private async Task HealMachine(MachineSnapshot m, IReadOnlyList<PeerHealthView> peers, Action<string, string> audit, DateTime now, CancellationToken token)
    {
        // transport silence only: an agent that answers 401 (token mismatch), 500 or bad JSON is alive
        var silentLongEnough = m.SilentSinceUtc is { } since && now - since >= SelfHealPolicy.FrozenAfter;
        bool? listening = silentLongEnough ? await ProbePort(m.Name, m.Url, now, token) == PortProbe.Accepted : null;

        // the restart path: this hub's own host, or the peer hub that shares the machine's host
        var local = _config.LocalAgent == m.Name && _config.RestartRequestDir is { Length: > 0 } dir && Directory.Exists(dir);
        var viaPeer = local ? null : peers.FirstOrDefault(p => p.LocalAgent == m.Name && p.CanRestartAgent
                                                             && p.LastOkUtc is { } ok && now - ok < SelfHealPolicy.FrozenAfter);
        var input = new HealInput(now, m.SilentSinceUtc, listening, local || viaPeer is not null, IsWindows(m));

        await Apply(m.Name, $"{m.Name}'s agent", input, now, audit, async reason =>
        {
            if (local)
            {
                return RestartRequest.Write(_config.RestartRequestDir!, reason);
            }

            return viaPeer is not null && Peers is { } group && await group.RestartPeerAgentAsync(viaPeer.Name, reason);
        });
    }

    private async Task HealPeerHub(PeerHealthView p, IReadOnlyList<MachineSnapshot> machines, Func<string, HttpMethod, string, Task<(int Status, string Body)>> forward,
        Action<string, string> audit, DateTime now, CancellationToken token)
    {
        string? agentName;
        lock (_gate)
        {
            agentName = _peerAgents.GetValueOrDefault(p.Name);
        }

        // Frozen only when the heartbeats got no HTTP answer at all (a 401 from a token mismatch is an answer) AND the
        // peer's own port still accepts connections. A stopped hub refuses; a split or a host that is down is silent:
        // neither is healed, so two hubs that can't see each other never restart each other's hosts.
        var agent = agentName is null ? null : machines.FirstOrDefault(x => x.Name == agentName);
        var silentLongEnough = p.SilentSinceUtc is { } since && now - since >= SelfHealPolicy.FrozenAfter;
        bool? listening = silentLongEnough ? await ProbePort("hub " + p.Name, p.Url, now, token) == PortProbe.Accepted : null;
        var input = new HealInput(now, p.SilentSinceUtc, listening, agent is { Online: true } && !IsWindows(agent), IsWindows(agent));
        await Apply("hub " + p.Name, $"hub {p.Name}", input, now, audit, async reason =>
        {
            var (status, _) = await forward(agent!.Name, HttpMethod.Post, "service/restart");
            return status is >= 200 and < 300;
        });
    }

    private async Task Apply(string key, string what, HealInput input, DateTime now, Action<string, string> audit, Func<string, Task<bool>> restart)
    {
        HealHistory history;
        lock (_gate)
        {
            history = _history.GetValueOrDefault(key) ?? new HealHistory();
        }

        var decision = SelfHealPolicy.Decide(input, history);
        if (decision.State != HealState.Frozen)
        {
            lock (_gate)
            {
                _status.Remove(key);
                _history.Remove(key);
            }

            if (history.Any && decision.State == HealState.Healthy)
            {
                Event(audit, now, $"{what} answers again");
            }

            return;
        }

        var text = decision.Text;
        var minutes = (int)input.Silent.TotalMinutes;
        switch (decision.Action)
        {
            case HealAction.Note:
                Event(audit, now, $"{what} is {decision.Text}");
                break;
            case HealAction.Alert:
                _log?.Invoke($"fleet hub: ALERT: self-heal: {what} is {decision.Text}");
                Event(audit, now, $"ALERT: {what} is {decision.Text}");
                break;
            case HealAction.Restart:
                bool sent;
                try
                {
                    sent = await restart($"self-heal: {what} frozen {minutes} min");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or TaskCanceledException)
                {
                    sent = false;
                }

                Event(audit, now, sent
                    ? $"restarted {what} (frozen {minutes} min, attempt {history.Attempts + 1})"
                    : $"could not restart {what} (frozen {minutes} min, attempt {history.Attempts + 1}): its restart path didn't take the request");
                text = sent ? $"frozen {minutes} min — restart requested ({history.Attempts + 1}/{SelfHealPolicy.MaxAttempts})"
                    : $"frozen {minutes} min — restart failed ({history.Attempts + 1}/{SelfHealPolicy.MaxAttempts})";
                break;
        }

        lock (_gate)
        {
            _history[key] = history.After(decision.Action, now);
            _status[key] = text;
        }
    }

    private void Event(Action<string, string> audit, DateTime now, string what)
    {
        _log?.Invoke($"fleet hub: self-heal: {what}");
        lock (_gate)
        {
            _events.AddFirst(new HealEvent(now, what));
            while (_events.Count > KeptEvents)
            {
                _events.RemoveLast();
            }
        }

        try
        {
            audit(AuditName, what);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Invoke($"fleet hub: self-heal: audit write failed ({ex.Message})");
        }
    }

    private async Task<PortProbe> ProbePort(string key, string url, DateTime now, CancellationToken token)
    {
        lock (_gate)
        {
            if (_probes.TryGetValue(key, out var last) && now - last.At < ProbeEvery)
            {
                return last.Result;
            }
        }

        var result = PortProbe.Silent;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            result = Probe is { } probe ? await probe(uri.Host, uri.Port) : await HostProbe.ProbeAsync(uri.Host, uri.Port, HostProbe.Timeout, token);
        }

        lock (_gate)
        {
            _probes[key] = (now, result);
        }

        return result;
    }
}
