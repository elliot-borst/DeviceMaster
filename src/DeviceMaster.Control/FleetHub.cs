using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeviceMaster.Control;

/// <summary>One machine the hub watches: its agent API address and where its token lives.</summary>
public sealed record HubAgent
{
    /// <summary>Display name ("Gaming PC"); the agent's own machine name is shown alongside.</summary>
    public string Name { get; init; } = "";

    /// <summary>Base address of the agent, e.g. <c>http://100.64.1.2:27004</c>.</summary>
    public string Url { get; init; } = "";

    /// <summary>File holding that agent's token (mounted read-only into the hub). Never the token itself.</summary>
    public string TokenFile { get; init; } = "";

    /// <summary>Wake-on-LAN MAC of the machine's wired NIC (#49); null = can't be powered on from the fleet.</summary>
    public string? Mac { get; init; }
}

/// <summary>The hub's configuration file (#33 phase 3).</summary>
public sealed record HubConfig
{
    public List<HubAgent> Agents { get; init; } = [];

    /// <summary>Android kiosk displays (#160): polled, and darkened with the fleet's Blackout.</summary>
    public List<HubDisplay> Displays { get; init; } = [];

    /// <summary>How often each agent is asked for its status.</summary>
    public int PollMs { get; init; } = 2_000;

    /// <summary>
    /// The agent that sends Wake-on-LAN packets (#49): it must sit on the LAN with host networking —
    /// the hub's own namespace can't broadcast there. Null = power on isn't offered.
    /// </summary>
    public string? WakeVia { get; init; }

    /// <summary>SABnzbd base URL for the display (#49), e.g. http://192.168.1.5:8080; null = not shown.</summary>
    public string? SabnzbdUrl { get; init; }

    /// <summary>File holding SABnzbd's API key (mounted read-only into the hub).</summary>
    public string? SabnzbdApiKeyFile { get; init; }

    /// <summary>
    /// Failover (#68): this hub's name in the group (normally its machine name). Null, or no
    /// <see cref="Peers"/>, = a lone hub that is always active.
    /// </summary>
    public string? Self { get; init; }

    /// <summary>This hub's place in the failover order: lower runs first.</summary>
    public int Priority { get; init; }

    /// <summary>The other hubs in the failover group (their peer API URLs and priorities).</summary>
    public List<HubPeer> Peers { get; init; } = [];

    /// <summary>File holding the group's shared peer token (the same file content on every hub).</summary>
    public string? PeerTokenFile { get; init; }

    /// <summary>Port of this hub's peer API (hub-to-hub only; every request needs the peer token).</summary>
    public int PeerPort { get; init; } = 27081;

    /// <summary>
    /// Automations (#83) that may change fleet settings and power with a bearer token instead of a
    /// signed-in tailnet user, audited as "&lt;Name&gt; (automation)". Each needs a token file.
    /// </summary>
    public List<HubAutomation> Automations { get; init; } = [];

    /// <summary>
    /// File holding the operator token for dashboard writes (#145). Optional: if unset, the hub uses
    /// <c>operator-token</c> next to its fleet-state file, generating it on first start. A human's
    /// writes carry this token; the Tailscale-User-Login header only names them in the audit log.
    /// </summary>
    public string? OperatorTokenFile { get; init; }

    /// <summary>
    /// Trust the Tailscale-User-Login header as the operator for dashboard writes, with no token (#170).
    /// Only safe where nothing but <c>tailscale serve</c> can reach the hub's listener: e.g. a hub in the
    /// tailscale sidecar's own network namespace, bound to 127.0.0.1 (the container deployment). Never set
    /// it on a hub whose port other local processes or the LAN can reach: the header is forgeable there (#145).
    /// </summary>
    public bool TrustTailscaleIdentity { get; init; }

    /// <summary>
    /// Self-heal (#177): the name (as in <see cref="Agents"/>) of the agent on this hub's own host. Advertised to
    /// the peer hubs, so the active hub knows which hub can restart which agent. Null = none.
    /// </summary>
    public string? LocalAgent { get; init; }

    /// <summary>
    /// Self-heal (#177): the host folder the restart helper watches (the local agent's ShutdownRequestDir, mounted
    /// into a container hub). The hub writes <c>restart-request</c> there to restart a frozen agent on its host.
    /// Null = this hub can't restart anything on its host.
    /// </summary>
    public string? RestartRequestDir { get; init; }

    public static HubConfig Load(string path) =>
        JsonSerializer.Deserialize<HubConfig>(File.ReadAllText(path), AgentApi.Json) ?? new HubConfig();
}

