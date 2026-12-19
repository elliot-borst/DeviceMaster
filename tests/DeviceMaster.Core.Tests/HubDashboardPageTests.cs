using System.Net;
using System.Text.RegularExpressions;
using DeviceMaster.Control;
using DeviceMaster.Hub;

namespace DeviceMaster.Core.Tests;

/// <summary>The one fleet dashboard (#200): the hub's /, the wall display's /display and the Windows app.</summary>
public class HubDashboardPageTests
{
    private static readonly string Page = HubDashboardPage.Html;

    [Fact]
    public void TheQuickLightingEndsInABlackoutToggleNotLightsOff()
    {
        // #138: the top bar's lighting ends in Blackout (lights + screens dark), not a plain "Off"; tapping it again undoes it
        Assert.Contains("onclick=\"toggleBlackout()\">Blackout</button>", Page);
        Assert.Contains("setLights({Blackout: !blackoutOn()})", Page);
        Assert.DoesNotContain("setLights({RgbOff:true})", Page);
        Assert.Contains("effectSelect(\"chip effsel\"", Page); // the effects are one dropdown now (#214)
    }

    [Fact]
    public void TheDashboardFillsTheScreenWithoutScrolling()
    {
        Assert.Contains("body.v-dash { height:100vh; height:100dvh; overflow:hidden;", Page);
        Assert.Contains("grid-template-rows:repeat(var(--rows,1),minmax(0,1fr))", Page); // rows share the height left, never grow past it
        Assert.Contains("new ResizeObserver(layout)", Page);
    }

    [Theory]
    [InlineData("go('cooling')")]
    [InlineData("go('lighting')")]
    [InlineData("location.href = '/screens'")] // the fleet Screens page (#202)
    [InlineData("const screensLink = name => \"/screens\" + kioskQ + \"#\" + encodeURIComponent(name);")] // a drill-down links to its row there
    [InlineData("go('status')")]
    [InlineData("go('dash')")] // the back button on every page behind the dashboard
    [InlineData("go(\"m\", ${J(m.Name)})")] // a tile opens that machine's drill-down
    [InlineData("powerMenu(${J(m.Name)})")]
    [InlineData("askPower(${J(m.Name)}, \"on\")")] // wake-on-LAN for a machine that is off
    [InlineData("updateNow(${J(m.Name)})")]
    [InlineData("osUpdate(${J(m.Name)})")]
    [InlineData("/api/fleet/machines/${encodeURIComponent(name)}/power")]
    [InlineData("/api/fleet/machines/${encodeURIComponent(name)}/update")]
    [InlineData("/api/fleet/machines/${encodeURIComponent(name)}/os-update")]
    [InlineData("/api/fleet/settings/lighting")]
    [InlineData("href=\"/m/${esc(encodeURIComponent(m.Name))}/${kioskQ}\"")] // the full agent page, one tap further
    public void TheKeyControlsAreThere(string control) => Assert.Contains(control, Page);

    [Fact]
    public void WritesStillAskForTheOperatorToken()
    {
        // #145: every write goes through opWrite, which asks for the token once when the hub says it's needed
        Assert.Contains("if (j && j.needToken)", Page);
        Assert.Contains("sessionStorage.getItem(\"dm-op-token\")", Page);
        Assert.DoesNotMatch(new Regex(@"fetch\([^)]*method:\s*""(PUT|POST)"""), Page);
    }

    [Fact]
    public void MachineDataIsAlwaysEscaped()
    {
        // #153: the escaper covers the quote that used to break out of single-quoted handlers ...
        Assert.Contains("""const esc = s => String(s ?? "").replace(/[&<>"']/g""", Page);
        Assert.Contains("const on = js => `onclick=\"${esc(js)}\"`;", Page);
        // ... no handler is single-quoted any more, and no machine field is ever interpolated raw
        Assert.DoesNotContain("onclick='", Page);
        Assert.DoesNotMatch(new Regex(@"\$\{(m|d|x|full|s)\.(Name|Platform|Health|Error|OsSummary|Family|PushError|SyncError|MachineName|Source|Mode|Url|Current|TimeLeft|m)\}"), Page);
        Assert.Contains("<span class=\"nm\">${esc(m.Name)}</span>", Page);
    }

    [Fact]
    public void TheWallDisplayStaysInKioskModeAcrossPages()
    {
        // links out of the kiosk view carry ?kiosk=1; the pages they open come back to /display, by hand or after 2 idle minutes
        Assert.Contains("location.href = '/screens' + kioskQ", Page);
        Assert.Contains("href=\"/m/${esc(encodeURIComponent(m.Name))}/${kioskQ}\"", Page);
        Assert.Contains("home = kiosk ? \"/display\" : \"/\"", HubScreensPage.Html);
        Assert.Contains("location.href = home; }, 5000)", HubScreensPage.Html);
        Assert.Contains("<a href=\"${home}#m/${encodeURIComponent(m.Name)}\">", HubScreensPage.Html); // #m/, never a bare #name
        Assert.Contains("getElementById(\"fleetBack\").href = \"/display\"", AgentDashboardPage.Html);
    }

    [Fact]
    public void AFailedReadOrABadHashNeverBlanksThePage()
    {
        Assert.Contains("getJson(\"/api/fleet/settings\").catch(() => settings)", Page);
        Assert.Contains("} catch { return { kind:\"dash\" }; }", Page);
    }

    [Fact]
    public void TheTopBarAsksBeforeTakingOverEachServersLighting()
    {
        Assert.Contains("if (fleetManaged()) return sendFleetLights(patch);", Page);
        Assert.Contains("This sets every server's lighting to the fleet's", Page);
    }

    [Fact]
    public async Task TheHubServesOnePageAtRootAndDisplay()
    {
        using var hub = new FleetHub(new HubConfig(), _ => { });
        var port = FreePort();
        using var web = new HubWebServer(hub, port, _ => { }, ["127.0.0.1"]);
        web.Start();
        using var client = new HttpClient();
        var root = await client.GetStringAsync($"http://127.0.0.1:{port}/");
        var display = await client.GetStringAsync($"http://127.0.0.1:{port}/display");
        Assert.Equal(root, display); // the kiosk look comes from the path, in the page
        Assert.Contains("<title>DeviceMaster</title>", root);
        Assert.DoesNotContain(DeviceMaster.Core.Lighting.ColorPalette.Placeholder, root); // the palette is filled in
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
