using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using DeviceMaster.Control;
using DeviceMaster.Core.Lighting;
using DeviceMaster.Core.Safety;

namespace DeviceMaster.Core.Tests;

public sealed class AgentApiTests : IDisposable
{
    private const string Token = "0123456789abcdef0123456789abcdef";

    private sealed class FakeHost : IAgentHost
    {
        public ControlSettings Settings { get; } = new();

        public ControlStatus Status { get; } = new() { Running = true, Capabilities = new MachineCapabilities { MachineName = "test-box", CorsairHubs = true } };

        public FleetProfile ReadProfile() => FleetProfile.From(Settings);

        public bool ApplyProfile(FleetProfile profile) => profile.ApplyTo(Settings);
    }

    private sealed class PowerHost : IAgentHost
    {
        public int Shutdowns;
        public int Cancels;

        public ControlStatus Status { get; } = new() { Running = true, Capabilities = new MachineCapabilities { MachineName = "power-box" } };

        public FleetProfile ReadProfile() => FleetProfile.From(new ControlSettings());

        public bool ApplyProfile(FleetProfile profile) => false;

        public string? RequestShutdown(string reason)
        {
            Interlocked.Increment(ref Shutdowns);
            return "test";
        }

        public bool CancelShutdown()
        {
            Interlocked.Increment(ref Cancels);
            return true;
        }
    }

    private readonly FakeHost _host = new();
    private readonly HttpListener _listener = new();
    private readonly HttpClient _client = new();
    private readonly string _base;

