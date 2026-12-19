using System.Net;
using System.Text;
using DeviceMaster.Control;
using DeviceMaster.Hub;

namespace DeviceMaster.Core.Tests;

/// <summary>Fleet Screens (#202): the page, and a machine's own screen setting versus following the fleet.</summary>
public sealed class HubScreensPageTests : IDisposable
{
    private const string OpToken = "operator-token-0123456789abcdef0123456";
    private readonly string _dir = Directory.CreateTempSubdirectory("dm-hub-screens-").FullName;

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
    public void ThePageHasTheFleetAndPerMachineControls()
    {
        var html = HubScreensPage.Html;
        Assert.Contains("href=\"/\"", html);                       // back to the dashboard
        Assert.Contains("data-act=\"manage\"", html);              // Fleet / Each server
        Assert.Contains("data-act=\"mode\"", html);                // Dashboard / Off
        Assert.Contains("data-act=\"bri\"", html);                 // brightness
        Assert.Contains("data-act=\"follow\"", html);              // a machine back to the fleet
        Assert.Contains("data-act=\"own\"", html);                 // a machine's own setting
        Assert.Contains("/api/fleet/settings/screens", html);
        Assert.Contains("/screens`", html);                        // PUT /api/fleet/machines/{name}/screens
        Assert.Contains("opWrite", html);                          // the operator-token write helper (#145)
        Assert.Contains("min-height:44px", html);                  // touch targets
    }

    [Fact]
    public void MachineNamesAreAlwaysEscaped()
    {
        var html = HubScreensPage.Html;

        // the escaper covers quotes too: names go into attributes (data-m="…")
        Assert.Contains("\"'\":\"&#39;\"", html);
        Assert.Contains("N = esc(m.Name)", html);

        // a name is only ever written into the page escaped or URL-encoded, never raw (#153)
        Assert.DoesNotContain("${m.Name}", html);
        Assert.DoesNotContain("${name}", html);
        Assert.DoesNotContain("innerHTML = m.", html);
    }

    [Theory]
    [InlineData("box", "/screens#box")]
    [InlineData("<b>\"x' y", "/screens#%3Cb%3E%22x%27%20y")]
    public void LinkPointsAtTheMachinesRow(string machine, string link) => Assert.Equal(link, HubScreensPage.Link(machine));

    [Fact]
    public async Task TheHubServesThePage()
    {
        var (web, _, port) = StartHub();
        using (web)
        {
            using var client = new HttpClient();
            var page = await client.GetStringAsync($"http://127.0.0.1:{port}/screens");
            Assert.Contains("<title>Screens", page);
        }
    }

    [Fact]
    public async Task AMachineTakesItsOwnScreenSettingAndFollowsTheFleetAgain()
    {
        var (web, store, port) = StartHub();
        using (web)
        {
            using var client = new HttpClient();
            var url = $"http://127.0.0.1:{port}";

            Assert.Equal(HttpStatusCode.OK, await Put(client, $"{url}/api/fleet/settings/screens",
                """{"TurzxScreen":"Metrics","TurzxBrightness":80,"managed":true}"""));
            Assert.Contains(FleetSection.Screens, store.State.Managed);

            // its own setting: the machine's override, the fleet default unchanged
            Assert.Equal(HttpStatusCode.OK, await Put(client, $"{url}/api/fleet/machines/A/screens",
                """{"TurzxScreen":"Off","TurzxBrightness":30}"""));
            Assert.True(FleetOverrides.Has(store.State.Overrides["A"], FleetSection.Screens));
            var desired = store.State.DesiredFor("A", new FleetProfile());
            Assert.Equal(LcdMode.Off, desired.TurzxScreen);
            Assert.Equal(30, desired.TurzxBrightness);
            Assert.Equal(LcdMode.Metrics, store.State.Profile.TurzxScreen);

            // the override only covers screens: lighting and cooling still come from the fleet
            Assert.False(FleetOverrides.Has(store.State.Overrides["A"], FleetSection.Lighting));
            Assert.False(FleetOverrides.Has(store.State.Overrides["A"], FleetSection.Cooling));

            // back to following the fleet
            Assert.Equal(HttpStatusCode.OK, await Put(client, $"{url}/api/fleet/machines/A/screens", """{"follow":true}"""));
            Assert.False(FleetOverrides.Has(store.State.Overrides["A"], FleetSection.Screens));
            desired = store.State.DesiredFor("A", new FleetProfile());
            Assert.Equal(LcdMode.Metrics, desired.TurzxScreen);
            Assert.Equal(80, desired.TurzxBrightness);

            // an unknown machine is refused
            Assert.Equal(HttpStatusCode.NotFound, await Put(client, $"{url}/api/fleet/machines/nope/screens", """{"follow":true}"""));
        }
    }

    private static async Task<HttpStatusCode> Put(HttpClient client, string url, string json)
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        req.Headers.Authorization = new("Bearer", OpToken);
        using var response = await client.SendAsync(req);
        return response.StatusCode;
    }

    private (HubWebServer Web, FleetStore Store, int Port) StartHub()
    {
        var store = new FleetStore(Path.Combine(_dir, $"fleet-{Guid.NewGuid():N}.json"));
        var config = new HubConfig { Agents = [new HubAgent { Name = "A", Url = "http://localhost:1", TokenFile = "missing" }] };
        var hub = new FleetHub(config, _ => { }, store: store);
        var opFile = Path.Combine(_dir, $"op-{Guid.NewGuid():N}");
        File.WriteAllText(opFile, OpToken);
        var port = FreePort();
        var web = new HubWebServer(hub, port, _ => { }, ["127.0.0.1"], operatorToken: HubOperatorToken.LoadOrCreate(opFile));
        web.Start();
        return (web, store, port);
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}
