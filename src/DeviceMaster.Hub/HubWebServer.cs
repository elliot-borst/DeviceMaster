using System.Net;
using System.Text;
using System.Text.Json;
using DeviceMaster.Control;

namespace DeviceMaster.Hub;

/// <summary>
/// The fleet hub's web front (#33 phase 3): the Servers overview at one address, plus the JSON the
/// Windows app's Servers page reads. Binds localhost by default — <c>tailscale serve</c> on the
/// hub's sidecar puts it at <c>https://devicemaster.&lt;tailnet&gt;.ts.net/</c>. Read-only in phase 3.
/// <list type="bullet">
/// <item><c>GET /api/fleet/machines</c> — one summary per machine (the Servers list)</item>
/// <item><c>GET /api/fleet/machines/{name}</c> — that machine's summary and full status</item>
/// </list>
/// </summary>
public sealed class HubWebServer : IDisposable
{
    private readonly FleetHub _hub;
    private HttpListener _listener = new();
    private readonly IReadOnlyList<string> _hosts;
    private readonly int _port;
    private readonly Action<string> _log;
    private readonly Thread _thread;

    // failover group (#68): the peer API on its own port (peer token required), and forwarding of
    // users' writes to the active hub while this one is standby
    private readonly HubFailover? _failover;
    private readonly HttpListener? _peerListener;
    private readonly Thread? _peerThread;

    /// <summary>Only connections from these addresses are served (null = anyone who can reach the port).</summary>
    private readonly HashSet<IPAddress>? _allowedClients;

    /// <summary>Bearer tokens that count as a user for writes (#83: agents, scheduled jobs).</summary>
    private readonly HubAutomations? _automations;

    /// <summary>The operator token a human's dashboard writes must carry (#145); null = none configured (tests).</summary>
    private readonly HubOperatorToken? _operator;

    /// <summary>Accept the serve-provided Tailscale login as a write identity (#170); see HubConfig.TrustTailscaleIdentity.</summary>
    private readonly bool _trustTailscaleIdentity;

    public HubWebServer(FleetHub hub, int port, Action<string> log, IReadOnlyList<string> binds, HubFailover? failover = null, int peerPort = 0,
        HubAutomations? automations = null, HubOperatorToken? operatorToken = null, bool trustTailscaleIdentity = false)
    {
        _trustTailscaleIdentity = trustTailscaleIdentity;
        _hub = hub;
        _log = log;
        _failover = failover;
        _automations = automations;
        _operator = operatorToken;
        if (failover is { HasPeers: true } && peerPort > 0)
        {
            _peerListener = new HttpListener();
            _peerListener.Prefixes.Add($"http://+:{peerPort}/"); // any address: every request must carry the peer token
            _peerThread = new Thread(() => Run(_peerListener, fromPeer: true)) { IsBackground = true, Name = "hub peer web" };
        }

        var hosts = binds.Count > 0 ? binds : ["127.0.0.1"];
        _hosts = hosts;
        _port = port;

        // A host-specific prefix makes HttpListener reject every request whose Host header differs
        // — and tailscale serve forwards the public name (devicemaster.<tailnet>.ts.net). So accept
        // any Host, and enforce --bind by the client address instead: with the default 127.0.0.1
        // only serve (same machine/namespace) is answered, never the tailnet or LAN directly.
        // On Windows a "+" prefix needs the app elevated, which it normally is (#68 step 4).
        _listener.Prefixes.Add($"http://+:{port}/");
        _allowedClients = hosts.Any(h => h is "+" or "*" or "0.0.0.0")
            ? null
            : hosts.Select(h => h == "localhost" ? IPAddress.Loopback : IPAddress.Parse(h)).ToHashSet();

        _thread = new Thread(() => Run(_listener, fromPeer: false)) { IsBackground = true, Name = "hub web" };
    }

    /// <summary>Whether a client may be served under the --bind rule (loopback binds admit any loopback client).</summary>
    public static bool ClientAllowed(IPAddress client, IReadOnlySet<IPAddress>? allowed) =>
        allowed is null
        || allowed.Contains(client)
        || (IPAddress.IsLoopback(client) && allowed.Any(IPAddress.IsLoopback));

    public void Start()
    {
        try
        {
            _listener.Start();
        }
        catch (HttpListenerException ex) when (OperatingSystem.IsWindows() && ex.ErrorCode == 5)
        {
            // Not elevated (a test run, or the app started without admin): Windows only lets admins
            // listen on "+". Fall back to the bind hosts themselves — local callers still work; a
            // tailscale serve in front may then need the matching Host (the elevated app never hits this).
            _listener = new HttpListener();
            foreach (var host in _hosts.Where(h => h is not ("+" or "*" or "0.0.0.0")).DefaultIfEmpty("127.0.0.1"))
            {
                _listener.Prefixes.Add($"http://{(host == "localhost" ? "127.0.0.1" : host)}:{_port}/");
            }

            _listener.Start();
            _log("fleet hub web: not elevated — listening on the bind address only (http://+ needs admin on Windows)");
        }

        _thread.Start();
        if (_peerListener is not null)
        {
            _peerListener.Start();
            _peerThread!.Start();
            _log($"fleet hub peer API on {string.Join(", ", _peerListener.Prefixes)} (peer token required)");
        }

        _log($"fleet hub web on {string.Join(", ", _listener.Prefixes)} (page /, data /api/fleet/machines)");
    }

