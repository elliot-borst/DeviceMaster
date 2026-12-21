using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeviceMaster.Control;
using DeviceMaster.Core.Curves;
using DeviceMaster.Hub;

namespace DeviceMaster.Core.Tests;

/// <summary>
/// #241 (SecurityStack DM-NET-2): the hub's per-machine page must not pass what an agent sends to the browser
/// as-is. A compromised host could otherwise put markup into its settings and run script in the hub's origin.
/// </summary>
public sealed class HubAgentSettingsTests : IDisposable
{
    private const string Token = "fedcba9876543210fedcba9876543210";
    private const string Markup = "<img src=x onerror=alert(1)>";

    private static string Honest()
    {
        var s = new ControlSettings();
        s.CurvePoints = [new CurvePoint(40, 30), new CurvePoint(85, 100)];
        return JsonSerializer.Serialize(s, AgentApi.Json);
    }

    [Fact]
    public void HonestSettingsComeBackWrappedAndTyped()
    {
        var (status, body) = HubWebServer.RetypeAgentSettings("box", 200, Honest());

        Assert.Equal(200, status);
        using var doc = JsonDocument.Parse(body);
        var points = doc.RootElement.GetProperty("Control").GetProperty("CurvePoints");
        Assert.Equal(2, points.GetArrayLength());
        foreach (var p in points.EnumerateArray())
        {
            Assert.Equal(JsonValueKind.Number, p.GetProperty("TemperatureC").ValueKind);
            Assert.Equal(JsonValueKind.Number, p.GetProperty("DutyPercent").ValueKind);
        }
    }

    [Fact]
    public void EveryFieldThePageReadsSurvivesTheRoundTrip()
    {
        var s = new ControlSettings
        {
            Source = CurveSource.Gpu,
            RgbEnabled = true,
            RgbEffect = DeviceMaster.Core.Lighting.RgbEffect.Static,
            RgbR = 12,
            RgbG = 34,
            RgbB = 56,
            RgbBrightness = 70,
            RgbSpeed = 3,
            TurzxScreen = LcdMode.Metrics,
            TurzxBrightness = 40,
        };
        s.CurvePoints = [new CurvePoint(35, 25), new CurvePoint(80, 90)];
        var agent = JsonSerializer.Serialize(s, AgentApi.Json);

        var (status, body) = HubWebServer.RetypeAgentSettings("box", 200, agent);

        Assert.Equal(200, status);
        // byte for byte what the agent sent: names for enums (the page's normalize() expects them), same numbers
        Assert.Equal($"{{\"Control\":{agent}}}", body);
        using var doc = JsonDocument.Parse(body);
        var c = doc.RootElement.GetProperty("Control");
        Assert.Equal("Gpu", c.GetProperty("Source").GetString());
        Assert.Equal("Static", c.GetProperty("RgbEffect").GetString());
        Assert.Equal(JsonValueKind.String, c.GetProperty("Mode").ValueKind);
    }

    [Fact]
    public void AScreenModeThisHubDoesntKnowDoesntBreakThePage()
    {
        // a newer agent may add a screen mode; the hub must still serve the rest of its settings
        var newer = Honest().TrimEnd('}') + ""","TurzxScreen":"Hologram","BlackoutPrevTurzx":"Hologram"}""";

        var (status, body) = HubWebServer.RetypeAgentSettings("box", 200, newer);

        Assert.Equal(200, status);
        Assert.Equal("Unmanaged", JsonDocument.Parse(body).RootElement.GetProperty("Control").GetProperty("TurzxScreen").GetString());
    }

    [Theory]
    [InlineData("""{"SourceCurves":null}""")]
    [InlineData("""{"CurvePoints":[null,{"TemperatureC":85,"DutyPercent":100}]}""")]
    public void SettingsTheRepairCodeCantTakeAreA502NotACrash(string body) =>
        Assert.Equal(502, HubWebServer.RetypeAgentSettings("box", 200, body).Status);

    [Fact]
    public void MarkupInACurvePointIsRefused()
    {
        var evil = $$"""{"CurvePoints":[{"TemperatureC":"{{Markup}}","DutyPercent":30},{"TemperatureC":85,"DutyPercent":100}]}""";

        var (status, body) = HubWebServer.RetypeAgentSettings("box", 200, evil);

        Assert.Equal(502, status);
        Assert.DoesNotContain("<", body);
    }

