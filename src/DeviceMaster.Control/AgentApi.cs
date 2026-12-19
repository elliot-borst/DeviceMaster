using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeviceMaster.Control;

/// <summary>What the agent API needs from the app it runs in (the Windows window or the headless loop).</summary>
public interface IAgentHost
{
    /// <summary>The loop's latest status (capabilities included).</summary>
    ControlStatus Status { get; }

    /// <summary>The fleet-shared slice of the settings this machine runs now.</summary>
    FleetProfile ReadProfile();

    /// <summary>Applies and persists a profile through the local clamps; true when anything changed.</summary>
    bool ApplyProfile(FleetProfile profile);

    /// <summary>
    /// Starts an update check now. <paramref name="now"/> false: as the app's own periodic check
    /// does (it still waits while the machine is busy gaming); true: exactly what the app's Check for
    /// Updates button does, installing at once (#110). False when this app updates some other way
    /// (the Linux containers).
    /// </summary>
    bool RequestUpdateCheck(bool now) => false;

    /// <summary>
    /// Installs the operating system's pending updates (#193); returns how it was started, or null when this
    /// machine can't (no install helper, Unraid). Never reboots: a restart stays pending for the owner.
    /// </summary>
    string? RequestOsUpdate(string reason) => null;

    /// <summary>The machine's whole settings as JSON (phase 5: the full per-server page). Null = not offered.</summary>
    string? ReadSettingsJson() => null;

    /// <summary>
    /// Applies a dashboard patch (the <see cref="ConfigPatcher"/> format the web page sends) to the
    /// machine's settings, persists it, and returns what changed. Null = not offered.
    /// </summary>
    IReadOnlyList<string>? PatchSettings(string patchJson, out bool invalid)
    {
        invalid = false;
        return null;
    }

    /// <summary>Starts a clean shutdown (#49). Returns a short description, or null when this machine can't.</summary>
    string? RequestShutdown(string reason) => null;

    /// <summary>Starts a clean reboot (#52). Returns a short description, or null when this machine can't.</summary>
    string? RequestReboot(string reason) => null;

    /// <summary>Withdraws a pending shutdown or reboot. True when one was cancelled.</summary>
    bool CancelShutdown() => false;

    /// <summary>
    /// Self-heal (#177): asks this host's restart helper to restart the DeviceMaster services here (the agent
    /// and the hub beside it), e.g. because the active hub found the hub on this host frozen. Returns a short
    /// description, or null when this machine has no restart helper (Windows: its own watchdogs do this).
    /// </summary>
    string? RequestServiceRestart(string reason) => null;

    /// <summary>The last frame this machine's Turzx screen was sent (#213); null = this app keeps none.</summary>
    TurzxPreview? TurzxPreview => null;
}

/// <summary>
/// The fleet agent API (#33 phase 2), identical on Windows and Linux. Every route needs
/// <c>Authorization: Bearer &lt;agent token&gt;</c>; a machine without a token serves no API at all.
/// Control never depends on it: the API only reads status and hands settings to the same
/// clamped path the local editors use.
/// <list type="bullet">
/// <item><c>GET /api/v1/info</c> — name, platform, build, capabilities</item>
/// <item><c>GET /api/v1/status</c> — the loop status</item>
/// <item><c>GET /api/v1/profile</c> — the profile in force, with its revision</item>
/// <item><c>PUT /api/v1/profile</c> — apply a whole profile; answers with the profile now in force</item>
/// <item><c>POST /api/v1/power/shutdown|reboot|cancel|wake</c> — clean shutdown / reboot (cancellable), Wake-on-LAN</item>
/// <item><c>POST /api/v1/update-check</c> — check for (and install) a new release now; header <c>X-DeviceMaster-Update: now</c>
/// presses the app's Check for Updates button (no wait while gaming, #110); 501 where the app isn't self-updating</item>
/// <item><c>POST /api/v1/service/restart</c> — self-heal (#177): the host's restart helper restarts the agent and the
/// hub beside it; 501 where there is none</item>
/// <item><c>GET /api/v1/turzx/frame</c> — the last frame the Turzx screen was sent, as an upright landscape
/// <c>image/jpeg</c> (#213); 404 with <c>state</c> "off" (the screen is dark) or "none" (no picture)</item>
/// </list>
/// </summary>
public sealed class AgentApi
{
    public const string Prefix = "/api/v1/";
    public const int ApiVersion = 1;
    private const int MaxBodyBytes = 64 * 1024;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly IAgentHost _host;
    private readonly byte[] _token;
    private readonly Action<string>? _log;