    public AgentApiTests()
    {
        var port = FreePort();
        _base = $"http://localhost:{port}";
        _listener.Prefixes.Add(_base + "/");
        _listener.Start();
        var api = new AgentApi(_host, Token);
        new Thread(() =>
        {
            while (_listener.IsListening)
            {
                try
                {
                    var ctx = _listener.GetContext();
                    if (!api.TryHandle(ctx))
                    {
                        ctx.Response.StatusCode = 404;
                        ctx.Response.Close();
                    }
                }
                catch
                {
                    break;
                }
            }
        }) { IsBackground = true }.Start();
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private HttpRequestMessage Request(HttpMethod method, string route, string? token = Token, object? body = null)
    {
        var request = new HttpRequestMessage(method, $"{_base}{AgentApi.Prefix}{route}");
        if (token is not null)
        {
            request.Headers.Authorization = new("Bearer", token);
        }

        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body, AgentApi.Json), Encoding.UTF8, "application/json");
        }

        return request;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-token-wrong-token-wrong-token")]
    public async Task EveryRouteNeedsTheToken(string? token)
    {
        var response = await _client.SendAsync(Request(HttpMethod.Get, "status", token));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("POST", null, null, true)]
    [InlineData("PUT", null, null, true)]
    [InlineData("post", null, null, true)]
    [InlineData("POST", "", null, true)]
    [InlineData("POST", "0", null, false)]
    [InlineData("POST", null, "chunked", false)]
    [InlineData("POST", null, "gzip, Chunked", false)]
    [InlineData("GET", null, null, false)]
    [InlineData("PATCH", "12", null, false)]
    public void LengthRequiredOnlyForABodilessPostOrPutWithoutLength(string method, string? length, string? te, bool expected) =>
        Assert.Equal(expected, AgentApi.LengthRequired(method, length, te));

    [Theory]
    [InlineData("power/shutdown")]
    [InlineData("power/cancel")]
    public async Task APostWithoutContentLengthIsNeverActedOn(string route)
    {
        // #49: a bare `curl -X POST` (no Content-Length) shut a Linux agent down even though the listener answered 411
        var host = new PowerHost();
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        var api = new AgentApi(host, Token);
        // Windows (http.sys) answers 411 itself and never hands the request over; the Linux managed listener also
        // answers 411 but still hands it over, which is the case the check in TryHandle covers.
        // (So on Windows this only checks that nothing acts; the Linux behaviour is covered by LengthRequired's table.)
        var handled = new TaskCompletionSource();
        _ = Task.Run(() =>
        {
            try
            {
                var ctx = listener.GetContext();
                api.TryHandle(ctx);
                ctx.Response.Close();
            }
            catch (Exception ex) when (ex is ObjectDisposedException or HttpListenerException or InvalidOperationException)
            {
            }
            finally
            {
                handled.TrySetResult();
            }
        });

        using (var tcp = new TcpClient())
        {
            // by name, like the listener prefix: where localhost resolves to ::1 first (Docker), the managed Linux
            // listener binds only that, so 127.0.0.1 is refused (#182)
            await tcp.ConnectAsync("localhost", port);
            var stream = tcp.GetStream();
            var raw = $"POST {AgentApi.Prefix}{route} HTTP/1.1\r\nHost: localhost:{port}\r\nAuthorization: Bearer {Token}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(raw));
            var reply = await new StreamReader(stream, Encoding.ASCII).ReadToEndAsync();
            Assert.StartsWith("HTTP/1.1 411", reply);
        }

        // a handed-over request (Linux) has finished by now; one that never arrives (Windows) times out harmlessly
        await Task.WhenAny(handled.Task, Task.Delay(TimeSpan.FromSeconds(3)));
        Assert.Equal(0, host.Shutdowns);
        Assert.Equal(0, host.Cancels);
    }

    [Fact]
    public async Task APostWithAnEmptyBodyStillWorks()
    {
        var host = new PowerHost();
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        var api = new AgentApi(host, Token);
        var served = Task.Run(() => api.TryHandle(listener.GetContext()));
        var request = new HttpRequestMessage(HttpMethod.Post, $"http://localhost:{port}{AgentApi.Prefix}power/shutdown")
        {
            Content = new StringContent("", Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new("Bearer", Token);
        Assert.Equal(HttpStatusCode.Accepted, (await _client.SendAsync(request)).StatusCode);
        await served.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, host.Shutdowns);
    }

    [Fact]
    public async Task InfoDescribesTheMachine()
    {
        var info = await (await _client.SendAsync(Request(HttpMethod.Get, "info"))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(AgentApi.ApiVersion, info.GetProperty("apiVersion").GetInt32());
        Assert.Equal("test-box", info.GetProperty("name").GetString());
        Assert.True(info.GetProperty("capabilities").GetProperty("CorsairHubs").GetBoolean());
    }

    [Fact]
    public async Task PutAppliesThroughTheLocalClamps()
    {
        var profile = FleetProfile.From(_host.Settings) with { CurvePoints = [new(40, 150), new(85, 150)], RgbEffect = RgbEffect.Rainbow };
        var response = await _client.SendAsync(Request(HttpMethod.Put, "profile", body: profile));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var answer = await response.Content.ReadFromJsonAsync<JsonElement>(AgentApi.Json);
        Assert.True(answer.GetProperty("changed").GetBoolean());
        Assert.Equal(DeviceMaster.Core.Curves.CurveRules.Flat(100), _host.Settings.CurvePoints); // clamped to the fan range
        Assert.Equal(RgbEffect.Rainbow, _host.Settings.RgbEffect);

        // the revision the agent reports is the one for what now runs
        var now = await (await _client.SendAsync(Request(HttpMethod.Get, "profile"))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(answer.GetProperty("revision").GetString(), now.GetProperty("revision").GetString());
        Assert.Equal(AgentApi.Revision(FleetProfile.From(_host.Settings)), now.GetProperty("revision").GetString());
    }

    [Fact]
    public async Task GarbageIsRejectedAndChangesNothing()
    {
        var before = FleetProfile.From(_host.Settings);
        var request = Request(HttpMethod.Put, "profile");
        request.Content = new StringContent("{not json", Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.SendAsync(request)).StatusCode);
        Assert.Equal(before, FleetProfile.From(_host.Settings));
    }

    [Fact]
    public void ATokenIsCreatedOnceAndKept()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dm-token-{Guid.NewGuid():N}", "agent-token");
        try
        {
            var first = AgentToken.LoadOrCreate(path);
            Assert.Equal(64, first.Length);
            Assert.Equal(first, AgentToken.LoadOrCreate(path));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Theory]
    [InlineData("100.64.0.1", true)]
    [InlineData("100.124.104.92", true)]
    [InlineData("100.128.0.1", false)]
    [InlineData("192.168.1.10", false)]
    public void OnlyTailscaleAddressesCountAsTailnet(string ip, bool expected) =>
        Assert.Equal(expected, AgentServer.IsTailnet(IPAddress.Parse(ip)));

    public void Dispose()
    {
        _client.Dispose();
        _listener.Stop();
        _listener.Close();
    }

    [Fact]
    public void ATailnetAddressThatAppearsLaterGetsAPrefix()
    {
        var known = new HashSet<string> { "http://127.0.0.1:27004/" };
        var addresses = new[] { IPAddress.Parse("192.168.1.5"), IPAddress.Parse("100.75.142.31"), IPAddress.Parse("100.75.142.31") };

        Assert.Equal(["http://100.75.142.31:27004/"], AgentServer.NewPrefixes(addresses, known, 27004));

        known.Add("http://100.75.142.31:27004/");
        Assert.Empty(AgentServer.NewPrefixes(addresses, known, 27004)); // already bound: nothing new
    }
}

public sealed class AgentUpdateCheckTests : IDisposable
{
    private const string Token = "abcdefabcdefabcdefabcdefabcdefab";

    private sealed class Host(bool selfUpdating) : IAgentHost
    {
        // Written on the listener's thread, read on the test's: keep both under one lock.
        private readonly Lock _gate = new();
        private int _requests;
        private bool? _lastNow;

        public int Requests { get { lock (_gate) { return _requests; } } }
        public bool? LastNow { get { lock (_gate) { return _lastNow; } } }
        public ControlStatus Status { get; } = new();
        public FleetProfile ReadProfile() => new();
        public bool ApplyProfile(FleetProfile profile) => false;
        public bool RequestUpdateCheck(bool now)
        {
            lock (_gate)
            {
                _requests++;
                _lastNow = now;
            }

            return selfUpdating;
        }
    }

    private sealed class LinuxHost : IAgentHost // relies on the interface default
    {
        public ControlStatus Status { get; } = new();
        public FleetProfile ReadProfile() => new();
        public bool ApplyProfile(FleetProfile profile) => false;
    }

    private readonly List<System.Net.HttpListener> _listeners = [];
    private readonly HttpClient _client = new();

    private string Serve(IAgentHost host)
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        var listener = new System.Net.HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        _listeners.Add(listener);
        var api = new AgentApi(host, Token);
        new Thread(() =>
        {
            while (listener.IsListening)
            {
                try
                {
                    api.TryHandle(listener.GetContext());
                }
                catch
                {
                    break;
                }
            }
        }) { IsBackground = true }.Start();
        return $"http://localhost:{port}{AgentApi.Prefix}update-check";
    }

    private Task<HttpResponseMessage> Post(string url, string? token = Token, bool now = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (now)
        {
            request.Headers.Add("X-DeviceMaster-Update", "now");
        }

        if (token is not null)
        {
            request.Headers.Authorization = new("Bearer", token);
        }

        return _client.SendAsync(request);
    }

    [Fact]
    public async Task StartsACheckOnASelfUpdatingMachine()
    {
        var host = new Host(selfUpdating: true);
        var response = await Post(Serve(host));
        Assert.Equal(System.Net.HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(1, host.Requests);
    }

    [Fact]
    public async Task PlainCheckWaitsLikeTheTimerButUpdateNowPressesTheButton()
    {
        var host = new Host(selfUpdating: true);
        var url = Serve(host);
        // #283: this failed now and then with LastNow still null, so say what the first request got back.
        await AssertAccepted(await Post(url));
        Assert.False(host.LastNow); // the 15-minute path (still waits while gaming)
        await AssertAccepted(await Post(url, now: true));
        Assert.True(host.LastNow); // #110: Check for Updates, installs at once
    }

    private static async Task AssertAccepted(HttpResponseMessage response) =>
        Assert.True(response.StatusCode == System.Net.HttpStatusCode.Accepted,
            $"expected 202, got {(int)response.StatusCode} {response.ReasonPhrase} from {response.RequestMessage?.RequestUri}: "
            + await response.Content.ReadAsStringAsync());

    [Fact]
    public async Task ContainersSayItIsNotForThem() =>
        Assert.Equal(System.Net.HttpStatusCode.NotImplemented, (await Post(Serve(new LinuxHost()))).StatusCode);

    [Fact]
    public async Task OsUpdatesAreRefusedWhereTheMachineCantInstallThem() => // #193: Unraid, no host helper, an older host
        Assert.Equal(System.Net.HttpStatusCode.NotImplemented,
            (await Post(Serve(new LinuxHost()).Replace("update-check", "os-update"))).StatusCode);

    [Fact]
    public async Task OsUpdatesStartWhereTheHostCanInstallThem()
    {
        var host = new OsHost();
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await Post(Serve(host).Replace("update-check", "os-update"), token: null)).StatusCode);
        Assert.Null(host.Reason);
        Assert.Equal(System.Net.HttpStatusCode.Accepted, (await Post(Serve(host).Replace("update-check", "os-update"))).StatusCode);
        Assert.NotNull(host.Reason);
    }

    private sealed class OsHost : IAgentHost
    {
        public string? Reason { get; private set; }
        public ControlStatus Status { get; } = new();
        public FleetProfile ReadProfile() => new();
        public bool ApplyProfile(FleetProfile profile) => false;
        public string? RequestOsUpdate(string reason) => (Reason = reason) is not null ? "test helper" : null;
    }

    [Fact]
    public async Task NeedsTheToken()
    {
        var host = new Host(selfUpdating: true);
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await Post(Serve(host), token: null)).StatusCode);
        Assert.Equal(0, host.Requests);
    }

    public void Dispose()
    {
        _client.Dispose();
        foreach (var l in _listeners)
        {
            l.Stop();
            l.Close();
        }
    }
}