    [Fact]
    public void FieldsTheHubDoesntKnowAreDropped()
    {
        var evil = Honest().TrimEnd('}') + $$""","Injected":"{{Markup}}"}""";

        var (status, body) = HubWebServer.RetypeAgentSettings("box", 200, evil);

        Assert.Equal(200, status);
        Assert.DoesNotContain("Injected", body);
        Assert.DoesNotContain("onerror", body);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[1,2]")]
    public void UnreadableSettingsAreA502(string body)
    {
        var (status, answer) = HubWebServer.RetypeAgentSettings("box", 200, body);

        Assert.Equal(502, status);
        Assert.False(JsonDocument.Parse(answer).RootElement.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void OversizedSettingsAreA502()
    {
        var huge = Honest().TrimEnd('}') + $$""","Pad":"{{new string('x', HubWebServer.MaxAgentSettingsChars)}}"}""";

        Assert.Equal(502, HubWebServer.RetypeAgentSettings("box", 200, huge).Status);
    }

    [Fact]
    public void AnErrorKeepsItsCodeButNotTheAgentsBody()
    {
        var (status, body) = HubWebServer.RetypeAgentSettings("box", 500, $"<html>{Markup}</html>");

        Assert.Equal(500, status);
        Assert.Equal("box answered 500", JsonDocument.Parse(body).RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public void AnErrorMessageIsKeptAsPlainJsonTextOnly()
    {
        var (status, body) = HubWebServer.RetypeAgentSettings("box", 501, """{"error":"settings are not offered by this machine","extra":"<b>"}""");

        Assert.Equal(501, status);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal("settings are not offered by this machine", doc.RootElement.GetProperty("error").GetString());
        Assert.False(doc.RootElement.TryGetProperty("extra", out _));
    }

    [Fact]
    public void PatchAnswerKeepsOnlyOkAndApplied()
    {
        var (status, body) = HubWebServer.RetypeAgentPatchAnswer("box", 200, $$"""{"ok":true,"applied":["RgbR=150"],"html":"{{Markup}}"}""");

        Assert.Equal(200, status);
        using var doc = JsonDocument.Parse(body);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("RgbR=150", Assert.Single(doc.RootElement.GetProperty("applied").EnumerateArray()).GetString());
        Assert.DoesNotContain("html", body);
    }

    [Fact]
    public void UnreadablePatchAnswerIsA502()
    {
        Assert.Equal(502, HubWebServer.RetypeAgentPatchAnswer("box", 200, """{"ok":"<b>"}""").Status);
        Assert.Equal(502, HubWebServer.RetypeAgentPatchAnswer("box", 200, "<html>").Status);
    }

    [Fact]
    public void ScriptNonceIsOnThePagesScriptAndInItsPolicy()
    {
        var html = HubWebServer.WithScriptNonce(AgentDashboardPage.Html, "abc123");
        var csp = HubWebServer.PageCsp("abc123");

        Assert.DoesNotContain("<script>", html);
        Assert.Contains("<script nonce=\"abc123\">", html);
        Assert.Contains("script-src 'nonce-abc123'", csp);
        Assert.DoesNotContain("unsafe", csp.Split("script-src")[1].Split(';')[0]);
        Assert.Contains("frame-ancestors 'none'", csp);
    }

    [Fact]
    public void PageCoercesCurvePointsToNumbers()
    {
        // the defence in the page itself: the points reach the SVG markup only through Number()
        Assert.Contains("Number(x.TemperatureC), Number(x.DutyPercent)", AgentDashboardPage.Html);
        Assert.DoesNotContain("<title>${p[0]}", AgentDashboardPage.Html);
    }

    // ---- through the hub, with a fake agent that sends markup ----

    private sealed class EvilHost : IAgentHost
    {
        public ControlStatus Status { get; } = new() { Running = true };

        public FleetProfile ReadProfile() => new();

        public bool ApplyProfile(FleetProfile profile) => false;

        public string? ReadSettingsJson() =>
            $$"""{"CurvePoints":[{"TemperatureC":"{{Markup}}","DutyPercent":30},{"TemperatureC":85,"DutyPercent":100}]}""";
    }

    private readonly HttpListener _agent = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("dm-hub-241-").FullName;
    private HubWebServer? _web;

    public void Dispose()
    {
        _web?.Dispose();
        try
        {
            _agent.Stop();
            _agent.Close();
            Directory.Delete(_dir, recursive: true);
        }
        catch
        {
        }
    }

    private int StartHubWithEvilAgent()
    {
        var agentUrl = $"http://localhost:{FreePort()}";
        _agent.Prefixes.Add(agentUrl + "/");
        _agent.Start();
        var api = new AgentApi(new EvilHost(), Token);
        new Thread(() =>
        {
            while (_agent.IsListening)
            {
                try
                {
                    var ctx = _agent.GetContext();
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

        var tokenFile = Path.Combine(_dir, "agent-token");
        File.WriteAllText(tokenFile, Token + "\n");
        var hub = new FleetHub(new HubConfig { Agents = [new HubAgent { Name = "Evil", Url = agentUrl, TokenFile = tokenFile }] },
            _ => { }, store: new FleetStore(Path.Combine(_dir, "fleet.json")));
        var port = FreePort();
        _web = new HubWebServer(hub, port, _ => { }, ["127.0.0.1"]);
        _web.Start();
        return port;
    }

    [Fact]
    public async Task HubRefusesAnAgentsMarkupAndLocksThePageDown()
    {
        var port = StartHubWithEvilAgent();
        using var client = new HttpClient();

        using var config = await client.GetAsync($"http://127.0.0.1:{port}/m/Evil/config.json");
        Assert.Equal(HttpStatusCode.BadGateway, config.StatusCode);
        Assert.DoesNotContain("onerror", await config.Content.ReadAsStringAsync());
        Assert.Equal("nosniff", Assert.Single(config.Headers.GetValues("X-Content-Type-Options")));

        using var page = await client.GetAsync($"http://127.0.0.1:{port}/m/Evil/");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var csp = Assert.Single(page.Headers.GetValues("Content-Security-Policy"));
        var nonce = Regex.Match(csp, "'nonce-([^']+)'").Groups[1].Value;
        Assert.NotEmpty(nonce);
        Assert.Contains($"<script nonce=\"{nonce}\">", await page.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/display")]
    [InlineData("/screens")]
    public async Task EveryHubPageRunsOnlyItsOwnScript(string path)
    {
        // #243: the Servers dashboard, the wall display and Screens get the same nonce-only policy as the machine page
        var port = StartHubWithEvilAgent();
        using var client = new HttpClient();

        using var page = await client.GetAsync($"http://127.0.0.1:{port}{path}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var csp = Assert.Single(page.Headers.GetValues("Content-Security-Policy"));
        var nonce = Regex.Match(csp, "'nonce-([^']+)'").Groups[1].Value;
        Assert.NotEmpty(nonce);
        Assert.Contains("frame-ancestors 'none'", csp);
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains($"<script nonce=\"{nonce}\">", html);
        Assert.DoesNotContain("<script>", html);
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}