    private void Run(HttpListener listener, bool fromPeer)
    {
        while (listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = listener.GetContext();
            }
            catch
            {
                break;
            }

            try
            {
                Handle(ctx, fromPeer);
            }
            catch (Exception ex)
            {
                _log($"hub web: {ctx.Request.Url?.AbsolutePath} failed: {ex.Message}");
                try
                {
                    ctx.Response.StatusCode = 500;
                    ctx.Response.Close();
                }
                catch
                {
                    // client gone
                }
            }
        }
    }

    private void Handle(HttpListenerContext ctx, bool fromPeer)
    {
        var path = ctx.Request.Url?.AbsolutePath ?? "/";
        if (AgentApi.LengthRequired(ctx.Request.HttpMethod, ctx.Request.Headers["Content-Length"], ctx.Request.Headers["Transfer-Encoding"]))
        {
            // #49: on Linux the listener has already answered 411 yet still hands the request over, so a bare
            // `curl -X POST .../update` would act. Never act on it (no log line: this runs before any auth check).
            try
            {
                Send(ctx, 411, "text/plain; charset=utf-8", "Content-Length required");
            }
            catch (ObjectDisposedException)
            {
                // the listener already sent its own 411
            }

            return;
        }

        if (fromPeer)
        {
            if (_failover is null || !_failover.Authorized(ctx.Request.Headers["Authorization"]))
            {
                Send(ctx, 401, "text/plain; charset=utf-8", "peer token required");
                return;
            }

            if (path.StartsWith("/api/hub/v1/", StringComparison.Ordinal))
            {
                HandlePeerApi(ctx, path["/api/hub/v1/".Length..]);
                return;
            }

            if (IsWrite(ctx.Request.HttpMethod, path) && !_failover.IsActive)
            {
                // forwarded by a standby that thought this hub was active: never forward again
                Json(ctx, 503, new { ok = false, error = "this hub is not the active one any more — try again in a moment" });
                return;
            }
        }
        else if (!ClientAllowed(ctx.Request.RemoteEndPoint.Address, _allowedClients))
        {
            Send(ctx, 403, "text/plain; charset=utf-8", "forbidden");
            return;
        }
        else if (_failover is { IsActive: false } standby && IsWrite(ctx.Request.HttpMethod, path))
        {
            // standby: the active hub makes every change, so its state, pushes and audit stay the only ones.
            // Authorise here (the direct-client entry point) before forwarding — the active trusts the
            // forwarded user because the peer token authenticates the hop (#145).
            if (WriteUser(ctx, fromPeer: false) is not { } forwardUser)
            {
                WriteAuthRequired(ctx);
                return;
            }

            string body;
            using (var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
            {
                body = reader.ReadToEnd();
            }

            var (status, type, answer) = standby.ForwardToActiveAsync(ctx.Request.HttpMethod, ctx.Request.Url?.PathAndQuery ?? path, body, forwardUser)
                .GetAwaiter().GetResult();
            Send(ctx, status, type, answer);
            return;
        }
        else if (_failover is { IsActive: false } watcher && IsFleetRead(ctx.Request.HttpMethod, path))
        {
            // standby (#100): only the active hub knows whether each machine matches the fleet
            // settings, so read the list from it; its own (sync-less) view only if that fails
            var (status, type, answer) = watcher.ForwardToActiveAsync("GET", ctx.Request.Url?.PathAndQuery ?? path, null, User(ctx))
                .GetAwaiter().GetResult();
            if (status == 200)
            {
                Send(ctx, status, type, answer);
                return;
            }
        }

        if (path.StartsWith("/m/", StringComparison.Ordinal))
        {
            HandleMachinePage(ctx, path, fromPeer);
            return;
        }

        if (ctx.Request.HttpMethod == "PUT")
        {
            HandleWrite(ctx, path, fromPeer);
            return;
        }

        if (ctx.Request.HttpMethod == "POST" && path.StartsWith("/api/fleet/machines/", StringComparison.Ordinal) && path.EndsWith("/power", StringComparison.Ordinal))
        {
            HandlePower(ctx, Uri.UnescapeDataString(path["/api/fleet/machines/".Length..^"/power".Length]), fromPeer);
            return;
        }

        if (ctx.Request.HttpMethod == "POST" && path.StartsWith("/api/fleet/machines/", StringComparison.Ordinal) && path.EndsWith("/os-update", StringComparison.Ordinal))
        {
            HandleOsUpdate(ctx, Uri.UnescapeDataString(path["/api/fleet/machines/".Length..^"/os-update".Length]), fromPeer);
            return;
        }

        if (ctx.Request.HttpMethod == "POST" && path.StartsWith("/api/fleet/machines/", StringComparison.Ordinal) && path.EndsWith("/update", StringComparison.Ordinal))
        {
            HandleUpdate(ctx, Uri.UnescapeDataString(path["/api/fleet/machines/".Length..^"/update".Length]), fromPeer);
            return;
        }

        if (ctx.Request.HttpMethod != "GET")
        {
            Send(ctx, 405, "text/plain; charset=utf-8", "GET or PUT");
            return;
        }

        if (path == "/api/fleet/settings")
        {
            var state = _hub.Store?.State;
            Json(ctx, 200, new
            {
                writable = _hub.Store is not null,
                user = User(ctx),
                state,
                audit = _hub.Store?.RecentAudit(20) ?? [],
                failover = _failover is { HasPeers: true } f ? new { self = f.Self, role = f.Role.ToString(), hubs = f.Describe() } : null,
            });
            return;
        }

        var now = DateTime.UtcNow;
        if (path is "/" or "/index.html")
        {
            Send(ctx, 200, "text/html; charset=utf-8", DeviceMaster.Core.Lighting.ColorPalette.Inject(Page));
        }
        else if (path == "/api/fleet/machines")
        {
            Json(ctx, 200, _hub.Machines.Select(m => m.Summarize(now) with { CanWake = _hub.CanWake(m.Name) }));
        }
        else if (path is "/display" or "/display/")
        {
            Send(ctx, 200, "text/html; charset=utf-8", DeviceMaster.Core.Lighting.ColorPalette.Inject(HubDisplayPage.Html));
        }
        else if (path is "/screens" or "/screens/")
        {
            Send(ctx, 200, "text/html; charset=utf-8", HubScreensPage.Html); // fleet Screens (#202)
        }
        else if (path == "/api/fleet/home")
        {
            Json(ctx, 200, new { machines = _hub.Machines.Select(m => m.Summarize(now) with { CanWake = _hub.CanWake(m.Name) }), displays = _hub.Displays, sabnzbd = _hub.Sabnzbd, at = now });
        }
        else if (path == "/api/fleet/selfheal")
        {
            // self-heal (#177): what is frozen right now and the recent automatic heals (in memory; the audit log has them all)
            Json(ctx, 200, new { current = _hub.SelfHeal.Current, events = _hub.SelfHeal.Events });
        }
        else if (path == "/api/fleet/displays")
        {
            Json(ctx, 200, new { displays = _hub.Displays, fleetBlackout = _hub.FleetBlackout });
        }
        else if (path.StartsWith("/api/fleet/machines/", StringComparison.Ordinal)
                 && _hub.Machine(Uri.UnescapeDataString(path["/api/fleet/machines/".Length..])) is { } machine)
        {
            Json(ctx, 200, new { summary = machine.Summarize(now), status = machine.Status });
        }
        else
        {
            Send(ctx, 404, "text/plain; charset=utf-8", "not found");
        }
    }

    /// <summary>
    /// Phase 5: the full DeviceMaster page for one server at <c>/m/{name}/</c> — the same page each
    /// Linux agent serves itself, with its two data calls routed to that server's agent API:
    /// <c>status.json</c> ← <c>GET /api/v1/status</c>, <c>config.json</c> ← <c>GET/PATCH /api/v1/settings</c>.
    /// Changes need a signed-in tailnet user and are written to the fleet audit log.
    /// </summary>
    private void HandleMachinePage(HttpListenerContext ctx, string path, bool fromPeer = false)
    {
        var parts = path.Split('/', 4); // "", "m", name, rest
        var name = parts.Length > 2 ? Uri.UnescapeDataString(parts[2]) : "";
        if (!_hub.Knows(name))
        {
            Send(ctx, 404, "text/plain; charset=utf-8", "unknown server");
            return;
        }

        var rest = parts.Length > 3 ? parts[3] : null;
        var method = ctx.Request.HttpMethod;
        if (rest is null)
        {
            ctx.Response.Redirect($"/m/{parts[2]}/"); // the page's relative requests need the slash
            ctx.Response.Close();
            return;
        }

        switch ((method, rest))
        {
            case ("GET", "" or "index.html"):
                Send(ctx, 200, "text/html; charset=utf-8", DeviceMaster.Core.Lighting.ColorPalette.Inject(AgentDashboardPage.Html));
                return;

            case ("GET", "status.json"):
            {
                var (status, body) = _hub.ForwardAsync(name, HttpMethod.Get, "status").GetAwaiter().GetResult();
                if (status != 200)
                {
                    Send(ctx, status, "application/json; charset=utf-8", body);
                    return;
                }

                // the page reads enums as numbers (as the agents' own /status.json writes them)
                var parsed = JsonSerializer.Deserialize<ControlStatus>(body, AgentApi.Json);
                Send(ctx, 200, "application/json; charset=utf-8", JsonSerializer.Serialize(parsed));
                return;
            }

            case ("GET", "config.json"):
            {
                var (status, body) = _hub.ForwardAsync(name, HttpMethod.Get, "settings").GetAwaiter().GetResult();
                Send(ctx, status, "application/json; charset=utf-8", status == 200 ? $"{{\"Control\":{body}}}" : body);
                return;
            }

            case ("POST", "config.json"):
            {
                if (WriteUser(ctx, fromPeer) is not { } user)
                {
                    WriteAuthRequired(ctx);
                    return;
                }

                string patch;
                using (var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
                {
                    patch = reader.ReadToEnd();
                }

                var (status, body) = _hub.ForwardAsync(name, HttpMethod.Patch, "settings", patch).GetAwaiter().GetResult();
                if (status == 200 && _hub.Store is { } store)
                {
                    using var doc = JsonDocument.Parse(body);
                    var applied = doc.RootElement.TryGetProperty("applied", out var a) ? a.EnumerateArray().Select(x => x.GetString()).ToList() : [];
                    if (applied.Count > 0)
                    {
                        store.Audit(user, $"{name}: {string.Join(", ", applied)}");
                    }
                }

                Send(ctx, status, "application/json; charset=utf-8", body);
                return;
            }

            default:
                Send(ctx, 404, "text/plain; charset=utf-8", "not found");
                return;
        }
    }

    /// <summary>
    /// Power on/off/cancel for one server (#49): <c>POST /api/fleet/machines/{name}/power</c> with
    /// <c>{"action":"on|off|cancel"}</c>. Signed-in tailnet users only; always audited.
    /// </summary>
    private void HandlePower(HttpListenerContext ctx, string name, bool fromPeer = false)
    {
        if (WriteUser(ctx, fromPeer) is not { } user)
        {
            WriteAuthRequired(ctx);
            return;
        }

        if (!_hub.Knows(name))
        {
            Json(ctx, 404, new { error = "unknown server" });
            return;
        }

        string action;
        try
        {
            using var doc = JsonDocument.Parse(new StreamReader(ctx.Request.InputStream, Encoding.UTF8).ReadToEnd());
            action = doc.RootElement.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "";
        }
        catch (JsonException)
        {
            Json(ctx, 400, new { error = "invalid json" });
            return;
        }

        var (status, body) = _hub.PowerAsync(name, action, user).GetAwaiter().GetResult();
        _hub.Store?.Audit(user, $"{name}: power {action} → {(status is >= 200 and < 300 ? "sent" : $"failed ({status})")}");
        _log($"hub: {user} asked {name} to power {action} ({status})");
        Send(ctx, status, "application/json; charset=utf-8", body);
    }

    /// <summary>
    /// Update now for one machine (#110): <c>POST /api/fleet/machines/{name}/update</c> presses its
    /// Check for Updates button. Signed-in tailnet users (and automation tokens) only; always audited.
    /// </summary>
    private void HandleUpdate(HttpListenerContext ctx, string name, bool fromPeer = false)
    {
        if (WriteUser(ctx, fromPeer) is not { } user)
        {
            WriteAuthRequired(ctx);
            return;
        }

        if (!_hub.Knows(name))
        {
            Json(ctx, 404, new { error = "unknown server" });
            return;
        }

        var (status, body) = _hub.UpdateNowAsync(name).GetAwaiter().GetResult();
        _hub.Store?.Audit(user, $"{name}: update now → {(status is >= 200 and < 300 ? "started" : $"failed ({status})")}");
        _log($"hub: {user} asked {name} to update now ({status})");
        Send(ctx, status, "application/json; charset=utf-8", body);
    }

    /// <summary>
    /// Install OS updates on one machine (#193): <c>POST /api/fleet/machines/{name}/os-update</c>. Same rights as
    /// update now (operator token, automation token or a trusted tailnet login); always audited. Never restarts it.
    /// </summary>
    private void HandleOsUpdate(HttpListenerContext ctx, string name, bool fromPeer = false)
    {
        if (WriteUser(ctx, fromPeer) is not { } user)
        {
            WriteAuthRequired(ctx);
            return;
        }

        if (!_hub.Knows(name))
        {
            Json(ctx, 404, new { error = "unknown server" });
            return;
        }

        var (status, body) = _hub.OsUpdateAsync(name, user).GetAwaiter().GetResult();
        _hub.Store?.Audit(user, $"{name}: install OS updates → {(status is >= 200 and < 300 ? "started" : $"failed ({status})")}");
        _log($"hub: {user} asked {name} to install its OS updates ({status})");
        Send(ctx, status, "application/json; charset=utf-8", body);
    }

    /// <summary>Fleet machine lists a standby reads from the active hub (#100): only it computes InSync.</summary>
    public static bool IsFleetRead(string method, string path) =>
        method == "GET" && (path is "/api/fleet/machines" or "/api/fleet/home" or "/api/fleet/selfheal"
                            || (path.StartsWith("/api/fleet/machines/", StringComparison.Ordinal)
                                && path.IndexOf('/', "/api/fleet/machines/".Length) < 0));

    /// <summary>Requests that change something: they only ever run on the active hub (#68).</summary>
    public static bool IsWrite(string method, string path) =>
        method == "PUT"
        || (method == "POST" && path.StartsWith("/api/fleet/machines/", StringComparison.Ordinal)
            && (path.EndsWith("/power", StringComparison.Ordinal) || path.EndsWith("/update", StringComparison.Ordinal)
                || path.EndsWith("/os-update", StringComparison.Ordinal)))
        || (method == "POST" && path.StartsWith("/m/", StringComparison.Ordinal));

    /// <summary>
    /// The hub-to-hub API (#68), peer token only: <c>GET heartbeat</c> (name, priority, role, state
    /// version), <c>GET state</c> (fleet state + audit, for a hub taking over), <c>PUT state</c> (the
    /// active hub keeping a standby in step), <c>POST restart-agent</c> (self-heal, #177: the active hub found
    /// the agent on this hub's host frozen; this hub asks its host's restart helper to restart it).
    /// </summary>
    private void HandlePeerApi(HttpListenerContext ctx, string route)
    {
        var failover = _failover!;
        switch ((ctx.Request.HttpMethod, route))
        {
            case ("GET", "heartbeat"):
                Json(ctx, 200, failover.Heartbeat());
                return;
            case ("GET", "state"):
                if (failover.Export() is { } export)
                {
                    Json(ctx, 200, export);
                }
                else
                {
                    Json(ctx, 404, new { error = "no fleet state on this hub" });
                }

                return;
            case ("PUT", "state"):
            {
                HubStateTransfer? transfer;
                using (var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
                {
                    transfer = JsonSerializer.Deserialize<HubStateTransfer>(reader.ReadToEnd(), AgentApi.Json);
                }

                Json(ctx, 200, new { ok = true, taken = transfer is not null && failover.Accept(transfer) });
                return;
            }

            case ("POST", "restart-agent"):
            {
                string? reason = null;
                try
                {
                    using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                    using var doc = JsonDocument.Parse(reader.ReadToEnd());
                    if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String)
                    {
                        reason = r.GetString();
                    }
                }
                catch (JsonException)
                {
                    // no reason given: the default below
                }

                reason = reason is { Length: > 0 } ? reason : "frozen agent";
                if (reason.Length > 200)
                {
                    reason = reason[..200];
                }

                var (ok, message) = _hub.RestartLocalAgent($"asked by a peer hub: {reason}");
                Json(ctx, ok ? 202 : 501, new { ok, message });
                return;
            }

            default:
                Send(ctx, 404, "text/plain; charset=utf-8", "not found");
                return;
        }
    }

    /// <summary>
    /// Who is making the request: the signed-in tailnet user (the header tailscale serve adds, or the
    /// one a standby forwarded), else an automation's bearer token (#83); null = nobody, so read-only.
    /// </summary>
    private string? User(HttpListenerContext ctx) =>
        ctx.Request.Headers["Tailscale-User-Login"] is { Length: > 0 } login ? login
        : _automations?.Resolve(ctx.Request.Headers["Authorization"]);

    /// <summary>
    /// Who is authorised to make a WRITE, or null to refuse it (#145). The Tailscale-User-Login header is
    /// forgeable by any process that can reach the loopback port, so it never authorises on its own: a
    /// direct write must carry the operator token or an automation token. A write forwarded from a peer
    /// hub is already authenticated by the peer token (checked in <see cref="Handle"/>), so there the
    /// header is trusted and names the user. The returned name is only for the audit log.
    /// </summary>
    private string? WriteUser(HttpListenerContext ctx, bool fromPeer)
    {
        if (fromPeer)
        {
            return ctx.Request.Headers["Tailscale-User-Login"] is { Length: > 0 } login ? login : null;
        }

        var auth = ctx.Request.Headers["Authorization"];
        if (_automations?.Resolve(auth) is { } automation)
        {
            return automation;
        }

        if (_operator is not null && _operator.Matches(auth))
        {
            // the human's tailnet identity (if serve provided it) is the audit name, else just "operator"
            return ctx.Request.Headers["Tailscale-User-Login"] is { Length: > 0 } login ? login : "operator";
        }

        // opted in (#170): only tailscale serve can reach this listener, so its login header is the real user.
        // Belt and braces: the request must also come from loopback (serve proxies from there).
        if (_trustTailscaleIdentity
            && IPAddress.IsLoopback(ctx.Request.RemoteEndPoint.Address)
            && ctx.Request.Headers["Tailscale-User-Login"] is { Length: > 0 } tailnetUser)
        {
            return tailnetUser;
        }

        return null;
    }

    /// <summary>
    /// Whether <see cref="HubConfig.TrustTailscaleIdentity"/> may take effect (#170), pure: only when every
    /// bind address is loopback AND the hub runs in a container (its own network namespace, which it shares
    /// only with the tailscale sidecar). A native hub's loopback is reachable by every local process, which is
    /// exactly the forgery #145 closed, so there the option is refused. Returns why not, or null when allowed.
    /// </summary>
    public static string? TrustTailscaleIdentityRefusal(IReadOnlyList<string> binds, bool inContainer, IReadOnlyList<string>? interfaces = null)
    {
        if (!inContainer)
        {
            return "the hub isn't running in a container, so any local process could forge the login header";
        }

        // a container on the host's network (network_mode: host) shares the host's loopback (#185)
        if (interfaces is not null && SharesHostNetwork(interfaces))
        {
            return "the hub's container shares the host's network (network_mode: host), so any local process could forge the login header";
        }

        var open = binds.Where(b => !(IPAddress.TryParse(b, out var ip) && IPAddress.IsLoopback(ip))).ToList();
        return open.Count > 0 ? $"the hub listens on {string.Join(", ", open)}, which clients other than tailscale serve can reach" : null;
    }

    /// <summary>
    /// Whether a network namespace with these interfaces is the HOST's (#185), pure: the host has the
    /// container runtime's bridge and veth interfaces, which a sidecar or bridge-network namespace (lo, eth0,
    /// tailscale0) never sees.
    /// </summary>
    public static bool SharesHostNetwork(IEnumerable<string> interfaces) =>
        interfaces.Any(n => n is "docker0" || n.StartsWith("veth", StringComparison.Ordinal)
                            || n.StartsWith("br-", StringComparison.Ordinal) || n.StartsWith("podman", StringComparison.Ordinal)
                            || n.StartsWith("cni-podman", StringComparison.Ordinal) || n.StartsWith("virbr", StringComparison.Ordinal));

    /// <summary>The names of this process's network interfaces (empty if they can't be read).</summary>
    public static IReadOnlyList<string> NetworkInterfaceNames()
    {
        try
        {
            return System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Select(i => i.Name).ToList();
        }
        catch
        {
            return [];
        }
    }

    /// <summary>True when this process runs in a Docker/Podman container.</summary>
    public static bool InContainer() => File.Exists("/.dockerenv") || File.Exists("/run/.containerenv");

    /// <summary>Refuse a write that carried no valid token; <c>needToken</c> tells the dashboard to ask for one.</summary>
    private void WriteAuthRequired(HttpListenerContext ctx) =>
        Json(ctx, 403, new { ok = false, needToken = true, error = "changes need the hub operator token — paste it in the dashboard (it is in the hub's operator-token file / startup log)" });

    /// <summary>
    /// Fleet settings writes (phase 4). Allowed only for a request that tailscale serve marked with
    /// a tailnet user identity (tagged devices and anything else get 403); every change is audited.
    /// <list type="bullet">
    /// <item><c>PUT /api/fleet/settings/lighting</c> — body: the lighting fields plus <c>managed</c> (bool)</item>
    /// <item><c>PUT /api/fleet/machines/{name}/lighting</c> — body: lighting fields for that machine, or <c>{"follow":true}</c></item>
    /// <item><c>PUT /api/fleet/displays/{name}</c> — a kiosk display's url, brightness, screenOn or orientation (#160)</item>
    /// </list>
    /// </summary>
    private void HandleWrite(HttpListenerContext ctx, string path, bool fromPeer = false)
    {
        if (_hub.Store is not { } store)
        {
            Json(ctx, 409, new { error = "this hub is read-only (no fleet state file)" });
            return;
        }

        if (WriteUser(ctx, fromPeer) is not { } user)
        {
            WriteAuthRequired(ctx);
            return;
        }

        string body;
        using (var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
        {
            body = reader.ReadToEnd();
        }

        if (body.Length > 32 * 1024)
        {
            Json(ctx, 413, new { error = "payload too large" });
            return;
        }

        if (path.StartsWith("/api/fleet/displays/", StringComparison.Ordinal))
        {
            HandleDisplayWrite(ctx, Uri.UnescapeDataString(path["/api/fleet/displays/".Length..]), body, user, store);
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            FleetState next;
            var lastSlash = path.LastIndexOf('/');
            if (!TryParseSection(path[(lastSlash + 1)..], out var section))
            {
                Json(ctx, 404, new { error = "not found" });
                return;
            }

            var incoming = root.Deserialize<FleetProfile>(AgentApi.Json) ?? new FleetProfile();
            if (section == FleetSection.Cooling && !root.TryGetProperty("follow", out _))
            {
                // every machine reads its own sensors: only the hottest-of-CPU/GPU source is safe fleet-wide
                if (FleetOverrides.SanitizeCooling(incoming) is not { } safe)
                {
                    Json(ctx, 400, new { error = "the curve needs two usable points" });
                    return;
                }

                incoming = safe;
            }

            var label = section.ToString().ToLowerInvariant();
            if (path == $"/api/fleet/settings/{label}")
            {
                var managed = !root.TryGetProperty("managed", out var m) || m.ValueKind != JsonValueKind.False;
                next = store.Update(s => s with
                {
                    Profile = FleetState.Take(section, s.Profile, incoming),
                    Managed = managed ? s.Managed.Union([section]).ToList() : s.Managed.Where(x => x != section).ToList(),
                }, user, $"fleet {label}: {Describe(section, incoming)}{(managed ? "" : $" (fleet stops managing {label})")}");
            }
            else if (path.StartsWith("/api/fleet/machines/", StringComparison.Ordinal)
                     && Uri.UnescapeDataString(path["/api/fleet/machines/".Length..lastSlash]) is var name && _hub.Knows(name))
            {
                var follow = root.TryGetProperty("follow", out var f) && f.ValueKind == JsonValueKind.True;
                next = store.Update(s =>
                {
                    var overrides = new Dictionary<string, FleetOverride>(s.Overrides);
                    var current = overrides.GetValueOrDefault(name) ?? new FleetOverride();
                    overrides[name] = follow ? FleetOverrides.Clear(current, section) : FleetOverrides.Set(current, section, incoming);
                    return s with { Overrides = overrides };
                }, user, follow ? $"{name}: {label} follows the fleet" : $"{name}: own {label}: {Describe(section, incoming)}");
            }
            else
            {
                Json(ctx, 404, new { error = "not found" });
                return;
            }

            _log($"hub: {user} changed fleet settings (version {next.Version})");
            _hub.Nudge(); // push now, not at the next poll
            Json(ctx, 200, new { ok = true, version = next.Version });
        }
        catch (JsonException ex)
        {
            Json(ctx, 400, new { error = $"invalid settings: {ex.Message}" });
        }
    }

    /// <summary>
    /// <c>PUT /api/fleet/displays/{name}</c> (#160): page, brightness, screen on/off or orientation of
    /// one kiosk display. Signed-in tailnet users and automations only; always audited.
    /// </summary>
    private void HandleDisplayWrite(HttpListenerContext ctx, string name, string body, string user, FleetStore store)
    {
        if (!_hub.KnowsDisplay(name))
        {
            Json(ctx, 404, new { error = "unknown display" });
            return;
        }

        var (request, error) = DisplayRequests.Validate(body);
        if (request is null)
        {
            Json(ctx, 400, new { error });
            return;
        }

        var (status, answer) = _hub.SetDisplayAsync(name, request).GetAwaiter().GetResult();
        store.Audit(user, $"display {name}: {DisplayRequests.Describe(request)}{(status == 200 ? "" : $" → failed ({status})")}");
        _log($"hub: {user} changed display {name} ({status})");
        Send(ctx, status, "application/json; charset=utf-8", answer);
    }

    private static bool TryParseSection(string text, out FleetSection section) =>
        Enum.TryParse(text, ignoreCase: true, out section) && Enum.IsDefined(section);

    private static string Describe(FleetSection section, FleetProfile p) => section switch
    {
        FleetSection.Cooling => p.CurvePoints.Count > 0 && p.CurvePoints.All(c => c.DutyPercent == p.CurvePoints[0].DutyPercent)
            ? $"flat curve, fans at {p.CurvePoints[0].DutyPercent}%"
            : $"curve on CPU/GPU {string.Join(" → ", p.CurvePoints.Select(c => $"{c.TemperatureC:0} °C {c.DutyPercent}%"))}",
        FleetSection.Screens => $"Turzx {p.TurzxScreen} {p.TurzxBrightness}%",
        _ => p.Blackout ? "blackout" : !p.RgbEnabled ? "not managed" : p.RgbOff ? "lights out"
            : p.RgbEffect == DeviceMaster.Core.Lighting.RgbEffect.Rainbow ? $"rainbow speed {p.RgbSpeed}, {p.RgbBrightness}%"
            : p.RgbEffect == DeviceMaster.Core.Lighting.RgbEffect.Gta6 ? $"GTA 6 speed {p.RgbSpeed}, {p.RgbBrightness}%"
            : $"#{p.RgbR:X2}{p.RgbG:X2}{p.RgbB:X2}, {p.RgbBrightness}%",
    };

    private static void Json(HttpListenerContext ctx, int status, object body) =>
        Send(ctx, status, "application/json; charset=utf-8", JsonSerializer.Serialize(body, AgentApi.Json));

    private static void Send(HttpListenerContext ctx, int status, string type, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = type;
        ctx.Response.AddHeader("Cache-Control", "no-store");
        ctx.Response.ContentLength64 = bytes.Length;
        ctx.Response.OutputStream.Write(bytes);
        ctx.Response.Close();
    }

    public void Dispose()
    {
        try
        {
            _listener.Stop();
            _listener.Close();
            _peerListener?.Stop();
            _peerListener?.Close();
        }
        catch
        {
            // shutting down
        }
    }

    /// <summary>The fleet page: a Servers menu on the left, the chosen machine (or all of them) on the right.</summary>
    public const string Page = """
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>DeviceMaster Fleet</title>
<link rel="icon" href="data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 64 64'%3E%3Cdefs%3E%3ClinearGradient id='g' x1='0' y1='1' x2='1' y2='0'%3E%3Cstop offset='0' stop-color='%234f8cff'/%3E%3Cstop offset='.5' stop-color='%23d06cd8'/%3E%3Cstop offset='1' stop-color='%23ff7a45'/%3E%3C/linearGradient%3E%3CclipPath id='d'%3E%3Cpath d='M11.5 12H32.50A20.0 20.0 0 0 1 32.50 52H11.5Z'/%3E%3C/clipPath%3E%3C/defs%3E%3Crect x='2' y='2' width='60' height='60' rx='14' fill='url(%23g)'/%3E%3Cg clip-path='url(%23d)' fill='%230f1115'%3E%3Crect x='11.50' y='12' width='8.00' height='40' rx='2.40'/%3E%3Crect x='22.50' y='12' width='8.00' height='40' rx='2.40'/%3E%3Crect x='33.50' y='12' width='8.00' height='40' rx='2.40'/%3E%3Crect x='44.50' y='12' width='8.00' height='40' rx='2.40'/%3E%3C/g%3E%3C/svg%3E">
<style>
:root {
  --bg:#0f1115; --card:#171a20; --card2:#1d2129; --line:#2a2f39; --line2:#3c4351;
  --text:#eceef2; --dim:#a0a6b3; --faint:#6b7180; --accent:#ff7a45; --accent2:#ffb08f;
  --good:#34d399; --warn:#fbbf24; --danger:#ef4444; --inset:#0c0e12;
}
* { box-sizing:border-box; margin:0; }
html,body { height:100%; }
body { background:var(--bg); color:var(--text); font:14px/1.45 "Segoe UI",system-ui,sans-serif; display:flex; }
aside { width:240px; flex:none; background:var(--card); border-right:1px solid var(--line); padding:18px 14px; height:100vh; position:sticky; top:0; overflow:auto; }
.brand { font-size:17px; font-weight:700; padding:0 4px 18px; }
.brand span { display:block; font-size:10.5px; font-weight:400; color:var(--faint); }
.navhead { font-size:10.5px; font-weight:600; text-transform:uppercase; letter-spacing:.06em; color:var(--faint); padding:6px 12px; }
.nav { display:flex; align-items:center; gap:10px; width:100%; background:transparent; border:0; color:var(--dim);
  font:13.5px "Segoe UI",sans-serif; padding:9px 12px; margin:2px 0; border-radius:10px; cursor:pointer; text-align:left; }
.nav:hover { background:var(--card2); }
.nav.active { background:var(--card2); color:var(--text); font-weight:600; }
.nav small { margin-left:auto; color:var(--faint); font-size:11.5px; font-weight:400; }
.dot { width:8px; height:8px; border-radius:50%; background:var(--faint); flex:none; }
.dot.ok { background:var(--good); } .dot.bad { background:var(--danger); } .dot.warn { background:var(--warn); }
main { flex:1; padding:22px 26px; min-width:0; }
h1 { font-size:24px; font-weight:700; margin:0 0 4px 2px; }
.sub { font-size:12.5px; color:var(--faint); margin:0 0 18px 2px; }
.cards { display:grid; grid-template-columns:repeat(auto-fill,minmax(260px,1fr)); gap:14px; }
.card { background:var(--card); border:1px solid var(--line); border-radius:15px; padding:16px 18px; min-width:0; overflow-wrap:anywhere; }
.card.click { cursor:pointer; } .card.click:hover { border-color:var(--line2); }
.row { display:flex; align-items:center; gap:10px; flex-wrap:wrap; }
.cname { font-size:15.5px; font-weight:600; }
.cmeta { font-size:11.5px; color:var(--faint); margin-left:auto; }
.stats { display:grid; grid-template-columns:repeat(3,1fr); gap:8px; margin-top:12px; }
.stat { background:var(--inset); border:1px solid var(--line); border-radius:11px; padding:10px 12px; }
.stat .k { font-size:10.5px; font-weight:600; text-transform:uppercase; color:var(--faint); }
.stat .v { font-size:22px; font-weight:700; line-height:1.2; white-space:nowrap; }
.big .stat .v { font-size:32px; }
.stat .l { font-size:11.5px; color:var(--dim); margin-top:2px; white-space:nowrap; }
.banner { border-radius:11px; padding:10px 14px; margin:12px 0 0; font-weight:600; font-size:13px; }
.banner.bad { background:#3a1214; color:#fca5a5; border:1px solid #5b1d20; }
.banner.off { background:var(--inset); color:var(--dim); border:1px solid var(--line); }
.osup { font-size:12.5px; color:var(--faint); margin:10px 0 0 2px; } .osup.behind { color:var(--warn); font-weight:600; }
.osup button.osinstall { margin-left:8px; font-size:12px; padding:2px 10px; }
.chips { display:flex; flex-wrap:wrap; gap:6px; margin-top:12px; }
.chip { font-size:11.5px; padding:3px 10px; border-radius:99px; background:var(--card2); border:1px solid var(--line); color:var(--dim); }
ul.warn { margin:12px 0 0 18px; color:var(--warn); font-size:12.5px; }
table { width:100%; border-collapse:collapse; margin-top:12px; font-size:13px; }
td,th { text-align:left; padding:6px 8px; border-bottom:1px solid var(--line); }
th { color:var(--faint); font-weight:600; font-size:11px; text-transform:uppercase; }
/* ---- lighting controls (phase 4) ---- */
.light { margin-top:14px; }
.ctl { display:flex; align-items:center; gap:10px; flex-wrap:wrap; margin-top:12px; }
.ctl > label { font-size:12px; color:var(--faint); min-width:76px; }
.seg { display:flex; gap:6px; flex-wrap:wrap; }
.seg button { background:var(--inset); border:1px solid var(--line2); color:var(--dim); font:13px "Segoe UI",sans-serif; padding:6px 14px; border-radius:99px; cursor:pointer; }
.openfull { background:linear-gradient(90deg,#4f8cff,#d06cd8,#ff7a45); color:#fff; font-weight:600; padding:7px 16px; border-radius:99px; text-decoration:none; font-size:13px; }
.seg button.on { background:linear-gradient(90deg,#4f8cff,#d06cd8,#ff7a45); border-color:transparent; color:#fff; font-weight:600; }
.sw { width:30px; height:30px; border-radius:9px; cursor:pointer; display:inline-flex; align-items:center; justify-content:center; font-weight:900; font-size:18px; line-height:1; }
.sw.on { box-shadow:0 0 0 3px var(--bg), 0 0 0 5px var(--text); transform:scale(1.12); } /* selected: a tick + a white ring, visible on every colour */
input[type=range] { width:min(220px, 52vw); accent-color:var(--accent); }
input[type=number] { background:var(--inset); color:var(--text); border:1px solid var(--line2); border-radius:8px; padding:4px 6px; font:13px "Segoe UI",sans-serif; }
.val { font-size:13px; font-weight:600; color:var(--accent2); min-width:44px; }
.badge { font-size:11.5px; padding:2px 9px; border-radius:99px; border:1px solid var(--line); color:var(--dim); margin-left:8px; }
.badge.sync { color:var(--good); border-color:#1f5a46; } .badge.differs { color:var(--warn); border-color:#5c4a14; }
.audit { font-size:11.5px; color:var(--faint); margin-top:10px; }
.note { font-size:12px; color:var(--faint); margin-top:10px; }
@media (max-width:760px) {
  body { display:block; }
  aside { width:auto; height:auto; position:static; border-right:0; border-bottom:1px solid var(--line); padding:12px; }
  .brand { padding-bottom:8px; }
  main { padding:16px; }
  .stats { grid-template-columns:repeat(2,1fr); }
  .ctl > label { min-width:0; width:100%; }
  .cmeta { margin-left:0; }
  body { overflow-x:hidden; }
}
</style>
</head>
<body>
<aside>
  <div class="brand">DeviceMaster<span>FLEET</span></div>
  <div class="navhead">Servers</div>
  <button class="nav" id="nav-all" onclick="pick(null)"><span class="dot" id="alldot"></span>All servers</button>
  <div id="servers"></div>
</aside>
<main id="main"><h1>Servers</h1><div class="sub">loading…</div></main>
<script>
let machines = [], selected = null, detail = null, displays = [], fleetBlackout = null, selfheal = {};
const esc = s => String(s ?? "").replace(/[&<>"]/g, c => ({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;"})[c]);
const deg = v => v == null ? "—" : `${v.toFixed(0)} °C`;
const pct = v => v == null ? "—" : `${v}%`;
const load = v => v == null ? "load —" : `${Math.round(v)}% load`;
const state = m => !m.Online ? "bad" : (m.Failsafe ? "bad" : (m.WarningCount || m.OsBehind ? "warn" : "ok"));
const seen = m => m.Online ? "online" : m.Health ? "frozen" : (m.SecondsSinceSeen == null ? "never seen" : `offline · seen ${ago(m.SecondsSinceSeen)}`);
const ago = s => s < 90 ? `${s} s ago` : s < 5400 ? `${Math.round(s/60)} min ago` : `${Math.round(s/3600)} h ago`;
function hottest(m){ const v = [m.CpuTemperatureC, m.GpuTemperatureC].filter(x => x != null); return v.length ? Math.max(...v) : null; }
function caps(c){
  if (!c) return "";
  const names = { CorsairHubs:"Corsair", LianLiFans:"Lian Li", MotherboardFans:"Board fans", MotherboardRgb:"Board RGB",
    RamRgb:"RAM RGB", GpuRgb:"GPU RGB", Turzx:"Turzx" };
  return `<div class="chips">${Object.keys(names).filter(k => c[k]).map(k => `<span class="chip">${names[k]}</span>`).join("")}</div>`;
}
function sidebar(){
  document.getElementById("nav-all").className = "nav" + (selected == null ? " active" : "");
  const any = machines.some(m => state(m) === "bad"), warn = machines.some(m => state(m) === "warn");
  document.getElementById("alldot").className = "dot " + (any ? "bad" : warn ? "warn" : "ok");
  document.getElementById("servers").innerHTML = machines.map(m =>
    `<button class="nav${selected === m.Name ? " active" : ""}" onclick='pick(${JSON.stringify(m.Name)})'>
      <span class="dot ${state(m)}"></span>${esc(m.Name)}<small>${m.Online ? deg(hottest(m)) : "off"}</small></button>`).join("");
}
function stats(m, big){
  return `<div class="stats${big ? " big" : ""}">
    <div class="stat"><div class="k">CPU</div><div class="v">${deg(m.CpuTemperatureC)}</div><div class="l">${load(m.CpuLoadPercent)}</div></div>
    <div class="stat"><div class="k">GPU</div><div class="v">${deg(m.GpuTemperatureC)}</div><div class="l">${load(m.GpuLoadPercent)}</div></div>
    <div class="stat"><div class="k">Fans</div><div class="v">${pct(m.FanDutyPercent)}</div></div>
  </div>`;
}
function banners(m){
  const heal = m.Health ? `<div class="banner bad">Self-heal: ${esc(m.Health)}</div>` : ""; // #177: silent while its host is up
  if (!m.Online) return heal + `<div class="banner off">Not answering${m.Error ? ` — ${esc(m.Error)}` : ""}. It keeps running on its own settings.</div>`;
  return (m.Failsafe ? `<div class="banner bad">Failsafe: fans at 100 % (temperature unreadable)</div>` : "") + osLine(m);
}
/* OS updates waiting (#129): one line, amber when the machine is behind (reported only, never installed) */
function osLine(m){
  if (!m.OsSummary) return "";
  const btn = m.OsCanInstall ? ` <button class="osinstall" onclick='event.stopPropagation(); osUpdate(${JSON.stringify(m.Name)})'>Install OS updates</button>` : "";
  return `<div class="osup${m.OsBehind ? " behind" : ""}">${m.OsBehind ? "⚠" : "✓"} OS: ${esc(m.OsSummary)}${btn}</div>`;
}
async function osUpdate(name){
  if (!confirm(`Install ${name}'s waiting OS updates now? It does not restart by itself; use Reboot afterwards if it says a restart is pending.`)) return;
  const r = await opWrite(`/api/fleet/machines/${encodeURIComponent(name)}/os-update`, { method:"POST" });
  const b = await r.json().catch(() => ({}));
  alert(r.ok ? `${name}: installing OS updates (${b.how || "started"}) — the OS line shows progress` : `${name}: ${b.error || "failed (" + r.status + ")"}`);
  refresh();
}
/* ---- fleet lighting (phase 4): one setting for every server, or a server's own ---- */
let settings = null, editing = false;
const SWATCHES = /*PALETTE*/[]; // filled from Core ColorPalette when served: one colour list everywhere
const LIGHT_KEYS = ["RgbEnabled","RgbOff","RgbR","RgbG","RgbB","RgbBrightness","RgbEffect","RgbSpeed","Blackout"];
const SPEEDS = ["","Slowest","Slow","Medium","Fast","Fastest"];
const hex2 = n => n.toString(16).padStart(2,"0");
const fleetManaged = () => !!(settings && settings.state && (settings.state.Managed || []).includes("Lighting"));
function fleetLight(){ return settings && settings.state ? settings.state.Profile : null; }
function ownLight(name){
  const o = settings && settings.state && settings.state.Overrides ? settings.state.Overrides[name] : null;
  return o && LIGHT_KEYS.some(k => o[k] != null) ? o : null;
}
function lightFor(name){ const f = fleetLight() || {}, o = ownLight(name) || {}; const r = {}; LIGHT_KEYS.forEach(k => r[k] = o[k] ?? f[k]); return r; }
function badge(m){ return m.InSync === true ? `<span class="badge sync">in sync</span>` : m.InSync === false ? `<span class="badge differs">differs from fleet</span>` : ""; }
function mode(L){ return L.Blackout ? "blackout" : L.RgbOff ? "off" : L.RgbEffect === "Rainbow" ? "rainbow" : L.RgbEffect === "Gta6" ? "gta6" : "colour"; }
// operator token for writes (#145): kept per browser session; asked for once when the hub says it's needed
async function opWrite(url, opts){
  opts = opts || {};
  const send = () => { const h = Object.assign({}, opts.headers); const t = sessionStorage.getItem("dm-op-token");
    if (t) h["Authorization"] = "Bearer " + t; return fetch(url, Object.assign({}, opts, { headers: h })); };
  let r = await send();
  if (r.status === 403) { const j = await r.clone().json().catch(() => null);
    if (j && j.needToken) { const t = prompt("Hub operator token (in the hub's operator-token file / startup log):", "");
      if (t) { sessionStorage.setItem("dm-op-token", t.trim()); r = await send(); } } }
  return r;
}
async function put(url, body){
  const r = await opWrite(url, { method:"PUT", headers:{"Content-Type":"application/json"}, body: JSON.stringify(body) });
  if (!r.ok) { const e = await r.json().catch(() => ({})); alert(e.error || `Not saved (${r.status})`); }
  await refresh();
}
function sendLight(scope, L){
  return scope == null ? put("/api/fleet/settings/lighting", { ...L, RgbEnabled:true, managed:true })
                       : put(`/api/fleet/machines/${encodeURIComponent(scope)}/lighting`, { ...L, RgbEnabled:true });
}
function lightControls(scope, L){
  const id = scope == null ? "fleet" : "m";
  const md = mode(L), cur = hex2(L.RgbR ?? 0) + hex2(L.RgbG ?? 0) + hex2(L.RgbB ?? 0);
  const S = JSON.stringify(scope), J = JSON.stringify(L).replace(/'/g, "&#39;");
  const set = patch => `sendLight(${S}, Object.assign(${J}, ${patch}))`;
  return `<div class="ctl"><label>Effect</label><div class="seg">
      <button class="${md==="colour"?"on":""}" onclick='${set(`{RgbEffect:"Static",RgbOff:false,Blackout:false}`)}'>Colour</button>
      <button class="${md==="rainbow"?"on":""}" onclick='${set(`{RgbEffect:"Rainbow",RgbOff:false,Blackout:false}`)}'>Rainbow</button>
      <button class="${md==="gta6"?"on":""}" onclick='${set(`{RgbEffect:"Gta6",RgbOff:false,Blackout:false}`)}'>GTA 6</button>
      <button class="${md==="off"?"on":""}" onclick='${set(`{RgbOff:true,Blackout:false}`)}'>Lights out</button>
      <button class="${md==="blackout"?"on":""}" onclick='${set(`{Blackout:true}`)}'>Blackout</button></div></div>
    ${md === "colour" ? `<div class="ctl"><label>Colour</label>${SWATCHES.map(([h,n,ink]) => `<div class="sw${h===cur?" on":""}" title="${n}" style="background:#${h};color:#${ink}"
        onclick='${set(`{RgbR:${parseInt(h.slice(0,2),16)},RgbG:${parseInt(h.slice(2,4),16)},RgbB:${parseInt(h.slice(4,6),16)},RgbEffect:"Static",RgbOff:false,Blackout:false}`)}'>${h===cur?"✓":""}</div>`).join("")}
        </div>` : ""}
    ${md === "rainbow" ? `<div class="ctl"><label>Speed</label><input type="range" min="1" max="5" step="1" value="${L.RgbSpeed ?? 3}"
        oninput='document.getElementById("${id}-spd").textContent=${JSON.stringify(SPEEDS)}[this.value]' onchange='${set(`{RgbSpeed:+this.value}`)}'><span class="val" id="${id}-spd">${SPEEDS[L.RgbSpeed ?? 3]}</span></div>` : ""}
    ${md === "colour" || md === "rainbow" ? `<div class="ctl"><label>Brightness</label><input type="range" min="0" max="100" value="${L.RgbBrightness ?? 100}"
        oninput='document.getElementById("${id}-bri").textContent=this.value+"%"' onchange='${set(`{RgbBrightness:+this.value}`)}'><span class="val" id="${id}-bri">${L.RgbBrightness ?? 100}%</span></div>` : ""}`;
}
function fleetLightingCard(){
  if (!settings || !settings.writable) return "";
  const on = fleetManaged(), L = fleetLight() || {};
  const audit = (settings.audit || []).slice(0, 3).map(a => { try { const e = JSON.parse(a); return `${new Date(e.at).toLocaleString()} · ${esc(e.who)} · ${esc(e.what)}`; } catch { return ""; } }).filter(Boolean);
  return `<div class="card light" style="margin-bottom:14px"><div class="row"><span class="cname">Lighting — all servers</span>
      <span class="cmeta"><div class="seg"><button class="${on?"on":""}" onclick='sendLight(null, ${JSON.stringify(L)})'>Fleet</button>
      <button class="${on?"":"on"}" onclick='put("/api/fleet/settings/lighting", Object.assign(${JSON.stringify(L)}, {managed:false}))'>Each server</button></div></span></div>
    ${on ? lightControls(null, L) : `<div class="note">Each server keeps its own lighting. Pick Fleet to set every server at once.</div>`}
    ${audit.length ? `<div class="audit">${audit.join("<br>")}</div>` : ""}
    ${settings.user ? "" : `<div class="note">Open this page through its tailnet address to change settings.</div>`}</div>`;
}
function machineLightingCard(m){
  if (!settings || !settings.writable || !m.Capabilities || !m.Capabilities.Lighting) return "";
  if (!fleetManaged()) return `<div class="card light" style="margin-top:14px"><span class="cname">Lighting</span><div class="note">The fleet doesn't manage lighting; this server keeps its own (set it on the server, or switch "All servers" to Fleet).</div></div>`;
  const own = ownLight(m.Name), S = JSON.stringify(m.Name);
  return `<div class="card light" style="margin-top:14px"><div class="row"><span class="cname">Lighting</span>
      <span class="cmeta"><div class="seg"><button class="${own?"":"on"}" onclick='put("/api/fleet/machines/"+encodeURIComponent(${S})+"/lighting", {follow:true})'>Follow fleet</button>
      <button class="${own?"on":""}" onclick='sendLight(${S}, ${JSON.stringify(lightFor(m.Name))})'>Own</button></div></span></div>
    ${own ? lightControls(m.Name, lightFor(m.Name)) : `<div class="note">Uses the fleet lighting.</div>`}
    ${m.PushError ? `<div class="note" style="color:var(--warn)">Last push failed: ${esc(m.PushError)}</div>` : ""}</div>`;
}
/* ---- fleet cooling + screens: same pattern as lighting ---- */
const SECTION_KEYS = {
  cooling: ["Mode","Source","CurvePoints"],
  screens: ["TurzxScreen","TurzxBrightness","TurzxMetric"],
};
const SECTION_NAME = { cooling:"Cooling", screens:"Screens" };
const managedSection = s => !!(settings && settings.state && (settings.state.Managed || []).includes(SECTION_NAME[s]));
function ownSection(name, s){
  const o = settings && settings.state && settings.state.Overrides ? settings.state.Overrides[name] : null;
  return o && SECTION_KEYS[s].some(k => o[k] != null) ? o : null;
}
function valuesFor(name, s){ const f = (settings && settings.state && settings.state.Profile) || {}, o = (name && ownSection(name, s)) || {}; const r = {}; SECTION_KEYS[s].forEach(k => r[k] = o[k] ?? f[k]); return r; }
function sendSection(s, scope, v){
  return scope == null ? put(`/api/fleet/settings/${s}`, { ...v, managed:true })
                       : put(`/api/fleet/machines/${encodeURIComponent(scope)}/${s}`, v);
}
function coolingControls(scope, v){
  // the fans always follow the curve (#116): both points at one duty = a constant speed
  const S = JSON.stringify(scope), J = JSON.stringify(v).replace(/'/g, "&#39;");
  const set = patch => `sendSection("cooling", ${S}, Object.assign(${J}, {Mode:"Curve"}, ${patch}))`;
  const pts = (v.CurvePoints || []).length >= 2 ? v.CurvePoints : [{TemperatureC:20,DutyPercent:0},{TemperatureC:80,DutyPercent:100}];
  const id = scope == null ? "fc" : "mc";
  return `<div class="ctl"><label>Curve</label>
        <input id="${id}-t0" type="number" min="20" max="99" value="${pts[0].TemperatureC}" style="width:62px"> °C →
        <input id="${id}-d0" type="number" min="0" max="100" value="${pts[0].DutyPercent}" style="width:58px"> %, rising to
        <input id="${id}-d1" type="number" min="0" max="100" value="${pts[1].DutyPercent}" style="width:58px"> % at
        <input id="${id}-t1" type="number" min="21" max="100" value="${pts[1].TemperatureC}" style="width:62px"> °C
        <div class="seg"><button class="on" onclick='const g=k=>+document.getElementById("${id}-"+k).value;${set(`{CurvePoints:[{TemperatureC:g("t0"),DutyPercent:g("d0")},{TemperatureC:g("t1"),DutyPercent:g("d1")}]}`)}'>Apply</button></div></div>
      <div class="note">Each server follows the hotter of its own CPU and GPU (a server without a GPU uses its CPU). An unreadable temperature still means 100 %. Both points at one duty keep the fans at that speed.</div>`;
}
function screensControls(scope, v){
  const S = JSON.stringify(scope), J = JSON.stringify(v).replace(/'/g, "&#39;"), id = scope == null ? "fs" : "ms";
  const set = patch => `sendSection("screens", ${S}, Object.assign(${J}, ${patch}))`;
  const tzOn = v.TurzxScreen === "Metrics";
  return `<div class="ctl"><label>Turzx dashboard</label><div class="seg">
      <button class="${tzOn?"on":""}" onclick='${set(`{TurzxScreen:"Metrics"}`)}'>On</button>
      <button class="${v.TurzxScreen==="Off"?"on":""}" onclick='${set(`{TurzxScreen:"Off"}`)}'>Off</button></div>
      <input type="range" min="0" max="100" value="${v.TurzxBrightness ?? 100}" oninput='document.getElementById("${id}-tb").textContent=this.value+"%"' onchange='${set(`{TurzxBrightness:+this.value}`)}'><span class="val" id="${id}-tb">${v.TurzxBrightness ?? 100}%</span></div>`;
}
const CONTROLS = { cooling: coolingControls, screens: screensControls };
const DEFAULTS = {
  cooling: { Mode:"Curve", Source:"Hottest", CurvePoints:[{TemperatureC:20,DutyPercent:0},{TemperatureC:80,DutyPercent:100}] },
  screens: { TurzxScreen:"Metrics", TurzxBrightness:100 },
};
function fleetSectionCard(s, title){
  if (!settings || !settings.writable) return "";
  const on = managedSection(s), v = on ? valuesFor(null, s) : Object.assign({}, valuesFor(null, s), s === "cooling" ? DEFAULTS.cooling : {});
  return `<div class="card light" style="margin-bottom:14px"><div class="row"><span class="cname">${title} — all servers</span>
      <span class="cmeta"><div class="seg"><button class="${on?"on":""}" onclick='sendSection("${s}", null, ${JSON.stringify(v)})'>Fleet</button>
      <button class="${on?"":"on"}" onclick='put("/api/fleet/settings/${s}", Object.assign(${JSON.stringify(v)}, {managed:false}))'>Each server</button></div></span></div>
    ${on ? CONTROLS[s](null, v) : `<div class="note">Each server keeps its own ${title.toLowerCase()}. Pick Fleet to set every server at once${s === "cooling" ? " (starts as the CPU/GPU curve 0 % at 20 °C → 100 % at 80 °C)" : ""}.</div>`}</div>`;
}
function machineSectionCard(s, title, m){
  if (!settings || !settings.writable || !managedSection(s)) return "";
  if (s === "screens" && m.Capabilities && !m.Capabilities.Turzx) return "";
  const own = ownSection(m.Name, s), S = JSON.stringify(m.Name);
  return `<div class="card light" style="margin-top:14px"><div class="row"><span class="cname">${title}</span>
      <span class="cmeta"><div class="seg"><button class="${own?"":"on"}" onclick='put("/api/fleet/machines/"+encodeURIComponent(${S})+"/${s}", {follow:true})'>Follow fleet</button>
      <button class="${own?"on":""}" onclick='sendSection("${s}", ${S}, ${JSON.stringify(valuesFor(m.Name, s))})'>Own</button></div></span></div>
    ${own ? CONTROLS[s](m.Name, valuesFor(m.Name, s)) : `<div class="note">Uses the fleet ${title.toLowerCase()}.</div>`}</div>`;
}
function overview(){
  const online = machines.filter(m => m.Online).length;
  return `<h1>Servers</h1><div class="sub">${online} of ${machines.length} online</div>${fleetSectionCard("cooling","Cooling")}${fleetLightingCard()}${fleetSectionCard("screens","Screens")}<div class="cards">` + machines.map(m =>
    `<div class="card click" onclick='pick(${JSON.stringify(m.Name)})'>
      <div class="row"><span class="dot ${state(m)}"></span><span class="cname">${esc(m.Name)}</span>${badge(m)}<span class="cmeta">${esc(seen(m))}${dmVersion(m) ? " · " + dmVersion(m) : ""}</span></div>
      ${stats(m)}${banners(m)}</div>`).join("") + "</div>" + selfHealSection() + displaysSection();
}
/* self-heal (#177): frozen peer hubs right now, and the recent automatic heals from the audit log */
function selfHealSection(){
  const hubs = Object.entries(selfheal.current || {}).filter(([k]) => k.startsWith("hub "));
  const events = selfheal.events || [];
  if (!hubs.length && !events.length) return "";
  return `<h1 style="margin-top:26px">Self-heal</h1><div class="card">`
    + hubs.map(([k, v]) => `<div class="banner bad">${esc(k)}: ${esc(v)}</div>`).join("")
    + (events.length ? `<div class="audit">${events.map(e => `${new Date(e.AtUtc).toLocaleString()} · ${esc(e.What)}`).join("<br>")}</div>` : "")
    + `</div>`;
}
// Android kiosk displays (#160): page, brightness, screen on/off and orientation; Blackout follows the fleet
function putDisplay(name, body){ return put(`/api/fleet/displays/${encodeURIComponent(name)}`, body); }
function changePage(name, current){
  const url = prompt(`Page for ${name}:`, current || "https://");
  if (url && url !== current) putDisplay(name, { url });
}
function displaysSection(){
  if (!displays.length) return "";
  return `<h1 style="margin-top:26px">Displays</h1><div class="sub">${displays.filter(d => d.Online).length} of ${displays.length} online`
    + (fleetBlackout == null ? "" : ` · fleet Blackout ${fleetBlackout ? "on" : "off"}`) + `</div><div class="cards">` + displays.map(d => {
    const s = d.Status || {}, N = esc(JSON.stringify(d.Name)).replace(/'/g, "&#39;"), id = "d-" + d.Name.replace(/[^A-Za-z0-9]/g, "");
    const where = !d.Online ? `offline${d.Error ? " · " + d.Error : ""}` : [s.Blackout ? "blackout" : s.ScreenOn ? "on" : "screen off",
      s.BatteryPercent != null ? `battery ${s.BatteryPercent}%${s.Charging ? " ⚡" : ""}` : null, s.Version ? `v${s.Version}` : null].filter(Boolean).join(" · ");
    return `<div class="card light">
      <div class="row"><span class="dot ${d.Online ? (d.SyncError ? "warn" : "ok") : "bad"}"></span><span class="cname">${esc(d.Name)}</span><span class="cmeta">${esc(where)}</span></div>
      ${d.Online ? `<div class="sub" style="margin:8px 0 0;word-break:break-all">${esc(s.Url)}</div>
      <div class="ctl"><label>Screen</label><div class="seg">
        <button class="${s.ScreenOn ? "on" : ""}" onclick='putDisplay(${N}, {screenOn:true})'>On</button>
        <button class="${s.ScreenOn ? "" : "on"}" onclick='putDisplay(${N}, {screenOn:false})'>Off</button>
        <button onclick='changePage(${N}, ${esc(JSON.stringify(s.Url || "")).replace(/'/g, "&#39;")})'>Change page</button></div></div>
      <div class="ctl"><label>Brightness</label><input type="range" min="0" max="100" value="${s.Brightness ?? 100}"
        oninput='document.getElementById("${id}-b").textContent=this.value+"%"' onchange='putDisplay(${N}, {brightness:+this.value})'><span class="val" id="${id}-b">${s.Brightness ?? 100}%</span></div>
      <div class="ctl"><label>Orientation</label><div class="seg">${["portrait","landscape","auto"].map(o =>
        `<button class="${s.Orientation === o ? "on" : ""}" onclick='putDisplay(${N}, {orientation:"${o}"})'>${o[0].toUpperCase() + o.slice(1)}</button>`).join("")}</div></div>
      ${d.FollowBlackout ? "" : `<div class="note">Doesn't follow the fleet's Blackout.</div>`}
      ${d.SyncError ? `<div class="note">${esc(d.SyncError)}</div>` : ""}` : ""}</div>`;
  }).join("") + "</div>";
}
// the DeviceMaster version a server runs, as "v157" (#181)
function dmVersion(m){ return m.Version ? "v" + m.Version.split("+")[0].split(".")[0] : ""; }
function machinePage(m){
  const d = detail && detail.summary && detail.summary.Name === m.Name ? detail.status : null;
  const meta = [m.MachineName, m.Platform, dmVersion(m)].filter(Boolean).join(" · ");
  let html = `<h1>${esc(m.Name)}${badge(m)}</h1><div class="sub">${esc(seen(m))}${meta ? " · " + esc(meta) : ""}</div>
    <div class="seg" style="margin:0 0 14px 2px">${m.Online ? `<a class="openfull" href="/m/${encodeURIComponent(m.Name)}/">Open full controls →</a>
      <button onclick='updateNow(${JSON.stringify(m.Name)})'>⇪ Update</button><button onclick='powerAct(${JSON.stringify(m.Name)}, "reboot")'>↻ Reboot</button><button onclick='powerAct(${JSON.stringify(m.Name)}, "off")'>⏻ Shut down</button>` : (m.CanWake ? `<button onclick='powerAct(${JSON.stringify(m.Name)}, "on")'>⏻ Power on</button>` : "")}</div>
    <div class="card">${stats(m, true)}${banners(m)}
      <div class="sub" style="margin:12px 0 0">Fans follow ${esc(m.Source || "—")}${m.SourceTemperatureC != null ? ` at ${m.SourceTemperatureC.toFixed(1)} °C` : ""} · ${esc(m.Mode || "")}</div>
      ${caps(m.Capabilities)}</div>${machineSectionCard("cooling","Cooling",m)}${machineLightingCard(m)}${machineSectionCard("screens","Screens",m)}`;
  if (d && d.Warnings && d.Warnings.length) html += `<div class="card" style="margin-top:14px"><b>Warnings</b><ul class="warn">${d.Warnings.map(w => `<li>${esc(w)}</li>`).join("")}</ul></div>`;
  if (d && d.Notes && d.Notes.length) html += `<div class="sub" style="margin-top:12px">${d.Notes.map(n => `ℹ ${esc(n)}`).join("<br>")}</div>`; // settled facts, not warnings
  if (d && d.Devices && d.Devices.length) html += `<div class="card" style="margin-top:14px"><b>Devices</b><table><tr><th>Device</th><th>Family</th><th>RPM</th><th>Duty</th></tr>` +
    d.Devices.map(x => `<tr><td>${esc(x.Name)}</td><td>${esc(x.Family)}</td><td>${x.Rpm ?? "—"}</td><td>${x.AppliedDutyPercent}%</td></tr>`).join("") + "</table></div>";
  return html;
}
async function updateNow(name){
  if (!confirm(`Update ${name} now? DeviceMaster installs the newest release and restarts (fans and lighting blip).`)) return;
  const r = await opWrite(`/api/fleet/machines/${encodeURIComponent(name)}/update`, { method:"POST" });
  const b = await r.json().catch(() => ({}));
  alert(r.ok ? `${name}: checking for updates — it installs a newer release right away` : `${name}: ${b.error || "failed (" + r.status + ")"}`);
}
async function powerAct(name, action){
  const words = { off: "Shut down", reboot: "Reboot", on: "Power on" };
  if (!confirm(`${words[action]} ${name}?`)) return;
  const r = await opWrite(`/api/fleet/machines/${encodeURIComponent(name)}/power`, { method:"POST", headers:{"Content-Type":"application/json"}, body: JSON.stringify({ action }) });
  const b = await r.json().catch(() => ({}));
  alert(r.ok ? `${name}: ${b.how || (action === "on" ? "wake packet sent" : "done")}` : `${name}: ${b.error || "failed (" + r.status + ")"}`);
  refresh();
}
function render(){
  sidebar();
  if (editing) return; // never redraw under a slider being dragged
  const m = machines.find(x => x.Name === selected);
  document.getElementById("main").innerHTML = m ? machinePage(m) : overview();
}
document.addEventListener("pointerdown", e => { if (e.target.closest && e.target.closest(".light")) editing = true; });
document.addEventListener("pointerup", () => setTimeout(() => editing = false, 400));
document.addEventListener("focusin", e => { if (e.target.type === "color" || e.target.type === "number") editing = true; });
document.addEventListener("focusout", e => { if (e.target.type === "number") setTimeout(() => editing = false, 300); });
document.addEventListener("change", e => { if (e.target.type === "color") editing = false; });
function pick(name){ selected = name; detail = null; history.replaceState(null, "", name ? "#" + encodeURIComponent(name) : "#"); render(); refresh(); }
async function refresh(){
  try {
    machines = await (await fetch("/api/fleet/machines")).json();
    settings = await (await fetch("/api/fleet/settings")).json();
    const ds = await (await fetch("/api/fleet/displays")).json();
    displays = ds.displays || []; fleetBlackout = ds.fleetBlackout;
    selfheal = await (await fetch("/api/fleet/selfheal")).json().catch(() => ({}));
    if (selected) detail = await (await fetch("/api/fleet/machines/" + encodeURIComponent(selected))).json();
    render();
  } catch { document.getElementById("alldot").className = "dot bad"; }
}
selected = location.hash.length > 1 ? decodeURIComponent(location.hash.slice(1)) : null;
refresh(); setInterval(refresh, 2000);
</script>
</body>
</html>
""";
}
