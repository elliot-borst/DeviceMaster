using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using DeviceMaster.Control;

namespace DeviceMaster.App.Headless;

/// <summary>
/// Tiny dependency-free dashboard for the control loop (System.Net.HttpListener only):
/// serves a single auto-refreshing HTML page and the live status JSON. Plain HTTP by
/// design — reached over the tailnet (encrypted end-to-end) or the trusted home LAN.
/// </summary>
public sealed class HeadlessWebServer : IDisposable
{
    private readonly HeadlessLoop _loop;
    private readonly int _port;
    private readonly HttpListener _listener;
    private readonly Thread _thread;
    private readonly Action<string> _log;
    private readonly string _configPath;
    private readonly object _configLock = new();
    private readonly AgentApi _agentApi;

    /// <summary>Browser sign-ins made with the agent token (#244): an HttpOnly cookie instead of the token in the page.</summary>
    private readonly BrowserSessions _sessions = new("dm-agent-session");

    /// <summary>The fleet agent API (#33) on top of this machine's config file.</summary>
    private sealed class Host(HeadlessWebServer server) : IAgentHost
    {
        public ControlStatus Status => server._loop.Status;

        public TurzxPreview? TurzxPreview => server._loop.TurzxPreview;

        public FleetProfile ReadProfile() => FleetProfile.From(HeadlessConfig.Load(server._configPath).Control);

        public string? RequestShutdown(string reason) =>
            HeadlessConfig.Load(server._configPath).ShutdownRequestDir is { Length: > 0 } dir && ShutdownRequest.Write(dir, reason)
                ? "host shutdown helper"
                : null;

        public string? RequestReboot(string reason) =>
            HeadlessConfig.Load(server._configPath).ShutdownRequestDir is { Length: > 0 } dir && ShutdownRequest.Write(dir, reason, reboot: true)
                ? "host reboot helper"
                : null;

        // the host's update helper installs the newest release and restarts this agent (#110)
        public bool RequestUpdateCheck(bool now) =>
            HeadlessConfig.Load(server._configPath).ShutdownRequestDir is { Length: > 0 } dir
            && UpdateRequest.Write(dir, now ? "update now (fleet hub)" : "update check (fleet hub)");

        // the host's os-update-install.sh runs the package manager (#193); only where it can (its report says so)
        public string? RequestOsUpdate(string reason) =>
            HeadlessConfig.Load(server._configPath).ShutdownRequestDir is { Length: > 0 } dir
            && OsUpdateStatus.ReadFile(Path.Combine(dir, "os-updates.json")) is { CanInstall: true }
            && OsUpdateRequest.Write(dir, reason)
                ? "host OS update helper"
                : null;

        public bool CancelShutdown() =>
            HeadlessConfig.Load(server._configPath).ShutdownRequestDir is { Length: > 0 } dir && ShutdownRequest.Cancel(dir);

        // self-heal (#177): the host's restart helper restarts this agent and the hub beside it
        public string? RequestServiceRestart(string reason) =>
            HeadlessConfig.Load(server._configPath).ShutdownRequestDir is { Length: > 0 } dir && RestartRequest.Write(dir, reason)
                ? "host restart helper"
                : null;

        public string? ReadSettingsJson() =>
            System.Text.Json.JsonSerializer.Serialize(HeadlessConfig.Load(server._configPath).Control, AgentApi.Json);

        public IReadOnlyList<string>? PatchSettings(string patchJson, out bool invalid)
        {
            lock (server._configLock)
            {
                var cfg = HeadlessConfig.Load(server._configPath);
                var applied = ConfigPatcher.ApplyPatch(cfg.Control, patchJson, out invalid);
                if (applied.Count > 0)
                {
                    var tmp = server._configPath + ".tmp";
                    File.WriteAllText(tmp, cfg.Save());
                    File.Move(tmp, server._configPath, overwrite: true); // the loop hot-reloads it
                }

                return applied;
            }
        }