    public AgentApi(IAgentHost host, string token, Action<string>? log = null)
    {
        _host = host;
        _token = Encoding.UTF8.GetBytes(token);
        _log = log;
    }

    /// <summary>A short, stable fingerprint of a profile: the hub compares it to decide whether to push.</summary>
    public static string Revision(FleetProfile profile) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(profile, Json))))[..12].ToLowerInvariant();

    /// <summary>
    /// True for a POST or PUT that carries neither a Content-Length nor a chunked body: the request the Linux
    /// HttpListener answers 411 to by itself (#49). Such a request must never be acted on. Goes by the header
    /// itself: the Linux listener reports ContentLength64 = 0 for such a request, not -1.
    /// </summary>
    public static bool LengthRequired(string method, string? contentLengthHeader, string? transferEncoding) =>
        (string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase) || string.Equals(method, "PUT", StringComparison.OrdinalIgnoreCase))
        && string.IsNullOrEmpty(contentLengthHeader)
        && !(transferEncoding?.Contains("chunked", StringComparison.OrdinalIgnoreCase) ?? false);

    /// <summary>Handles the request when it is an API route (true); leaves anything else to the caller.</summary>
    public bool TryHandle(HttpListenerContext ctx)
    {
        var path = ctx.Request.Url?.AbsolutePath ?? "/";
        if (!path.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            if (LengthRequired(ctx.Request.HttpMethod, ctx.Request.Headers["Content-Length"], ctx.Request.Headers["Transfer-Encoding"]))
            {
                // A POST/PUT with neither Content-Length nor chunked encoding. The Linux (managed) HttpListener has
                // already answered 411 on its own and disposed the response, but it still hands us the context, so
                // without this check a bare `curl -X POST .../power/shutdown` shut the machine down anyway (#49).
                // Never act on it (checked before the token, so no log line). Windows' http.sys answers 411 itself and
                // never hands such a request over; the 411 below is only a fallback.
                try
                {
                    Respond(ctx, 411, new { error = "Content-Length required (send an empty body: Content-Length: 0)" });
                }
                catch (ObjectDisposedException)
                {
                    // the listener already sent its own 411
                }

                return true;
            }

            if (!Authorized(ctx.Request))
            {
                Respond(ctx, 401, new { error = "unauthorized" });
                return true;
            }


            var route = path[Prefix.Length..];
            switch ((ctx.Request.HttpMethod, route))
            {
                case ("GET", "info"):
                    var status = _host.Status;
                    Respond(ctx, 200, new
                    {
                        apiVersion = ApiVersion,
                        name = status.Capabilities.MachineName,
                        platform = status.Capabilities.Platform,
                        version = status.Version,
                        commit = status.Commit,
                        capabilities = status.Capabilities,
                    });
                    break;
                case ("GET", "status"):
                    Respond(ctx, 200, _host.Status);
                    break;
                case ("GET", "turzx/frame"):
                    HandleTurzxFrame(ctx);
                    break;
                case ("GET", "profile"):
                    var profile = _host.ReadProfile();
                    Respond(ctx, 200, new { revision = Revision(profile), profile });
                    break;
                case ("GET", "settings"):
                    if (_host.ReadSettingsJson() is { } settingsJson)
                    {
                        RespondRaw(ctx, 200, settingsJson);
                    }
                    else
                    {
                        Respond(ctx, 501, new { error = "settings are not offered by this machine" });
                    }

                    break;
                case ("PATCH", "settings"):
                    HandlePatch(ctx);
                    break;
                case ("POST", "power/shutdown"):
                    if (_host.RequestShutdown(ctx.Request.Headers["X-DeviceMaster-Reason"] ?? "fleet hub") is { } how)
                    {
                        _log?.Invoke($"agent api: shutdown requested ({how})");
                        Respond(ctx, 202, new { started = true, how });
                    }
                    else
                    {
                        Respond(ctx, 501, new { error = "this machine has no shutdown path set up" });
                    }

                    break;
                case ("POST", "power/reboot"):
                    if (_host.RequestReboot(ctx.Request.Headers["X-DeviceMaster-Reason"] ?? "fleet hub") is { } rebootHow)
                    {
                        _log?.Invoke($"agent api: reboot requested ({rebootHow})");
                        Respond(ctx, 202, new { started = true, how = rebootHow });
                    }
                    else
                    {
                        Respond(ctx, 501, new { error = "this machine has no reboot path set up" });
                    }

                    break;
                case ("POST", "power/cancel"):
                    Respond(ctx, 200, new { cancelled = _host.CancelShutdown() });
                    break;
                case ("POST", "power/wake"):
                    HandleWake(ctx);
                    break;
                case ("POST", "update-check"):
                    var updateNow = string.Equals(ctx.Request.Headers["X-DeviceMaster-Update"], "now", StringComparison.OrdinalIgnoreCase);
                    if (_host.RequestUpdateCheck(updateNow))
                    {
                        _log?.Invoke(updateNow ? "agent api: update now requested (Check for Updates)" : "agent api: update check requested");
                        Respond(ctx, 202, new { started = true, now = updateNow });
                    }
                    else
                    {
                        Respond(ctx, 501, new { error = "this machine has no update helper set up (it is updated by redeploying it)" });
                    }

                    break;
                case ("POST", "os-update"):
                    if (_host.RequestOsUpdate(ctx.Request.Headers["X-DeviceMaster-Reason"] ?? "fleet hub") is { } osHow)
                    {
                        _log?.Invoke($"agent api: OS update requested ({osHow})");
                        Respond(ctx, 202, new { started = true, how = osHow });
                    }
                    else
                    {
                        Respond(ctx, 501, new { error = "this machine can't install its OS updates from the fleet" });
                    }

                    break;
                case ("POST", "service/restart"):
                    if (_host.RequestServiceRestart(ctx.Request.Headers["X-DeviceMaster-Reason"] ?? "fleet hub self-heal") is { } restartHow)
                    {
                        _log?.Invoke($"agent api: service restart requested ({restartHow})");
                        Respond(ctx, 202, new { started = true, how = restartHow });
                    }
                    else
                    {
                        Respond(ctx, 501, new { error = "this machine has no restart helper set up" });
                    }

                    break;
                case ("PUT", "profile"):
                    HandlePut(ctx);
                    break;
                default:
                    Respond(ctx, 404, new { error = "not found" });
                    break;
            }
        }
        catch (Exception ex)
        {
            _log?.Invoke($"agent api: {ctx.Request.HttpMethod} {path} failed: {ex.Message}");
            try
            {
                Respond(ctx, 500, new { error = "internal error" });
            }
            catch
            {
                // connection already gone
            }
        }

        return true;
    }

    private void HandlePut(HttpListenerContext ctx)
    {
        if (ctx.Request.ContentLength64 > MaxBodyBytes)
        {
            Respond(ctx, 413, new { error = "payload too large" });
            return;
        }

        FleetProfile? incoming;
        try
        {
            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            var body = reader.ReadToEnd();
            if (body.Length > MaxBodyBytes)
            {
                Respond(ctx, 413, new { error = "payload too large" });
                return;
            }

            incoming = JsonSerializer.Deserialize<FleetProfile>(body, Json);
        }
        catch (JsonException ex)
        {
            Respond(ctx, 400, new { error = $"invalid profile: {ex.Message}" });
            return;
        }

        if (incoming is null)
        {
            Respond(ctx, 400, new { error = "empty profile" });
            return;
        }

        var changed = _host.ApplyProfile(incoming);
        var now = _host.ReadProfile(); // what actually runs, after the local clamps
        if (changed)
        {
            _log?.Invoke($"agent api: fleet profile applied (revision {Revision(now)})");
        }

        Respond(ctx, 200, new { changed, revision = Revision(now), profile = now });
    }

    private void HandlePatch(HttpListenerContext ctx)
    {
        string body;
        using (var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
        {
            body = reader.ReadToEnd();
        }

        if (body.Length > MaxBodyBytes)
        {
            Respond(ctx, 413, new { error = "payload too large" });
            return;
        }

        var applied = _host.PatchSettings(body, out var invalid);
        if (applied is null)
        {
            Respond(ctx, 501, new { error = "settings are not offered by this machine" });
        }
        else if (invalid)
        {
            Respond(ctx, 400, new { ok = false, error = "invalid json" });
        }
        else
        {
            if (applied.Count > 0)
            {
                _log?.Invoke("agent api: settings changed: " + string.Join(", ", applied));
            }

            Respond(ctx, 200, new { ok = true, applied });
        }
    }

    /// <summary>Wake-on-LAN from this machine's LAN: body {"mac":"aa:bb:cc:dd:ee:ff"}.</summary>
    private void HandleWake(HttpListenerContext ctx)
    {
        try
        {
            using var doc = JsonDocument.Parse(new StreamReader(ctx.Request.InputStream, Encoding.UTF8).ReadToEnd());
            var mac = WakeOnLan.ParseMac(doc.RootElement.TryGetProperty("mac", out var m) ? m.GetString() : null);
            if (mac is null)
            {
                Respond(ctx, 400, new { error = "mac must be six hex bytes" });
                return;
            }

            WakeOnLan.Send(mac);
            _log?.Invoke($"agent api: wake-on-LAN sent to {Convert.ToHexString(mac)}");
            Respond(ctx, 202, new { sent = true });
        }
        catch (JsonException)
        {
            Respond(ctx, 400, new { error = "invalid json" });
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            Respond(ctx, 502, new { error = $"couldn't broadcast ({ex.Message})" });
        }
    }

    /// <summary>The Turzx screen's last frame (#213): the JPEG, or 404 saying why there is none.</summary>
    private void HandleTurzxFrame(HttpListenerContext ctx)
    {
        var (state, jpeg) = _host.TurzxPreview?.Read() ?? (TurzxPreviewState.None, null);
        if (state != TurzxPreviewState.Frame || jpeg is null)
        {
            var off = state == TurzxPreviewState.Off;
            Respond(ctx, 404, new { error = off ? "screen off" : "no preview", state = off ? "off" : "none" });
            return;
        }

        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = "image/jpeg";
        ctx.Response.AddHeader("Cache-Control", "no-store");
        ctx.Response.ContentLength64 = jpeg.Length;
        ctx.Response.OutputStream.Write(jpeg);
        ctx.Response.Close();
    }

    private static void RespondRaw(HttpListenerContext ctx, int status, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.AddHeader("Cache-Control", "no-store");
        ctx.Response.ContentLength64 = bytes.Length;
        ctx.Response.OutputStream.Write(bytes);
        ctx.Response.Close();
    }

    /// <summary>True if the request carries this machine's agent token (the same constant-time check
    /// the <c>/api/v1</c> guard uses). Lets a sibling listener — the dashboard's <c>POST /config.json</c>
    /// — require the same credential for writes without duplicating the comparison. (#146)</summary>
    public bool CarriesAgentToken(HttpListenerRequest request) => Authorized(request);

    private bool Authorized(HttpListenerRequest request)
    {
        var header = request.Headers["Authorization"];
        const string scheme = "Bearer ";
        if (_token.Length == 0 || header is null || !header.StartsWith(scheme, StringComparison.Ordinal))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(header[scheme.Length..].Trim()), _token);
    }

    private static void Respond(HttpListenerContext ctx, int status, object body)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(body, body.GetType(), Json);
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.AddHeader("Cache-Control", "no-store");
        ctx.Response.ContentLength64 = bytes.Length;
        ctx.Response.OutputStream.Write(bytes);
        ctx.Response.Close();
    }
}

/// <summary>
/// The agent token: a random secret in a file beside the config, created on first start with
/// owner-only permissions. The hub holds a copy per machine. Never logged, never in the config.
/// </summary>
public static class AgentToken
{
    public static string LoadOrCreate(string path, Action<string>? log = null)
    {
        if (File.Exists(path))
        {
            var existing = File.ReadAllText(path).Trim();
            if (existing.Length >= 32)
            {
                return existing;
            }
        }

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        // Create the file owner-only from the start: writing then chmod'ing left a brief window where
        // the token was world-readable, so a second local user could race in and read it (#151).
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite; // 600
        }
        using (var fs = new FileStream(path, options))
        {
            fs.Write(Encoding.UTF8.GetBytes(token + "\n"));
        }

        log?.Invoke($"agent api: created a new agent token at {path} (give it to the fleet hub)");
        return token;
    }
}