/// <summary>What the hub last knew about one machine.</summary>
public sealed record MachineSnapshot
{
    public string Name { get; init; } = "";
    public string Url { get; init; } = "";
    public bool Online { get; init; }
    public DateTime? LastSeenUtc { get; init; }
    public string? Error { get; init; }
    public ControlStatus? Status { get; init; }

    /// <summary>The fleet-shared settings the machine runs now (phase 4).</summary>
    public FleetProfile? Profile { get; init; }

    /// <summary>Whether the fleet-managed sections match what the fleet wants (null = nothing managed / unknown).</summary>
    public bool? InSync { get; init; }

    /// <summary>Why the last settings push failed, if it did.</summary>
    public string? PushError { get; init; }

    /// <summary>Self-heal's remark while the machine is frozen (#177), e.g. "frozen 4 min — restart requested (1/3)".</summary>
    public string? Health { get; init; }

    /// <summary>
    /// Since when the agent has given no HTTP answer at all (#177): a timeout or a failed connection. Any response, even
    /// a 401 from a token mismatch, a 500 or unreadable JSON, resets it: the agent is alive. Null = not silent.
    /// </summary>
    public DateTime? SilentSinceUtc { get; init; }

    /// <summary>Phone- and sidebar-sized summary of a machine.</summary>
    public MachineSummary Summarize(DateTime nowUtc) => new()
    {
        Name = Name,
        Online = Online,
        SecondsSinceSeen = LastSeenUtc is { } seen ? (int)Math.Max(0, (nowUtc - seen).TotalSeconds) : null,
        Error = Error,
        MachineName = Status?.Capabilities.MachineName,
        Platform = Status?.Capabilities.Platform,
        Version = Status?.Version,
        Mode = Status?.Mode.ToString(),
        Source = Status?.SourceName,
        SourceTemperatureC = Status?.SourceTemperatureC,
        CpuTemperatureC = Status?.CpuTemperatureC,
        GpuTemperatureC = Status?.GpuTemperatureC,
        CpuLoadPercent = Status?.CpuLoadPercent,
        GpuLoadPercent = Status?.GpuLoadPercent,
        RamUsedGb = Status?.RamUsedGb,
        RamTotalGb = Status?.RamTotalGb,
        VramUsedGb = Status?.VramUsedGb,
        VramTotalGb = Status?.VramTotalGb,
        FanDutyPercent = Status?.TargetDutyPercent,
        Failsafe = Status?.FailsafeActive ?? false,
        WarningCount = Status?.Warnings.Count ?? 0,
        FanCount = Status?.Devices.Count ?? 0,
        InSync = InSync,
        PushError = PushError,
        Capabilities = Status?.Capabilities,
        UptimeSeconds = Status?.UptimeSeconds,
        Storage = Status?.Storage ?? [],
        Docker = Status?.Docker,
        OsUpdates = Status?.OsUpdates,
        OsBehind = Status?.OsUpdates?.IsBehind(nowUtc) ?? false,
        OsSummary = Status?.OsUpdates?.Summary(nowUtc),
        OsCanInstall = Online && (Status?.OsUpdates?.OffersInstall(nowUtc) ?? false),
        Health = Health,
        TurzxScreen = Profile?.TurzxScreen,
        TurzxBrightness = Profile?.TurzxBrightness,
    };
}

/// <summary>The fleet overview row for one machine (the Servers list).</summary>
public sealed record MachineSummary
{
    public string Name { get; init; } = "";
    public bool Online { get; init; }
    public int? SecondsSinceSeen { get; init; }
    public string? Error { get; init; }
    public string? MachineName { get; init; }
    public string? Platform { get; init; }
    public string? Version { get; init; }
    public string? Mode { get; init; }
    public string? Source { get; init; }
    public double? SourceTemperatureC { get; init; }
    public double? CpuTemperatureC { get; init; }
    public double? GpuTemperatureC { get; init; }

    /// <summary>CPU / GPU load and memory in use (#98); null = the machine doesn't report it.</summary>
    public double? CpuLoadPercent { get; init; }
    public double? GpuLoadPercent { get; init; }
    public double? RamUsedGb { get; init; }
    public double? RamTotalGb { get; init; }

    /// <summary>GPU memory in use and the GPU's own memory, in GB (#230); null = no discrete GPU or not readable.</summary>
    public double? VramUsedGb { get; init; }
    public double? VramTotalGb { get; init; }
    public int? FanDutyPercent { get; init; }
    public bool Failsafe { get; init; }
    public int WarningCount { get; init; }
    public int FanCount { get; init; }
    public bool? InSync { get; init; }
    public string? PushError { get; init; }
    public MachineCapabilities? Capabilities { get; init; }
    public double? UptimeSeconds { get; init; }
    public IReadOnlyList<StorageInfo> Storage { get; init; } = [];
    public DockerInfo? Docker { get; init; }