        public bool ApplyProfile(FleetProfile profile)
        {
            lock (server._configLock)
            {
                var cfg = HeadlessConfig.Load(server._configPath);
                if (!profile.ApplyTo(cfg.Control))
                {
                    return false;
                }

                // atomic write; the loop hot-reloads the file on its next tick
                var tmp = server._configPath + ".tmp";
                File.WriteAllText(tmp, cfg.Save());
                File.Move(tmp, server._configPath, overwrite: true);
                return true;
            }
        }
    }

    /// <param name="binds">Addresses to listen on; empty = every interface.</param>
    public HeadlessWebServer(HeadlessLoop loop, int port, Action<string> log, string configPath, IReadOnlyList<string>? binds = null)
    {
        _loop = loop;
        _port = port;
        _log = log;
        _configPath = configPath;
        var tokenPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath)) ?? ".", "agent-token");
        _agentApi = new AgentApi(new Host(this), AgentToken.LoadOrCreate(tokenPath, log), log);
        _listener = new HttpListener();
        if (binds is { Count: > 0 })
        {
            foreach (var host in binds)
            {
                _listener.Prefixes.Add($"http://{host}:{port}/");
            }
        }
        else
        {
            _listener.Prefixes.Add($"http://+:{port}/");
        }
        _thread = new Thread(Run) { IsBackground = true, Name = "web" };
    }

    public void Start()
    {
        _listener.Start();
        _thread.Start();
        _log($"web dashboard on :{_port} (page /, data /status.json, fleet agent API {AgentApi.Prefix})");
    }

    private void Run()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = _listener.GetContext();
            }
            catch
            {
                break; // listener closed
            }

            try
            {
                Handle(ctx);
            }
            catch
            {
                // keep serving
            }
        }
    }

    private void Handle(HttpListenerContext ctx)
    {
        if (_agentApi.TryHandle(ctx))
        {
            return; // /api/v1/… — token-authenticated fleet agent API
        }

        var path = ctx.Request.Url?.AbsolutePath ?? "/";
        var method = ctx.Request.HttpMethod;
        if (AgentApi.LengthRequired(method, ctx.Request.Headers["Content-Length"], ctx.Request.Headers["Transfer-Encoding"]))
        {
            // #49: the listener has already answered 411 but still hands the request over: never act on it
            try
            {
                ctx.Response.StatusCode = 411;
                ctx.Response.Close();
            }
            catch (ObjectDisposedException)
            {
            }

            return;
        }

        var handled = false;
        switch ((method, path))
        {
            case ("GET", "/") or ("GET", "/index.html"):
                ctx.Response.StatusCode = 200;
                ctx.Response.AddHeader("Cache-Control", "no-store");
                Write(ctx, "text/html; charset=utf-8", DeviceMaster.Core.Lighting.ColorPalette.Inject(DashboardHtml));
                handled = true;
                break;
            case ("GET", "/status.json"):
                ctx.Response.StatusCode = 200;
                var json = JsonSerializer.Serialize(_loop.Status, new JsonSerializerOptions { WriteIndented = false });
                Write(ctx, "application/json; charset=utf-8", json);
                handled = true;
                break;
            case ("GET", "/config.json"):
                ctx.Response.StatusCode = 200;
                Write(ctx, "application/json; charset=utf-8", File.ReadAllText(_configPath));
                handled = true;
                break;
            case ("POST", "/config.json"):
                HandleConfigPost(ctx);
                handled = true;
                break;
            case ("POST", "/api/session"):
                // #244: the dashboard trades the agent token, pasted once, for an HttpOnly session cookie
                if (_agentApi.CarriesAgentToken(ctx.Request))
                {
                    ctx.Response.StatusCode = 200;
                    ctx.Response.AddHeader("Set-Cookie", _sessions.SetCookie(_sessions.Create(), ctx.Request.Headers, ctx.Request.IsSecureConnection));
                    Write(ctx, "application/json; charset=utf-8", "{\"ok\":true}");
                }
                else
                {
                    ctx.Response.StatusCode = 403;
                    Write(ctx, "application/json; charset=utf-8", "{\"ok\":false,\"needToken\":true,\"error\":\"that isn't this machine's agent token\"}");
                }

                handled = true;
                break;
        }

        if (!handled)
        {
            ctx.Response.StatusCode = 404;
            Write(ctx, "text/plain; charset=utf-8", "not found");
        }
    }

    /// <summary>
    /// Applies a dashboard patch to the config file (whitelisted fields only, clamped).
    /// The loop hot-reloads the file on its next tick — the change takes effect within ~1 s.
    /// </summary>
    private void HandleConfigPost(HttpListenerContext ctx)
    {
        // Writes need the agent token (#146). GET /config.json and /status.json stay open so the
        // dashboard still renders on the trusted tailnet/LAN; only changes require the credential.
        // The 403 { needToken } shape matches the dashboard's opWrite helper, which then prompts for
        // the token, signs in with it (an HttpOnly session cookie, #244) and retries — the same flow as the hub operator token (#145).
        if (!_agentApi.CarriesAgentToken(ctx.Request)
            && !(_sessions.Valid(ctx.Request.Headers["Cookie"]) && BrowserSessions.SameOrigin(ctx.Request.Headers)))
        {
            ctx.Response.StatusCode = 403;
            Write(ctx, "application/json; charset=utf-8", "{\"ok\":false,\"needToken\":true,\"error\":\"changes need the agent token (in this machine's agent-token file)\"}");
            return;
        }

        // Read at most the limit (+1 to detect overflow) rather than buffering the whole body first:
        // an unauthenticated POST with a huge body would otherwise force a large allocation before
        // the size check (#149). Capping the read bounds the memory regardless of Content-Length.
        const int maxBody = 64 * 1024;
        string body;
        using (var reader = new StreamReader(ctx.Request.InputStream, ctx.Request.ContentEncoding ?? Encoding.UTF8))
        {
            var buf = new char[maxBody + 1];
            var n = 0;
            int read;
            while (n < buf.Length && (read = reader.Read(buf, n, buf.Length - n)) > 0)
            {
                n += read;
            }

            if (n > maxBody)
            {
                ctx.Response.StatusCode = 413;
                Write(ctx, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"payload too large\"}");
                return;
            }

            body = new string(buf, 0, n);
        }

        lock (_configLock)
        {
            var cfg = HeadlessConfig.Load(_configPath);
            if (cfg is null)
            {
                ctx.Response.StatusCode = 500;
                Write(ctx, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"config load failed\"}");
                return;
            }

            var applied = ConfigPatcher.ApplyPatch(cfg.Control, body, out var invalid);
            if (invalid)
            {
                ctx.Response.StatusCode = 400;
                Write(ctx, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"invalid json\"}");
                return;
            }

            if (applied.Count == 0)
            {
                Write(ctx, "application/json; charset=utf-8", "{\"ok\":true,\"applied\":[]}");
                return;
            }

            // atomic write — a half-written config must never be what the loop reloads
            var tmp = _configPath + ".tmp";
            File.WriteAllText(tmp, cfg.Save());
            File.Move(tmp, _configPath, overwrite: true);
            _log("web: config updated: " + string.Join(", ", applied));

            var payload = "{\"ok\":true,\"applied\":["
                + string.Join(",", applied.Select(a => "\"" + a + "\""))
                + "]}";
            Write(ctx, "application/json; charset=utf-8", payload);
        }
    }

    private static void Write(HttpListenerContext ctx, string contentType, string body)
    {
        ctx.Response.ContentType = contentType;
        var bytes = Encoding.UTF8.GetBytes(body);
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
        }
        catch
        {
            // shutting down
        }
    }

    /// <summary>Single-page dashboard (side-menu layout mirroring the Windows UI): live status + config controls.</summary>
    /// <remarks>Also served by the fleet hub for each server at /m/{name}/: every request is relative.</remarks>
    public const string DashboardHtml = DeviceMaster.Hub.AgentDashboardPage.Html;
}