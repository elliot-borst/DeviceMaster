using System.Net.Sockets;
using System.Text.Json;

namespace DeviceMaster.Control;

/// <summary>How a watched machine (or peer hub) looks to self-heal (#177).</summary>
public enum HealState
{
    /// <summary>It answers (or hasn't been silent long enough to judge).</summary>
    Healthy,

    /// <summary>Silent, and its host doesn't answer either: off or off the network, not frozen.</summary>
    Unreachable,

    /// <summary>Silent for <see cref="SelfHealPolicy.FrozenAfter"/> while its host still answers on the tailnet.</summary>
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
/// <param name="LastAnswerUtc">When its agent (or hub) last answered; null = not since this hub started watching.</param>
/// <param name="WatchingSinceUtc">When this hub started watching (a never-seen machine is silent since then).</param>
/// <param name="HostReachable">Whether its host answers on the tailnet; null = not checked yet.</param>
/// <param name="CanRestart">Whether a remote restart path exists (a Linux host with the restart helper in reach).</param>
/// <param name="IsWindows">A Windows machine: the hub can't restart its app; the app's own watchdogs do.</param>
public sealed record HealInput(DateTime NowUtc, DateTime? LastAnswerUtc, DateTime WatchingSinceUtc, bool? HostReachable, bool CanRestart, bool IsWindows);

public sealed record HealDecision(HealState State, HealAction Action, string Text);

/// <summary>
/// Self-heal's decision (#177), pure for tests. A machine whose agent hasn't answered for 3 minutes while its
/// host still answers on the tailnet is frozen. The active hub restarts a frozen Linux agent (or hub) through
/// its host's restart helper at most every 10 minutes; after 3 attempts it alerts once and backs off to one
/// try every 6 hours. A frozen Windows app can't be restarted from outside: its own watchdogs restart it, and
/// the hub only notes it.
/// </summary>
public static class SelfHealPolicy
{
    public static readonly TimeSpan FrozenAfter = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan BackOff = TimeSpan.FromHours(6);
    public const int MaxAttempts = 3;

