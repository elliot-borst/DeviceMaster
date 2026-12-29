using System.Net;
using System.Text;
using System.Text.Json;
using DeviceMaster.Control;
using DeviceMaster.Hub;

namespace DeviceMaster.Core.Tests;

/// <summary>
/// Operator token for hub writes (#145, SecurityStack audit 2026-12-12). The forgeable Tailscale-User-Login
/// header must not authorise a write on its own; a human's write needs the operator token.
/// </summary>
public sealed class HubOperatorTokenTests : IDisposable
{
    private const string OpToken = "operator-token-0123456789abcdef0123456";
    private readonly string _dir = Directory.CreateTempSubdirectory("dm-hub-op-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void LoadOrCreateGeneratesPersistsAndMatches()
    {
        var file = Path.Combine(_dir, "operator-token");
        var created = HubOperatorToken.LoadOrCreate(file);
        Assert.True(File.Exists(file));
        var token = File.ReadAllText(file).Trim();
        Assert.True(token.Length >= HubOperatorToken.MinimumTokenLength);
        Assert.True(created.Matches($"Bearer {token}"));
        Assert.False(created.Matches($"Bearer {token}x"));
        Assert.False(created.Matches(token));  // not a bearer header
        Assert.False(created.Matches(null));

        // an existing good token is loaded unchanged; a too-short one is replaced
        Assert.Equal(token, File.ReadAllText(HubOperatorToken.LoadOrCreate(file).FilePath).Trim());
        File.WriteAllText(file, "tooshort");
        var regenerated = File.ReadAllText(HubOperatorToken.LoadOrCreate(file).FilePath).Trim();
        Assert.True(regenerated.Length >= HubOperatorToken.MinimumTokenLength);
        Assert.NotEqual("tooshort", regenerated);
    }

    [Fact]
    public void AuthorizationHeaderIsTheBearerTheHubAccepts()
    {
        var file = Path.Combine(_dir, "operator-token");
        File.WriteAllText(file, OpToken + "\n");
        var token = HubOperatorToken.LoadOrCreate(file);
        Assert.Equal("Bearer " + OpToken, token.AuthorizationHeader()); // #238: the Fleet page's fallback sends this
        Assert.True(token.Matches(token.AuthorizationHeader()));
    }

    [Fact]
    public async Task ForgedTailscaleHeaderCannotWriteWithoutTheToken()
    {
        var (web, store, port) = StartHub();
        using (web)
        {
            using var client = new HttpClient();
            var url = $"http://127.0.0.1:{port}/api/fleet/settings/lighting";

            // the audit finding: a client that forges the identity header but has no token must be refused
            using var forged = new HttpRequestMessage(HttpMethod.Put, url) { Content = Body() };
            forged.Headers.Add("Tailscale-User-Login", "attacker@evil");
            using var response = await client.SendAsync(forged);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Contains("needToken", await response.Content.ReadAsStringAsync());

            // nothing changed
            Assert.Empty(store.State.Managed);
        }
    }

    [Fact]
    public async Task OperatorTokenAuthorisesAndAuditsTheHeaderUserElseOperator()
    {
        var (web, store, port) = StartHub();
        using (web)
        {
            using var client = new HttpClient();
            var url = $"http://127.0.0.1:{port}/api/fleet/settings/lighting";

            // token + serve-provided identity: authorised, audited under the human's name
            using (var req = new HttpRequestMessage(HttpMethod.Put, url) { Content = Body() })
            {
                req.Headers.Authorization = new("Bearer", OpToken);
                req.Headers.Add("Tailscale-User-Login", "elliot@example.com");
                using var ok = await client.SendAsync(req);
                Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            }

            Assert.Contains(FleetSection.Lighting, store.State.Managed);
            Assert.Contains("elliot@example.com", JsonSerializer.Serialize(store.RecentAudit(5)));

            // token but no header (e.g. a native hub without serve): authorised, audited as "operator"
            using (var req = new HttpRequestMessage(HttpMethod.Put, url) { Content = Body() })
            {
                req.Headers.Authorization = new("Bearer", OpToken);
                using var ok = await client.SendAsync(req);
                Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            }

            Assert.Contains("operator", JsonSerializer.Serialize(store.RecentAudit(5)));

            // a wrong token: refused
            using (var req = new HttpRequestMessage(HttpMethod.Put, url) { Content = Body() })
            {
                req.Headers.Authorization = new("Bearer", "not-the-operator-token-0123456789abcd");
                using var denied = await client.SendAsync(req);
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            }
        }
    }

    [Fact]
    public async Task TrustedTailscaleIdentityWritesWithoutTheTokenOnlyWhenOptedIn()
    {
        // #170: a hub only tailscale serve can reach may take the serve-provided login as the operator
        var (web, store, port) = StartHub(trustTailscaleIdentity: true);
        using (web)
        {
            using var client = new HttpClient();
            var url = $"http://127.0.0.1:{port}/api/fleet/settings/lighting";
            using var req = new HttpRequestMessage(HttpMethod.Put, url) { Content = Body() };
            req.Headers.Add("Tailscale-User-Login", "elliot@example.com");
            req.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin"); // #251: from the hub's own page
            using var ok = await client.SendAsync(req);
            Assert.True(ok.IsSuccessStatusCode, await ok.Content.ReadAsStringAsync());
            Assert.Contains("elliot@example.com", JsonSerializer.Serialize(store.RecentAudit(5)));

            // still no write with neither a login nor a token
            using var anonymous = await client.PutAsync(url, Body());
            Assert.Equal(HttpStatusCode.Forbidden, anonymous.StatusCode);
        }
    }

    [Theory]
    [InlineData("Sec-Fetch-Site", "cross-site")]
    [InlineData("Sec-Fetch-Site", "same-site")]
    [InlineData("Sec-Fetch-Site", "none")]
    [InlineData("Origin", "https://evil.example")]
    [InlineData("Origin", "null")]
    [InlineData(null, null)]                      // neither header: origin unknown
    public async Task TheTailscaleLoginNeverWritesFromAnotherOrigin(string? header, string? value)
    {
        // #251: serve adds the login to every request from the user's device, so another site could ride on it
        var (web, store, port) = StartHub(trustTailscaleIdentity: true);
        using (web)
        {
            using var client = new HttpClient();
            var writes = new (HttpMethod Method, string Path)[]
            {
                (HttpMethod.Put, "/api/fleet/settings/lighting"),
                (HttpMethod.Post, "/api/fleet/machines/any/power"),
                (HttpMethod.Post, "/api/fleet/machines/any/update"),
                (HttpMethod.Post, "/api/fleet/machines/any/os-update"),
            };
            foreach (var (method, path) in writes)
            {
                using var req = new HttpRequestMessage(method, $"http://127.0.0.1:{port}{path}") { Content = Body() };
                req.Headers.Add("Tailscale-User-Login", "elliot@example.com");
                if (header is not null)
                {
                    req.Headers.TryAddWithoutValidation(header, value);
                }

                using var refused = await client.SendAsync(req);
                Assert.True(refused.StatusCode == HttpStatusCode.Forbidden, $"{method} {path}: {refused.StatusCode}");
            }

            Assert.Empty(store.State.Managed);
        }
    }

    [Theory]
    [InlineData(new[] { "127.0.0.1" }, true, true)]
    [InlineData(new[] { "127.0.0.1", "::1" }, true, true)]
    [InlineData(new[] { "0.0.0.0" }, true, false)]
    [InlineData(new[] { "127.0.0.1", "100.64.0.5" }, true, false)]
    [InlineData(new[] { "127.0.0.1" }, false, false)]
    public void TrustingTheLoginNeedsAContainerAndLoopbackOnly(string[] binds, bool inContainer, bool allowed) =>
        Assert.Equal(allowed, HubWebServer.TrustTailscaleIdentityRefusal(binds, inContainer) is null);

    [Theory]
    [InlineData(new[] { "lo", "eth0", "tailscale0" }, false)]   // sidecar / bridge-network namespace
    [InlineData(new[] { "lo", "enp3s0", "docker0", "veth1a2b", "tailscale0" }, true)] // network_mode: host
    [InlineData(new[] { "lo", "eno1", "br-5f2c9d" }, true)]
    public void AHostNetworkContainerCannotTrustTheLogin(string[] interfaces, bool host)
    {
        // #185: a host-network container shares the host's loopback, so the header is forgeable there
        Assert.Equal(host, HubWebServer.SharesHostNetwork(interfaces));
        Assert.Equal(host, HubWebServer.TrustTailscaleIdentityRefusal(["127.0.0.1"], inContainer: true, interfaces) is not null);
    }

    [Fact]
    public async Task ABrowserSignsInOnceAndWritesWithAnHttpOnlyCookie()
    {
        // #244: the page trades the token for a session cookie and never keeps the token itself
        var (web, store, port) = StartHub();
        using (web)
        {
            using var client = new HttpClient(new HttpClientHandler { UseCookies = false });
            var origin = $"http://127.0.0.1:{port}";

            // a wrong token gets no cookie
            using (var bad = new HttpRequestMessage(HttpMethod.Post, origin + "/api/session") { Content = new StringContent("{}") })
            {
                bad.Headers.Authorization = new("Bearer", OpToken + "x");
                using var refused = await client.SendAsync(bad);
                Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
                Assert.False(refused.Headers.Contains("Set-Cookie"));
            }

            string cookie;
            using (var signIn = new HttpRequestMessage(HttpMethod.Post, origin + "/api/session") { Content = new StringContent("{}") })
            {
                signIn.Headers.Authorization = new("Bearer", OpToken);
                using var ok = await client.SendAsync(signIn);
                Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
                var set = Assert.Single(ok.Headers.GetValues("Set-Cookie"));
                Assert.Contains("HttpOnly", set);
                Assert.Contains("SameSite=Strict", set);
                Assert.Contains("Path=/", set);
                Assert.DoesNotContain(OpToken, set); // a random session id, not the token
                Assert.DoesNotContain("Secure", set); // plain http: a browser would drop a Secure cookie
                cookie = set.Split(';')[0];
            }

            // the cookie alone, from one of the hub's own pages: allowed, audited as the operator
            using (var write = Put(port, cookie, ("Sec-Fetch-Site", "same-origin")))
            using (var ok = await client.SendAsync(write))
            {
                Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            }

            Assert.Contains(FleetSection.Lighting, store.State.Managed);
            Assert.Contains("operator", JsonSerializer.Serialize(store.RecentAudit(5)));

            // an older browser without Sec-Fetch-Site: Origin must be this hub
            using (var write = Put(port, cookie, ("Origin", origin)))
            using (var ok = await client.SendAsync(write))
            {
                Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            }

            // a made-up session id is refused
            using (var write = Put(port, "dm-hub-session=00112233", ("Sec-Fetch-Site", "same-origin")))
            using (var refused = await client.SendAsync(write))
            {
                Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            }
        }
    }

    [Theory]
    [InlineData("Sec-Fetch-Site", "same-site")]   // another port or subdomain: SameSite=Strict still sends the cookie
    [InlineData("Sec-Fetch-Site", "cross-site")]
    [InlineData("Sec-Fetch-Site", "none")]
    [InlineData("Origin", "http://127.0.0.1:1")]  // no Sec-Fetch-Site, Origin of another port
    [InlineData("Origin", "null")]
    [InlineData(null, null)]                      // neither header: origin unknown
    public async Task TheCookieAloneNeverWritesFromAnotherOrigin(string? header, string? value)
    {
        // #244 (DM-NET-3): a page elsewhere on the same host can make the browser send the cookie; it must not write
        var (web, store, port) = StartHub();
        using (web)
        {
            using var client = new HttpClient(new HttpClientHandler { UseCookies = false });
            string cookie;
            using (var signIn = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/api/session") { Content = new StringContent("{}") })
            {
                signIn.Headers.Authorization = new("Bearer", OpToken);
                using var ok = await client.SendAsync(signIn);
                cookie = ok.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
            }

            using var write = header is null ? Put(port, cookie) : Put(port, cookie, (header, value!));
            using var refused = await client.SendAsync(write);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Empty(store.State.Managed);
        }
    }

    [Fact]
    public void SessionsExpireAndOnlyTheirOwnCookieCounts()
    {
        var now = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
        var sessions = new BrowserSessions("dm-hub-session", () => now);
        var id = sessions.Create();
        Assert.True(sessions.Valid($"theme=dark; dm-hub-session={id}"));
        Assert.False(sessions.Valid($"dm-agent-session={id}")); // another server's cookie name
        Assert.False(sessions.Valid(null));
        Assert.True(sessions.Valid($"dm-hub-session=planted-by-another-port; dm-hub-session={id}")); // a junk one can't hide it
        now += BrowserSessions.Lifetime;
        Assert.False(sessions.Valid($"dm-hub-session={id}"));
    }

    [Fact]
    public void TheSecureFlagFollowsTheOriginalScheme()
    {
        var sessions = new BrowserSessions("dm-hub-session");
        var https = new System.Collections.Specialized.NameValueCollection { ["Origin"] = "https://hub.example.ts.net" };
        var proxied = new System.Collections.Specialized.NameValueCollection { ["X-Forwarded-Proto"] = "https" };
        Assert.EndsWith("; Secure", sessions.SetCookie("x", https, secureConnection: false));
        Assert.EndsWith("; Secure", sessions.SetCookie("x", proxied, secureConnection: false));
        Assert.EndsWith("; Secure", sessions.SetCookie("x", new(), secureConnection: true));
        Assert.DoesNotContain("Secure", sessions.SetCookie("x", new(), secureConnection: false));
    }

    [Fact]
    public void OldSessionsMakeRoomForNewOnes()
    {
        var now = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
        var sessions = new BrowserSessions("s", () => now);
        var first = sessions.Create();
        for (var i = 1; i < BrowserSessions.MaxSessions; i++)
        {
            now = now.AddSeconds(1);
            sessions.Create();
        }

        Assert.True(sessions.Valid($"s={first}"));
        now = now.AddSeconds(1);
        var newest = sessions.Create();
        Assert.False(sessions.Valid($"s={first}")); // the oldest went
        Assert.True(sessions.Valid($"s={newest}"));
    }

    private static HttpRequestMessage Put(int port, string cookie, params (string Name, string Value)[] headers)
    {
        var req = new HttpRequestMessage(HttpMethod.Put, $"http://127.0.0.1:{port}/api/fleet/settings/lighting") { Content = Body() };
        req.Headers.Add("Cookie", cookie);
        foreach (var (name, value) in headers)
        {
            req.Headers.TryAddWithoutValidation(name, value);
        }

        return req;
    }

    private (HubWebServer Web, FleetStore Store, int Port) StartHub(bool trustTailscaleIdentity = false)
    {
        var store = new FleetStore(Path.Combine(_dir, $"fleet-{Guid.NewGuid():N}.json"));
        var hub = new FleetHub(new HubConfig(), _ => { }, store: store);
        var opFile = Path.Combine(_dir, $"op-{Guid.NewGuid():N}");
        File.WriteAllText(opFile, OpToken);  // known value for the assertions
        var op = HubOperatorToken.LoadOrCreate(opFile);
        var port = FreePort();
        var web = new HubWebServer(hub, port, _ => { }, ["127.0.0.1"], operatorToken: op, trustTailscaleIdentity: trustTailscaleIdentity);
        web.Start();
        return (web, store, port);
    }

    private static StringContent Body() => new(
        """{"RgbEnabled":true,"RgbOff":false,"RgbEffect":"Static","RgbR":150,"RgbG":0,"RgbB":255,"RgbBrightness":100,"Blackout":false}""",
        Encoding.UTF8, "application/json");

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}
