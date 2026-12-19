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
            using var ok = await client.SendAsync(req);
            Assert.True(ok.IsSuccessStatusCode, await ok.Content.ReadAsStringAsync());
            Assert.Contains("elliot@example.com", JsonSerializer.Serialize(store.RecentAudit(5)));

            // still no write with neither a login nor a token
            using var anonymous = await client.PutAsync(url, Body());
            Assert.Equal(HttpStatusCode.Forbidden, anonymous.StatusCode);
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