    public static HealDecision Decide(HealInput input, HealHistory history)
    {
        var silent = input.NowUtc - (input.LastAnswerUtc ?? input.WatchingSinceUtc);
        if (silent < FrozenAfter)
        {
            return new(HealState.Healthy, HealAction.None, "");
        }

        if (input.HostReachable != true)
        {
            return new(HealState.Unreachable, HealAction.None, "");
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

/// <summary>
/// "Does the host still answer on the tailnet?" (#177): a TCP connect to a few ports. A completed connect OR an
/// active refusal (RST) both prove the host is up; only silence (timeout, no route) means it isn't. The agent's
/// own port is tried first: a frozen process's socket still completes the handshake, and a stopped agent's
/// closed port is refused. SSH (22) is the fallback.
/// </summary>
public static class HostProbe
{
    /// <summary>Per port. Windows takes about 2 s to report a refused connect (it retries), so a little more.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    /// <summary>The ports to try for an agent at <paramref name="agentUrl"/>: its own port, then SSH.</summary>
    public static IReadOnlyList<int> PortsFor(string agentUrl) =>
        Uri.TryCreate(agentUrl, UriKind.Absolute, out var uri) ? new[] { uri.Port, 22 }.Distinct().ToList() : [22];

    public static async Task<bool> ReachableAsync(string host, IEnumerable<int> ports, TimeSpan timeout, CancellationToken token)
    {
        foreach (var port in ports)
        {
            using var client = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(timeout);
            try
            {
                await client.ConnectAsync(host, port, cts.Token);
                return true;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
            {
                return true; // the host's own stack said no: it's there
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
            {
                if (token.IsCancellationRequested)
                {
                    throw;
                }
            }
        }

        return false;
    }
}

/// <summary>What a peer hub looks like to self-heal: from the failover heartbeats.</summary>
/// <param name="Name">The peer hub.</param>
/// <param name="LastOkUtc">When it last answered a heartbeat; null = not since this hub started.</param>
/// <param name="LocalAgent">The agent on the same host, as the peer last advertised it (null = unknown).</param>
/// <param name="CanRestartAgent">The peer can restart that agent through its host's restart helper.</param>
public sealed record PeerHealthView(string Name, DateTime? LastOkUtc, string? LocalAgent, bool CanRestartAgent);

/// <summary>The failover group as self-heal needs it (implemented by <see cref="HubFailover"/>).</summary>
public interface IHealPeers
{
    IReadOnlyList<PeerHealthView> PeerHealth();

    /// <summary>Asks a peer hub to restart the agent on its own host. True when it took the request.</summary>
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
    private static readonly TimeSpan ProbeEvery = TimeSpan.FromSeconds(60);

    private readonly HubConfig _config;
    private readonly Action<string>? _log;
    private readonly DateTime _since;
    private readonly object _gate = new();
    private readonly Dictionary<string, HealHistory> _history = [];
    private readonly Dictionary<string, (DateTime At, bool Up)> _probes = [];
    private readonly Dictionary<string, string> _status = [];
    private readonly Dictionary<string, string> _peerAgents = []; // peer hub -> agent on its host (last advertised)

    public SelfHealer(HubConfig config, Action<string>? log, DateTime? sinceUtc = null)
    {
        _config = config;
        _log = log;
        _since = sinceUtc ?? DateTime.UtcNow;
    }

    /// <summary>The failover group (null = a lone hub: only its own machines).</summary>
    public IHealPeers? Peers { get; set; }

    /// <summary>Probe override for tests: (host, ports) → reachable.</summary>
    public Func<string, IReadOnlyList<int>, Task<bool>>? Probe { get; set; }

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

        // in parallel: a host probe can take seconds and must not hold up the others (or the poll round)
        await Task.WhenAll(machines.Select(m => HealMachine(m, peers, audit, nowUtc, token))
            .Concat(peers.Select(p => HealPeerHub(p, machines, forward, audit, nowUtc))));
    }

    private async Task HealMachine(MachineSnapshot m, IReadOnlyList<PeerHealthView> peers, Action<string, string> audit, DateTime now, CancellationToken token)
    {
        var silentLongEnough = now - (m.LastSeenUtc ?? _since) >= SelfHealPolicy.FrozenAfter;
        bool? reachable = silentLongEnough ? await ProbeHost(m.Name, m.Url, now, token) : null;
        var isWindows = m.Status?.Capabilities.Platform is { } platform && platform.StartsWith("Windows", StringComparison.OrdinalIgnoreCase);

        // the restart path: this hub's own host, or the peer hub that shares the machine's host
        var local = _config.LocalAgent == m.Name && _config.RestartRequestDir is { Length: > 0 } dir && Directory.Exists(dir);
        var viaPeer = local ? null : peers.FirstOrDefault(p => p.LocalAgent == m.Name && p.CanRestartAgent
                                                             && p.LastOkUtc is { } ok && now - ok < SelfHealPolicy.FrozenAfter);
        var input = new HealInput(now, m.LastSeenUtc, _since, reachable, local || viaPeer is not null, isWindows);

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
        Action<string, string> audit, DateTime now)
    {
        string? agentName;
        lock (_gate)
        {
            agentName = _peerAgents.GetValueOrDefault(p.Name);
        }

        // its host answers when the agent beside it does; the restart goes through that agent (Linux only)
        var agent = agentName is null ? null : machines.FirstOrDefault(x => x.Name == agentName);
        var isWindows = agent?.Status?.Capabilities.Platform is { } platform && platform.StartsWith("Windows", StringComparison.OrdinalIgnoreCase);
        var input = new HealInput(now, p.LastOkUtc, _since, agent is null ? null : agent.Online, agent is { Online: true } && !isWindows, isWindows);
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
                Event(audit, $"{what} answers again");
            }

            return;
        }

        var text = decision.Text;
        var minutes = (int)(now - (input.LastAnswerUtc ?? _since)).TotalMinutes;
        switch (decision.Action)
        {
            case HealAction.Note:
                Event(audit, $"{what} is {decision.Text}");
                break;
            case HealAction.Alert:
                _log?.Invoke($"fleet hub: ALERT: self-heal: {what} is {decision.Text}");
                Event(audit, $"ALERT: {what} is {decision.Text}");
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

                Event(audit, sent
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

    private void Event(Action<string, string> audit, string what)
    {
        _log?.Invoke($"fleet hub: self-heal: {what}");
        try
        {
            audit(AuditName, what);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Invoke($"fleet hub: self-heal: audit write failed ({ex.Message})");
        }
    }

    private async Task<bool> ProbeHost(string name, string url, DateTime now, CancellationToken token)
    {
        lock (_gate)
        {
            if (_probes.TryGetValue(name, out var last) && now - last.At < ProbeEvery)
            {
                return last.Up;
            }
        }

        var up = false;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var ports = HostProbe.PortsFor(url);
            up = Probe is { } probe ? await probe(uri.Host, ports) : await HostProbe.ReachableAsync(uri.Host, ports, HostProbe.Timeout, token);
        }

        lock (_gate)
        {
            _probes[name] = (now, up);
        }

        return up;
    }

    /// <summary>Self-heal events from the fleet audit log (newest first), for the Servers page.</summary>
    public static IReadOnlyList<HealEvent> EventsFrom(IEnumerable<string> auditLines, int count)
    {
        var events = new List<HealEvent>();
        foreach (var line in auditLines)
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("who", out var who) && who.GetString() == AuditName
                    && root.TryGetProperty("what", out var what) && root.TryGetProperty("at", out var at) && at.TryGetDateTime(out var when))
                {
                    events.Add(new HealEvent(when, what.GetString() ?? ""));
                    if (events.Count >= count)
                    {
                        break;
                    }
                }
            }
            catch (JsonException)
            {
                // a torn line: skip it
            }
        }

        return events;
    }
}
