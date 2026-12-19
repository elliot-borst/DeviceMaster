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
    public void BlackoutIsTheLastOptionOfTheTopBarsEffectDropdown()
    {
        // #138, #227: Blackout (lights + screens dark) is an option of the effect dropdown, not a button of its own;
        // choosing it sends Blackout on, and choosing any effect turns it off again, as the old button and effects did
        Assert.Contains("effectSelect(\"chip effsel\", blackout ? BLACKOUT : live ? L.RgbEffect : \"\", `pickTopEffect(v)`, [[BLACKOUT, \"Blackout\"]])", Page);
        Assert.Contains("if (v === BLACKOUT) { swOpen = false; return setLights({Blackout:true}); }", Page);
        Assert.Contains("setLights({RgbEffect:v,RgbOff:false,Blackout:false});", Page);
        Assert.Contains("const all = EFFECTS.concat(extra || [])", Page);
        Assert.DoesNotContain("toggleBlackout", Page);
        Assert.DoesNotContain("setLights({RgbOff:true})", Page);
    }

    [Fact]
    public void TheColourSwatchesOnlyShowWhenAskedFor()
    {
        // #227: no row of swatches in the top bar; a colour chip shows while the lights are on Colour, and the swatches
        // open under it (picking Colour opens them too) and close after a pick, a tap outside or Escape
        Assert.DoesNotContain("swinline", Page);
        Assert.Contains("const chip = colour || swOpen ?", Page);
        Assert.Contains("${swOpen ? `<div class=\"swpop\">${sw}</div>` : \"\"}", Page);
        Assert.Contains("swOpen = v === \"Static\" && fleetManaged();", Page);
        Assert.Contains("${on(`pickColour(${J(h)})`)}", Page); // a swatch sets the colour and closes the swatches
        Assert.Contains("if (swOpen && t.isConnected && !(t.closest && t.closest(\"#lights\"))) { swOpen = false; lightsBar(); }", Page);
        Assert.Contains("if (e.key === \"Escape\") { fxEnd(); if (swOpen) { swOpen = false; lightsBar(); } }", Page);
    }

    [Fact]
    public void TheTopBarIsOneCompactRow()
    {
        // #227: no "4/4 online" pill (the tiles show who is online) and no strip of containers, downloads and disks
        Assert.DoesNotContain("online</span>", Page);
        Assert.DoesNotContain("id=\"extras\"", Page);
        Assert.DoesNotContain("function extras()", Page);
        Assert.DoesNotContain("sabnzbd", Page);
        Assert.DoesNotContain("Fullest disk", Page);
        // the fleet status is a dot (a count only when something needs a look), still opening the status page
        Assert.Contains("$(\"fleetText\").innerHTML = count ? `<span class=\"${worst}\">⚠ ${count}</span>` : \"\";", Page);
        Assert.Contains("id=\"fleetStatus\" onclick=\"go('status')\"", Page);
    }

    [Fact]
    public void EachTileShowsItsOwnDisks()
    {
        // #227: every machine has disks, so each tile shows its biggest ones as used / total with a thin bar
        Assert.Contains("${storage(m)}", Page);
        Assert.Contains("(m.Storage || []).filter(d => d.TotalBytes > 0).sort((a, b) => b.TotalBytes - a.TotalBytes).slice(0, 3)", Page);
        Assert.Contains("<span class=\"dn\">${esc(d.Name)}</span>", Page);
        Assert.Contains("grid-template-areas:\"hd\" \"sub\" \"mx\" \"st\"", Page);
    }

    [Fact]
    public void TheUpdateButtonsSitBesideThePowerButton()
    {
        // #227: in the header row, not a footer; one tick when DeviceMaster and the OS are both up to date,
        // otherwise a ⇪ button for each kind of update (the same symbol for both), and nothing for the other
        Assert.Contains("<span class=\"tl\">${updBtns(m, newest)}${powerBtn(m)}</span>", Page);
        Assert.DoesNotContain("class=\"ft\"", Page);
        Assert.Contains("if (!dmBehind && !osUpd && !dmBusy && !osBusy) {", Page);
        Assert.Contains("const what = \"Up to date: \" + [v != null ? `DeviceMaster v${v}` : \"\", osKnown ? \"OS\" : \"\"]", Page);
        Assert.Contains("aria-label=\"${esc(what)}\"", Page);
        Assert.Contains(">⇪ v${newest}</button>", Page);
        Assert.Contains("const label = `⇪ OS<span class=\"t\"> · ${esc(first)}</span>`;", Page);
        Assert.DoesNotContain("m.OsCanInstall ? \"⇪\" : m.OsBehind ? \"⚠\" : \"✓\"} OS", Page); // no ⚠ / ✓ OS chips on the tiles any more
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