    /// <summary>OS updates waiting (#129), with the hub's verdict and a one-line summary for the page.</summary>
    public OsUpdateStatus? OsUpdates { get; init; }
    public bool OsBehind { get; init; }
    public string? OsSummary { get; init; }

    /// <summary>The machine can install its waiting OS updates from the fleet now (#193): shows the button.</summary>
    public bool OsCanInstall { get; init; }

    /// <summary>Whether the fleet can power this machine on (set by the hub).</summary>
    public bool CanWake { get; init; }

    /// <summary>Self-heal (#177): set while the agent is frozen (silent, its host up), with what is being done.</summary>
    public string? Health { get; init; }

    /// <summary>The Turzx screen setting the machine runs now (#213: the Screens page's controls); null = not known yet.</summary>
    public LcdMode? TurzxScreen { get; init; }
    public int? TurzxBrightness { get; init; }
}


/// <summary>
/// The fleet hub's collector and reconciler (#33 phases 3–4). Asks every agent for its status and
/// its settings on a short cadence and keeps the latest answer per machine; a machine that stops
/// answering is marked offline after <see cref="OfflineAfterMs"/> (its last status is kept).
/// <para>
/// With a <see cref="FleetStore"/>, it also pushes the fleet's managed sections to each machine —
/// only when what the fleet wants for that machine changed since its last successful push (a
/// machine that was offline gets it when it comes back). A lighting or screens change made on a
/// machine itself is adopted as the fleet's and pushed to the others (two-way sync); a local
/// cooling change is not overwritten until the next fleet change, and shows as "differs".
/// </para>
/// </summary>
public sealed class FleetHub : IDisposable
{
    public const int OfflineAfterMs = 10_000;

    private readonly HubConfig _config;
    private readonly FleetStore? _store;
    private readonly Action<string>? _log;
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _cts = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly object _gate = new();
    private readonly Dictionary<string, MachineSnapshot> _machines = [];
    private readonly Dictionary<string, DisplaySnapshot> _displays = [];
    private readonly Dictionary<string, bool> _wasOnline = [];
    private readonly Dictionary<string, string> _pushed = []; // machine -> managed key last pushed successfully
    private readonly Dictionary<(string Machine, FleetSection Section), string> _baseline = []; // section as the machine ran it after the last push
    private Thread? _thread;
    private long _lastRestartLocalAgent = long.MinValue / 4;
    private bool _healing; // whether the last self-heal round ran as the active hub

    public FleetHub(HubConfig config, Action<string>? log = null, HttpMessageHandler? handler = null, FleetStore? store = null)
    {
        _config = config;
        _store = store;
        _log = log;
        SelfHeal = new SelfHealer(config, log);
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(3);
        foreach (var agent in config.Agents)
        {
            _machines[agent.Name] = new MachineSnapshot { Name = agent.Name, Url = agent.Url, Error = "not polled yet" };
        }

        foreach (var display in config.Displays)
        {
            _displays[display.Name] = new DisplaySnapshot { Name = display.Name, FollowBlackout = display.FollowBlackout, Error = "not polled yet" };
        }
    }

    /// <summary>Every kiosk display, in configuration order (#160).</summary>
    public IReadOnlyList<DisplaySnapshot> Displays
    {
        get
        {
            lock (_gate)
            {
                return _config.Displays.Select(d => _displays[d.Name]).ToList();
            }
        }
    }

    public bool KnowsDisplay(string name) => _config.Displays.Any(d => d.Name == name);

    /// <summary>
    /// The Blackout the displays should follow: the fleet's, while the fleet manages lighting;
    /// null when it doesn't (each display is then left as it is).
    /// </summary>
    public bool? FleetBlackout =>
        _store?.State is { } s && s.Managed.Contains(FleetSection.Lighting) ? s.Profile.Blackout : null;

    /// <summary>
    /// Changes one display (#160): <paramref name="body"/> is a kiosk <c>PUT /api/v1/display</c> body
    /// already checked by <see cref="DisplayRequests.Validate"/>. Returns the display's answer; 502 when
    /// it can't be reached.
    /// </summary>
    public async Task<(int Status, string Body)> SetDisplayAsync(string name, string body)
    {
        var display = _config.Displays.FirstOrDefault(d => d.Name == name);
        if (display is null)
        {
            return (404, """{"error":"unknown display"}""");
        }

        try
        {
            var (status, answer) = await SendDisplay(display, HttpMethod.Put, "display", body);
            Nudge(); // refresh its status now
            return (status, answer);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or UriFormatException or InvalidOperationException)
        {
            return (502, JsonSerializer.Serialize(new { error = $"{name} didn't answer ({ex.Message})" }));
        }
    }

