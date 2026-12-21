using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using DeviceMaster.App.Headless;

namespace DeviceMaster.Core.Tests;

/// <summary>
/// #146: the agent's own listener gates POST /config.json behind the agent token (writes change
/// fan/RGB/mode), while GET /config.json stays open so the dashboard still renders on the trusted
/// tailnet/LAN. The 403 carries { needToken } so the shared dashboard's opWrite helper prompts.
/// </summary>
public sealed class HeadlessConfigAuthTests : IDisposable
{
    private readonly string _dir;
    private readonly string _configPath;
    private readonly string _token;
    private readonly HeadlessWebServer _server;
    private readonly HttpClient _client = new();
    private readonly string _base;

    public HeadlessConfigAuthTests()
    {
        _dir = Directory.CreateTempSubdirectory("dm-headless-auth").FullName;
        _configPath = Path.Combine(_dir, "config.json");
        File.WriteAllText(_configPath, new HeadlessConfig().Save());

        var loop = new HeadlessLoop(HeadlessConfig.Load(_configPath));
        var port = FreePort();
        _base = $"http://localhost:{port}";
        _server = new HeadlessWebServer(loop, port, _ => { }, _configPath, ["localhost"]);
        _server.Start();

        // the server mints the agent token next to the config file on start
        _token = File.ReadAllText(Path.Combine(_dir, "agent-token")).Trim();
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private HttpRequestMessage Post(string? token, string json)
    {
        var r = new HttpRequestMessage(HttpMethod.Post, $"{_base}/config.json")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (token is not null)
        {
            r.Headers.Authorization = new("Bearer", token);
        }

        return r;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-token-wrong-token-wrong-token")]
    public async Task PostConfigWithoutTheTokenIsRejectedAndChangesNothing(string? token)
    {
        var before = File.ReadAllText(_configPath);

        var response = await _client.SendAsync(Post(token, """{"rgbR":200}"""));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("needToken", await response.Content.ReadAsStringAsync());
        Assert.Equal(before, File.ReadAllText(_configPath)); // no uncredentialed write
    }

    [Fact]
    public async Task PostConfigWithTheTokenIsAccepted()
    {
        var response = await _client.SendAsync(Post(_token, """{"rgbR":200}"""));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"ok\":true", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TheDashboardSignsInWithTheTokenThenWritesWithTheCookie()
    {
        // #244: the agent's own page uses the same HttpOnly sign-in cookie as the hub's
        using var client = new HttpClient(new HttpClientHandler { UseCookies = false });
        var signIn = new HttpRequestMessage(HttpMethod.Post, $"{_base}/api/session") { Content = new StringContent("{}") };
        signIn.Headers.Authorization = new("Bearer", _token);
        var ok = await client.SendAsync(signIn);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var set = Assert.Single(ok.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith("dm-agent-session=", set);
        Assert.Contains("HttpOnly", set);
        var cookie = set.Split(';')[0];

        var crossSite = Post(null, """{"rgbR":201}""");
        crossSite.Headers.Add("Cookie", cookie);
        crossSite.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(crossSite)).StatusCode);

        var sameOrigin = Post(null, """{"rgbR":202}""");
        sameOrigin.Headers.Add("Cookie", cookie);
        sameOrigin.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(sameOrigin)).StatusCode);

        var wrong = new HttpRequestMessage(HttpMethod.Post, $"{_base}/api/session") { Content = new StringContent("{}") };
        wrong.Headers.Authorization = new("Bearer", "wrong-token-wrong-token-wrong-token");
        var refused = await client.SendAsync(wrong);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.False(refused.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task GetConfigStaysOpenSoTheDashboardStillRenders()
    {
        var response = await _client.GetAsync($"{_base}/config.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    public void Dispose()
    {
        _server.Dispose();
        _client.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }
}
