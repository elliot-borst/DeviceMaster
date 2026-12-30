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
/// <item><c>GET /api/fleet/machines/{name}/turzx/frame</c> — what its Turzx screen shows (#213), a JPEG</item>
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

    /// <summary>Browser sign-ins made with the operator token (#244): an HttpOnly cookie instead of the token in the page.</summary>
    private readonly BrowserSessions _sessions = new("dm-hub-session");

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

        if (path == "/api/session" && !fromPeer)
        {
            HandleSignIn(ctx);
            return;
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
        if (path == "/manifest.webmanifest") { Send(ctx, 200, "application/manifest+json; charset=utf-8", WebIcon.Manifest); return; }
        if (path == "/icon.svg") { Send(ctx, 200, "image/svg+xml; charset=utf-8", WebIcon.Svg); return; }
        if (path == "/icon-180.png") { SendBytes(ctx, 200, "image/png", WebIcon.Png180); return; }
        if (path == "/icon-512.png") { SendBytes(ctx, 200, "image/png", WebIcon.Png512); return; }
        if (path is "/" or "/index.html" or "/display" or "/display/")
        {
            // one dashboard everywhere (#200): /display is the same page with the wall display's clock (kiosk look)
            SendPage(ctx, DeviceMaster.Core.Lighting.ColorPalette.Inject(HubDashboardPage.Html));
        }
        else if (path == "/api/fleet/machines")
        {
            Json(ctx, 200, _hub.Machines.Select(m => m.Summarize(now) with { CanWake = _hub.CanWake(m.Name) }));
        }
        else if (path is "/screens" or "/screens/")
        {
            SendPage(ctx, HubScreensPage.Html); // fleet Screens (#202)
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
        else if (path.StartsWith("/api/fleet/machines/", StringComparison.Ordinal) && path.EndsWith(TurzxFrameSuffix, StringComparison.Ordinal)
                 && path.Length > "/api/fleet/machines/".Length + TurzxFrameSuffix.Length)
        {
            // the Screens page's live preview (#213): read-only, through the hub's short per-machine cache.
            // Answered off the listener thread: a frozen agent (#177) must never hold up every other request.
            var name = Uri.UnescapeDataString(path["/api/fleet/machines/".Length..^TurzxFrameSuffix.Length]);
            var fresh = ctx.Request.QueryString["fresh"] == "1";
            _ = Task.Run(() => SendTurzxFrameAsync(ctx, name, fresh));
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
                SendPage(ctx, DeviceMaster.Core.Lighting.ColorPalette.Inject(AgentDashboardPage.Html));
                return;

            case ("GET", "status.json"):
            {
                var (status, body) = _hub.ForwardAsync(name, HttpMethod.Get, "status").GetAwaiter().GetResult();
                if (status != 200)
                {
                    Send(ctx, status, "application/json; charset=utf-8", AgentError(name, status, body)); // #241: never the agent's own body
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
                var (outStatus, outBody) = RetypeAgentSettings(name, status, body);
                Send(ctx, outStatus, "application/json; charset=utf-8", outBody);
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
                var (outStatus, outBody) = RetypeAgentPatchAnswer(name, status, body);
                if (outStatus == 200 && _hub.Store is { } store)
                {
                    using var doc = JsonDocument.Parse(outBody);
                    var applied = doc.RootElement.TryGetProperty("applied", out var a) ? a.EnumerateArray().Select(x => x.GetString()).ToList() : [];
                    if (applied.Count > 0)
                    {
                        store.Audit(user, $"{name}: {string.Join(", ", applied)}");
                    }
                }

                Send(ctx, outStatus, "application/json; charset=utf-8", outBody);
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

        // the operator token itself, or (#244) a browser signed in with it, writing from one of this hub's own pages
        if (_operator is not null
            && (_operator.Matches(auth) || (_sessions.Valid(ctx.Request.Headers["Cookie"]) && BrowserSessions.SameOrigin(ctx.Request.Headers))))
        {
            // the human's tailnet identity (if serve provided it) is the audit name, else just "operator"
            return ctx.Request.Headers["Tailscale-User-Login"] is { Length: > 0 } login ? login : "operator";
        }

        // opted in (#170): only tailscale serve can reach this listener, so its login header is the real user.
        // Belt and braces: the request must also come from loopback (serve proxies from there). serve adds the
        // header to every request from the user's device, whichever site made it, so (#251) the write must also
        // come from one of this hub's own pages, as the cookie path above requires.
        if (_trustTailscaleIdentity
            && IPAddress.IsLoopback(ctx.Request.RemoteEndPoint.Address)
            && BrowserSessions.SameOrigin(ctx.Request.Headers)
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

    /// <summary>
    /// <c>POST /api/session</c> (#244): a dashboard trades the operator token, pasted once, for an HttpOnly session cookie,
    /// so the page never keeps the token where its script could read it. Only the operator token signs in.
    /// </summary>
    private void HandleSignIn(HttpListenerContext ctx)
    {
        if (ctx.Request.HttpMethod != "POST")
        {
            Send(ctx, 405, "text/plain; charset=utf-8", "POST");
            return;
        }

        if (_operator is null || !_operator.Matches(ctx.Request.Headers["Authorization"]))
        {
            Json(ctx, 403, new { ok = false, needToken = true, error = "that isn't the hub operator token" });
            return;
        }

        ctx.Response.AddHeader("Set-Cookie", _sessions.SetCookie(_sessions.Create(), ctx.Request.Headers, ctx.Request.IsSecureConnection));
        Json(ctx, 200, new { ok = true });
    }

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
            : DeviceMaster.Core.Lighting.RainbowEffect.IsCustom(p.RgbEffect)
                ? $"{DeviceMaster.Core.Lighting.RainbowEffect.DisplayName(p.RgbEffect)} speed {p.RgbSpeed}, {p.RgbBrightness}%"
            : $"#{p.RgbR:X2}{p.RgbG:X2}{p.RgbB:X2}, {p.RgbBrightness}%",
    };

    private static void Json(HttpListenerContext ctx, int status, object body) =>
        Send(ctx, status, "application/json; charset=utf-8", JsonSerializer.Serialize(body, AgentApi.Json));

    private const string TurzxFrameSuffix = "/turzx/frame";

    private async Task SendTurzxFrameAsync(HttpListenerContext ctx, string name, bool fresh)
    {
        try
        {
            var (status, type, body) = await _hub.TurzxFrameAsync(name, fresh: fresh).ConfigureAwait(false);
            SendBytes(ctx, status, type, body);
        }
        catch (Exception ex)
        {
            _log($"hub web: turzx frame for {name} failed: {ex.Message}");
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

    /// <summary>The most settings JSON the hub accepts from one agent (#241); a real one is a few kB.</summary>
    public const int MaxAgentSettingsChars = 256 * 1024;

    /// <summary>
    /// #241 (SecurityStack DM-NET-2): an agent's <c>GET /api/v1/settings</c> answer as the machine page's
    /// <c>config.json</c>, re-typed through <see cref="ControlSettings"/> so only the fields and value types the
    /// hub knows reach the browser. A compromised host could otherwise put markup into fields the page draws
    /// (curve points) and run script in the hub's origin with the operator's rights. Anything that doesn't
    /// parse, or is too large, is a 502; an error status keeps its code with a hub-written body.
    /// </summary>
    public static (int Status, string Body) RetypeAgentSettings(string machine, int status, string body)
    {
        if (status != 200)
        {
            return (status, AgentError(machine, status, body));
        }

        if (body.Length > MaxAgentSettingsChars)
        {
            return (502, JsonSerializer.Serialize(new { ok = false, error = $"{machine} sent oversized settings" }));
        }

        ControlSettings? settings;
        try
        {
            settings = JsonSerializer.Deserialize<ControlSettings>(body, AgentApi.Json);
        }
        catch (Exception ex) when (ex is JsonException or NullReferenceException or ArgumentException or InvalidOperationException)
        {
            settings = null; // malformed JSON, or values ControlSettings' own repair code can't take (null lists)
        }

        return settings is null
            ? (502, JsonSerializer.Serialize(new { ok = false, error = $"{machine} sent settings the hub can't read" }))
            : (200, $"{{\"Control\":{JsonSerializer.Serialize(settings, AgentApi.Json)}}}");
    }

    /// <summary>
    /// A hub-written JSON error for an agent's non-200 answer (#241): only a string <c>error</c> field is kept
    /// (re-serialized, at most 300 characters; the page shows it as text), never the rest of the agent's body.
    /// </summary>
    private static string AgentError(string machine, int status, string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String)
            {
                var text = e.GetString()!;
                return JsonSerializer.Serialize(new { ok = false, error = text.Length > 300 ? text[..300] : text });
            }
        }
        catch (JsonException)
        {
        }

        return JsonSerializer.Serialize(new { ok = false, error = $"{machine} answered {status}" });
    }

    /// <summary>
    /// #241: an agent's answer to a settings PATCH, re-typed to the two fields the page reads (<c>ok</c>, and the
    /// <c>applied</c> "key=value" strings it copies back into its controls). Anything else is a 502.
    /// </summary>
    public static (int Status, string Body) RetypeAgentPatchAnswer(string machine, int status, string body)
    {
        if (status != 200)
        {
            return (status, AgentError(machine, status, body));
        }

        try
        {
            if (JsonSerializer.Deserialize<PatchAnswer>(body, AgentApi.Json) is { } answer)
            {
                return (200, JsonSerializer.Serialize(new { ok = answer.Ok, applied = answer.Applied ?? [] }));
            }
        }
        catch (JsonException)
        {
        }

        return (502, JsonSerializer.Serialize(new { ok = false, error = $"{machine} sent an answer the hub can't read" }));
    }

    private sealed record PatchAnswer(bool Ok, List<string>? Applied);

    /// <summary>
    /// The Content-Security-Policy of every hub page (#241 machine page, #243 Servers/display and Screens): scripts
    /// only with this response's nonce (no inline handlers, so markup injected into a page can't run), no plugins,
    /// no &lt;base&gt;, not framed, requests only to the hub itself. Inline styles stay allowed: the pages set them and
    /// they can't run script. Images may also be data: (icons) and blob: (the Screens page's previews).
    /// </summary>
    public static string PageCsp(string nonce) =>
        $"default-src 'self'; script-src 'nonce-{nonce}'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; " +
        "object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";

    /// <summary>Sends one of the hub's pages with a fresh script nonce and <see cref="PageCsp"/> (#241, #243).</summary>
    private static void SendPage(HttpListenerContext ctx, string html)
    {
        var nonce = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(18));
        ctx.Response.AddHeader("Content-Security-Policy", PageCsp(nonce));
        Send(ctx, 200, "text/html; charset=utf-8", WithScriptNonce(html, nonce));
    }

    /// <summary>Puts the nonce on the page's &lt;script&gt; tags (#241).</summary>
    public static string WithScriptNonce(string html, string nonce) => html.Replace("<script>", $"<script nonce=\"{nonce}\">");

    private static void Send(HttpListenerContext ctx, int status, string type, string body) =>
        SendBytes(ctx, status, type, Encoding.UTF8.GetBytes(body));

    private static void SendBytes(HttpListenerContext ctx, int status, string type, byte[] bytes)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = type;
        ctx.Response.AddHeader("Cache-Control", "no-store");
        ctx.Response.AddHeader("X-Content-Type-Options", "nosniff"); // #241: JSON is never read as HTML or script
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
}