    private async Task<(int Status, string Body)> SendDisplay(HubDisplay display, HttpMethod method, string route, string? body = null)
    {
        var token = File.ReadAllText(display.TokenFile).Trim();
        using var request = new HttpRequestMessage(method, display.Url.TrimEnd('/') + AgentApi.Prefix + route);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        }

        using var response = await _http.SendAsync(request, _cts.Token);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(_cts.Token));
    }

    private async Task PollDisplay(HubDisplay display)
    {
        KioskStatus? status = null;
        string? error = null;
        string? syncError = null;
        try
        {
            var (code, body) = await SendDisplay(display, HttpMethod.Get, "status");
            if (code != 200)
            {
                throw new HttpRequestException($"display answered {code}");
            }

            status = JsonSerializer.Deserialize<KioskStatus>(body, AgentApi.Json);

            // only the active hub of a failover group (#68) changes anything; standbys just watch
            if (status is not null && display.FollowBlackout && IsActive() && FleetBlackout is { } want && status.Blackout != want)
            {
                var (setCode, setBody) = await SendDisplay(display, HttpMethod.Put, "display", JsonSerializer.Serialize(new { blackout = want }));
                if (setCode == 200)
                {
                    status = status with { Blackout = want, Lit = status.ScreenOn && !want };
                    _log?.Invoke($"fleet hub: display {display.Name}: blackout {(want ? "on" : "off")}");
                }
                else
                {
                    syncError = $"blackout change answered {setCode}";
                    _log?.Invoke($"fleet hub: display {display.Name}: {syncError} ({setBody.Split('\n')[0]})");
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or JsonException or UriFormatException or InvalidOperationException)
        {
            error = ex is TaskCanceledException ? "no answer (timed out)" : ex.Message;
        }

        var now = DateTime.UtcNow;
        bool online, changed;
        lock (_gate)
        {
            var previous = _displays[display.Name];
            _displays[display.Name] = status is not null
                ? previous with { Online = true, LastSeenUtc = now, Error = null, Status = status, SyncError = syncError }
                : previous with
                {
                    Online = previous.LastSeenUtc is { } seen && (now - seen).TotalMilliseconds < OfflineAfterMs,
                    Error = error,
                };
            online = _displays[display.Name].Online;
            var key = "display:" + display.Name;
            changed = _wasOnline.GetValueOrDefault(key, !online) != online;
            _wasOnline[key] = online;
        }

        if (changed)
        {
            _log?.Invoke(online ? $"fleet hub: display {display.Name} is online" : $"fleet hub: display {display.Name} went offline ({error})");
        }
    }

    /// <summary>The fleet settings store (null = read-only hub).</summary>
    public FleetStore? Store => _store;

    /// <summary>Whether this hub is the active one of its failover group (#68); a lone hub always is.</summary>
    public Func<bool> IsActive { get; set; } = () => true;

    /// <summary>
    /// Forgets what was pushed to each machine, so the next round pushes the fleet settings again —
    /// for a hub that has just become active and can't know what the previous one sent.
    /// </summary>
    public void ForgetPushes()
    {
        lock (_gate)
        {
            _pushed.Clear();
            _baseline.Clear();
        }
    }

    /// <summary>Every machine, in configuration order.</summary>
    public IReadOnlyList<MachineSnapshot> Machines
    {
        get
        {
            lock (_gate)
            {
                return _config.Agents.Select(a => _machines[a.Name]).ToList();
            }
        }
    }

    public MachineSnapshot? Machine(string name)
    {
        lock (_gate)
        {
            return _machines.GetValueOrDefault(name);
        }
    }

    public bool Knows(string name) => _config.Agents.Any(a => a.Name == name);

    /// <summary>Whether a machine can be woken from the fleet (it has a MAC and a waking agent is set).</summary>
    public bool CanWake(string name) =>
        _config.WakeVia is { Length: > 0 } via && via != name && Knows(via)
        && _config.Agents.FirstOrDefault(a => a.Name == name)?.Mac is { Length: > 0 } mac && WakeOnLan.ParseMac(mac) is not null;

    /// <summary>
    /// Presses a machine's Check for Updates button (#110): it installs a newer release at once.
    /// Machines that are redeployed instead (Linux) answer 501.
    /// </summary>
    public Task<(int Status, string Body)> UpdateNowAsync(string name) =>
        ForwardAsync(name, HttpMethod.Post, "update-check", headers: new() { ["X-DeviceMaster-Update"] = "now" });

    /// <summary>
    /// Installs a machine's waiting OS updates (#193): apt/pacman through the host helper on Linux, Windows Update
    /// on Windows. Never restarts it. Machines that can't (Unraid, an older agent) answer 501 or 404.
    /// </summary>
    public Task<(int Status, string Body)> OsUpdateAsync(string name, string who) =>
        ForwardAsync(name, HttpMethod.Post, "os-update", headers: new() { ["X-DeviceMaster-Reason"] = $"fleet: {who}" });

    /// <summary>
    /// Power action for one machine (#49): "off" asks its agent for a clean shutdown, "cancel"
    /// withdraws it, "on" asks the waking agent to send its Wake-on-LAN packet.
    /// </summary>
    public Task<(int Status, string Body)> PowerAsync(string name, string action, string who) => action switch
    {
        "off" => ForwardAsync(name, HttpMethod.Post, "power/shutdown", headers: new() { ["X-DeviceMaster-Reason"] = $"fleet hub, {who}" }),
        "reboot" => ForwardAsync(name, HttpMethod.Post, "power/reboot", headers: new() { ["X-DeviceMaster-Reason"] = $"fleet hub, {who}" }),
        "cancel" => ForwardAsync(name, HttpMethod.Post, "power/cancel"),
        "on" when CanWake(name) => ForwardAsync(_config.WakeVia!, HttpMethod.Post, "power/wake",
            JsonSerializer.Serialize(new { mac = _config.Agents.First(a => a.Name == name).Mac })),
        "on" => Task.FromResult((409, """{"error":"no MAC address or waking machine set up for this server"}""")),
        _ => Task.FromResult((400, """{"error":"action must be on, off, reboot or cancel"}""")),
    };

    /// <summary>
    /// Sends one agent API request to a machine with its token (phase 5: the full per-server page
    /// goes through here). Returns the agent's status code and body; 502 when it can't be reached.
    /// </summary>
    public async Task<(int Status, string Body)> ForwardAsync(string machine, HttpMethod method, string route, string? body = null, Dictionary<string, string>? headers = null)
    {
        var agent = _config.Agents.FirstOrDefault(a => a.Name == machine);
        if (agent is null)
        {
            return (404, """{"error":"unknown machine"}""");
        }

        try
        {
            var token = File.ReadAllText(agent.TokenFile).Trim();
            using var request = new HttpRequestMessage(method, agent.Url.TrimEnd('/') + AgentApi.Prefix + route);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            foreach (var (k, v) in headers ?? [])
            {
                request.Headers.TryAddWithoutValidation(k, v);
            }
            if (body is not null)
            {
                request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            }
            else if (method != HttpMethod.Get)
            {
                // a bodiless POST goes out without Content-Length, which the Linux agents' listener
                // answers with 411 (after acting on it) — send an explicit empty body
                request.Content = new StringContent("", System.Text.Encoding.UTF8, "application/json");
            }

            using var response = await _http.SendAsync(request, _cts.Token);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(_cts.Token));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            return (502, JsonSerializer.Serialize(new { error = $"{machine} didn't answer ({ex.Message})" }));
        }
    }

    /// <summary>How long the hub reuses one machine's Turzx preview (#213), so several viewers don't each reach the agent.</summary>
    public const int TurzxFrameCacheMs = 3_000;

    /// <summary>How often a viewer may skip the cache for one machine (<c>fresh</c>: just after changing its screen).</summary>
    public const int TurzxFrameFreshMs = 1_000;

    private readonly Dictionary<string, (long At, Lazy<Task<(int Status, string Type, byte[] Body)>> Answer)> _turzxFrames = [];

    /// <summary>
    /// A machine's Turzx preview (#213): its agent's <c>GET /api/v1/turzx/frame</c> (a JPEG, or a 404 saying
    /// "off" or "none"). One answer per machine is shared for <see cref="TurzxFrameCacheMs"/>, including an
    /// answer still on its way, so any number of open Screens pages make at most one agent request per machine
    /// in that time. A machine that is offline or has no screen is answered at once, without asking it.
    /// <paramref name="fresh"/>: the viewer just changed this screen, so skip a cached answer older than
    /// <see cref="TurzxFrameFreshMs"/> (never more often than that, however many viewers ask).
    /// </summary>
    public Task<(int Status, string Type, byte[] Body)> TurzxFrameAsync(string machine, Func<long>? clock = null, bool fresh = false)
    {
        if (!Knows(machine))
        {
            return Task.FromResult(JsonAnswer(404, new { error = "unknown machine", state = "none" }));
        }

        var snapshot = Machine(machine);
        if (snapshot is not { Online: true })
        {
            return Task.FromResult(JsonAnswer(404, new { error = "offline", state = "offline" }));
        }

        if (snapshot.Status?.Capabilities is { Turzx: false })
        {
            return Task.FromResult(JsonAnswer(404, new { error = "no Turzx screen", state = "none" }));
        }

        var now = (clock ?? (() => Environment.TickCount64))();
        Lazy<Task<(int Status, string Type, byte[] Body)>> answer;
        lock (_gate)
        {
            // the lock only picks or inserts the shared answer: the request itself starts outside it
            if (_turzxFrames.TryGetValue(machine, out var cached) && now - cached.At < (fresh ? TurzxFrameFreshMs : TurzxFrameCacheMs))
            {
                answer = cached.Answer;
            }
            else
            {
                answer = new Lazy<Task<(int Status, string Type, byte[] Body)>>(() => FetchTurzxFrame(machine));
                _turzxFrames[machine] = (now, answer);
            }
        }

        return answer.Value;
    }

    private async Task<(int Status, string Type, byte[] Body)> FetchTurzxFrame(string machine)
    {
        var agent = _config.Agents.First(a => a.Name == machine);
        try
        {
            var token = (await File.ReadAllTextAsync(agent.TokenFile, _cts.Token)).Trim();
            using var request = new HttpRequestMessage(HttpMethod.Get, agent.Url.TrimEnd('/') + AgentApi.Prefix + "turzx/frame");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await _http.SendAsync(request, _cts.Token);
            var type = response.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
            var body = await response.Content.ReadAsByteArrayAsync(_cts.Token);
            return response.StatusCode switch
            {
                HttpStatusCode.OK when type.StartsWith("image/jpeg", StringComparison.OrdinalIgnoreCase) => (200, "image/jpeg", body),
                HttpStatusCode.NotFound when type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) => (404, type, body),
                HttpStatusCode.NotFound => JsonAnswer(404, new { error = "this machine's DeviceMaster has no screen preview yet", state = "none" }),
                _ => JsonAnswer(502, new { error = $"{machine} answered {(int)response.StatusCode}", state = "none" }),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            return JsonAnswer(502, new { error = $"{machine} didn't answer ({ex.Message})", state = "none" });
        }
    }

    private static (int, string, byte[]) JsonAnswer(int status, object body) =>
        (status, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(body, AgentApi.Json));

    /// <summary>Poll (and push) right away instead of at the next tick — after a settings change.</summary>
    public void Nudge() => _wake.Set();

    /// <summary>Self-heal (#177): run by the active hub after every poll round; set its Peers for a failover group.</summary>
    public SelfHealer SelfHeal { get; }

    /// <summary>When the poll thread last finished a round (<see cref="Environment.TickCount64"/>), for the watchdog (#177).</summary>
    public long LastRoundAt { get; private set; } = Environment.TickCount64;

    /// <summary>How long the poll loop may go without a round before the watchdog calls it frozen: 2 min, or 3 poll intervals.</summary>
    public long WatchdogStaleMs => Math.Max(WatchdogPolicy.StaleMs, 3L * _config.PollMs);

    /// <summary>Whether this hub can restart the agent on its own host (#177): a restart folder that exists.</summary>
    public bool CanRestartLocalAgent => _config.LocalAgent is { Length: > 0 } && _config.RestartRequestDir is { Length: > 0 } dir && Directory.Exists(dir);

    /// <summary>
    /// A peer hub asks this one to restart the frozen agent on its host (#177): writes <c>restart-request</c> for the
    /// host's restart helper. At most once per 5 minutes, whatever the peers ask. Returns what happened.
    /// </summary>
    public (bool Ok, string Message) RestartLocalAgent(string reason)
    {
        if (!CanRestartLocalAgent)
        {
            return (false, "this hub has no restart helper for its host's agent (LocalAgent / RestartRequestDir)");
        }

        lock (_gate)
        {
            if (Environment.TickCount64 - _lastRestartLocalAgent < 5 * 60_000)
            {
                return (true, "a restart was requested less than 5 minutes ago");
            }

            try
            {
                if (!RestartRequest.Write(_config.RestartRequestDir!, reason))
                {
                    return (false, "the restart folder is missing");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return (false, $"could not write the restart request ({ex.Message})");
            }

            _lastRestartLocalAgent = Environment.TickCount64; // only once it is really written
        }

        _log?.Invoke($"fleet hub: self-heal: restart of {_config.LocalAgent} requested ({reason})");
        return (true, $"restart of {_config.LocalAgent} requested");
    }

    /// <summary>One self-heal round (public for tests); only the active hub heals.</summary>
    public async Task HealOnce()
    {
        if (!IsActive())
        {
            if (_healing)
            {
                // standby now: the active hub's view is the one acted on and shown; start afresh if we take over again
                _healing = false;
                SelfHeal.Reset();
                lock (_gate)
                {
                    foreach (var name in _machines.Keys.ToList())
                    {
                        _machines[name] = _machines[name] with { Health = null };
                    }
                }
            }

            return;
        }

        _healing = true;

        await SelfHeal.RoundAsync(Machines,
            (machine, method, route) => ForwardAsync(machine, method, route, headers: new() { ["X-DeviceMaster-Reason"] = "fleet hub self-heal" }),
            (who, what) => _store?.Audit(who, what), DateTime.UtcNow, _cts.Token);
        lock (_gate)
        {
            foreach (var name in _machines.Keys.ToList())
            {
                _machines[name] = _machines[name] with { Health = SelfHeal.StatusOf(name) };
            }
        }
    }

    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "DeviceMaster fleet hub" };
        _thread.Start();
        _log?.Invoke($"fleet hub: watching {_config.Agents.Count} machine(s): {string.Join(", ", _config.Agents.Select(a => a.Name))}"
            + (_config.Displays.Count > 0 ? $" and {_config.Displays.Count} display(s): {string.Join(", ", _config.Displays.Select(d => d.Name))}" : "")
            + (_store is null ? " (read-only)" : $" (fleet manages: {string.Join(", ", _store.State.Managed)})"));
    }

    private void Run()
    {
        var sab = _config.SabnzbdUrl is { Length: > 0 } sabUrl && _config.SabnzbdApiKeyFile is { Length: > 0 } sabKey
            ? new SabnzbdProbe(sabUrl, sabKey, _http)
            : null;
        long sabDue = 0;
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                PollOnce().GetAwaiter().GetResult();
                HealOnce().GetAwaiter().GetResult();
                if (sab is not null && Environment.TickCount64 >= sabDue)
                {
                    sabDue = Environment.TickCount64 + 5_000;
                    Sabnzbd = sab.FetchAsync(_cts.Token).GetAwaiter().GetResult();
                }
            }
            catch (OperationCanceledException)
            {
                // shutdown — the loop condition exits
            }
            catch (Exception ex)
            {
                // one agent's (or SABnzbd's) malformed reply must not kill the fleet poll thread:
                // monitoring/collection/pushes would stop silently until restart (#147). Log and keep polling.
                _log?.Invoke("fleet hub: poll iteration failed: " + ex.Message.Split('?')[0]);
            }

            LastRoundAt = Environment.TickCount64;

            WaitHandle.WaitAny([_cts.Token.WaitHandle, _wake], Math.Max(_config.PollMs, 500));
        }
    }

    /// <summary>SABnzbd's queue for the display (null = not configured).</summary>
    public volatile SabnzbdStatus? Sabnzbd;

    /// <summary>One round of status requests (and pushes) to every agent, in parallel (public for tests).</summary>
    public Task PollOnce() => Task.WhenAll(_config.Agents.Select(PollAgent).Concat(_config.Displays.Select(PollDisplay)));

    private async Task<T?> Get<T>(HubAgent agent, string token, string route)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, agent.Url.TrimEnd('/') + AgentApi.Prefix + route);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, _cts.Token);
        if (!response.IsSuccessStatusCode)
        {
            // carries the status: an agent that answers at all is alive, whatever it says (#177)
            throw new HttpRequestException($"agent answered {(int)response.StatusCode}", null, response.StatusCode);
        }

        return await JsonSerializer.DeserializeAsync<T>(await response.Content.ReadAsStreamAsync(_cts.Token), AgentApi.Json, _cts.Token);
    }

    private sealed record ProfileAnswer(string Revision, FleetProfile Profile);

    private async Task PollAgent(HubAgent agent)
    {
        ControlStatus? status = null;
        FleetProfile? profile = null;
        string? error = null;
        string? pushError = null;
        bool? inSync = null;
        var silent = false; // no HTTP answer at all: the only thing self-heal counts as possibly frozen (#177)
        try
        {
            var token = File.ReadAllText(agent.TokenFile).Trim();
            status = await Get<ControlStatus>(agent, token, "status");
            profile = (await Get<ProfileAnswer>(agent, token, "profile"))?.Profile;

            // only the active hub of a failover group (#68) pushes and adopts; standbys just watch
            if (IsActive() && _store?.State is { Managed.Count: > 0 } state && profile is not null)
            {
                state = AdoptLocalChanges(agent.Name, state, profile);
                // an effect newer than the machine's release goes out as its fallback (#214): the push
                // still lands, and the comparison below against the real fleet look shows "differs"
                var desired = RgbEffectSupport.ForVersion(state.DesiredFor(agent.Name, profile), status?.Version);
                var key = state.ManagedKey(desired);
                bool due;
                lock (_gate)
                {
                    due = _pushed.GetValueOrDefault(agent.Name) != key;
                }

                if (due)
                {
                    try
                    {
                        profile = await Push(agent, token, desired);
                        lock (_gate)
                        {
                            _pushed[agent.Name] = key;
                            RememberBaseline(agent.Name, state, profile); // what it runs after its own clamps
                        }

                        _log?.Invoke($"fleet hub: {agent.Name}: fleet settings applied (version {state.Version}, {string.Join(", ", state.Managed)})");
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
                    {
                        pushError = ex is TaskCanceledException ? "push timed out" : ex.Message;
                        _log?.Invoke($"fleet hub: {agent.Name}: push failed ({pushError}) — retrying next round");
                    }
                }

                // compared after the agent's own clamps; a local change since the last push shows here
                inSync = state.ManagedKey(profile) == state.ManagedKey(state.DesiredFor(agent.Name, profile));
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or JsonException)
        {
            error = ex is TaskCanceledException ? "no answer (timed out)" : ex.Message;
            // a timeout or a failed connection; NOT an HTTP status, bad JSON, or our own token file being unreadable
            silent = ex is TaskCanceledException || ex is HttpRequestException { StatusCode: null };
        }

        var now = DateTime.UtcNow;
        bool online, changed;
        lock (_gate)
        {
            var previous = _machines[agent.Name];
            _machines[agent.Name] = status is not null
                ? previous with { Online = true, LastSeenUtc = now, Error = null, Status = status, Profile = profile ?? previous.Profile, InSync = inSync, PushError = pushError, SilentSinceUtc = null }
                : previous with
                {
                    Online = previous.LastSeenUtc is { } seen && (now - seen).TotalMilliseconds < OfflineAfterMs,
                    Error = error,
                    SilentSinceUtc = silent ? previous.SilentSinceUtc ?? now : null,
                };
            online = _machines[agent.Name].Online;
            changed = _wasOnline.GetValueOrDefault(agent.Name, !online) != online;
            _wasOnline[agent.Name] = online;
        }

        if (changed)
        {
            _log?.Invoke(online ? $"fleet hub: {agent.Name} is online" : $"fleet hub: {agent.Name} went offline ({error})");
        }
    }

    /// <summary>
    /// Two-way sync: a managed, adoptable section (lighting, screens) that a machine changed itself —
    /// on its Windows app or its own page — since the hub last pushed to it becomes the fleet's
    /// (or that machine's override, if it has one), and the next round pushes it to the others.
    /// "Changed itself" = different from what it ran right after the last push AND from what the
    /// fleet wants; the first keeps a machine whose clamps reshape a value from re-adopting it forever.
    /// </summary>
    private FleetState AdoptLocalChanges(string machine, FleetState state, FleetProfile reported)
    {
        foreach (var section in state.Managed.Intersect(FleetState.Adoptable))
        {
            var now = FleetState.SectionKey(section, reported);
            string? baseline;
            lock (_gate)
            {
                baseline = _baseline.GetValueOrDefault((machine, section));
            }

            if (baseline is null || now == baseline || now == FleetState.SectionKey(section, state.DesiredFor(machine, reported)))
            {
                continue;
            }

            state = _store!.Update(s => s.Adopt(machine, section, reported), $"{machine} (set on the machine)",
                $"{section} changed on {machine} — synced to the fleet");
            lock (_gate)
            {
                _baseline[(machine, section)] = now;
                _pushed[machine] = state.ManagedKey(state.DesiredFor(machine, reported)); // it already runs this
            }

            _log?.Invoke($"fleet hub: {machine}: {section} changed on the machine — adopted as the fleet's (version {state.Version})");
            _wake.Set(); // push it to the others now, not in a poll interval
        }

        return state;
    }

    private void RememberBaseline(string machine, FleetState state, FleetProfile running)
    {
        foreach (var section in state.Managed.Intersect(FleetState.Adoptable))
        {
            _baseline[(machine, section)] = FleetState.SectionKey(section, running);
        }
    }

    private async Task<FleetProfile> Push(HubAgent agent, string token, FleetProfile desired)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, agent.Url.TrimEnd('/') + AgentApi.Prefix + "profile")
        {
            Content = new StringContent(JsonSerializer.Serialize(desired, AgentApi.Json), System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, _cts.Token);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"agent refused the settings ({(int)response.StatusCode})");
        }

        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(_cts.Token), cancellationToken: _cts.Token);
        // a 2xx body with no "profile" object (or a non-object root) must not throw out of the poll loop (#147)
        if (doc.RootElement.ValueKind == JsonValueKind.Object
            && doc.RootElement.TryGetProperty("profile", out var profile))
        {
            return profile.Deserialize<FleetProfile>(AgentApi.Json) ?? desired;
        }

        return desired;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _thread?.Join(TimeSpan.FromSeconds(5));
        _http.Dispose();
        _cts.Dispose();
    }
}
