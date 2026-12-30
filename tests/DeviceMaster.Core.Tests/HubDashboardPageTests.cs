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
        Assert.Contains("effectSelect(\"chip effsel\", blackout ? BLACKOUT : live ? L.RgbEffect : \"\", v => pickTopEffect(v), [[BLACKOUT, \"Blackout\"]])", Page);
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
        Assert.Contains("${on(() => pickColour(h))}", Page); // a swatch sets the colour and closes the swatches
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
        Assert.Contains("$(\"fleetStatus\").addEventListener(\"click\", () => go(\"status\"));", Page);
    }

    [Fact]
    public void EachTileShowsItsOwnDisks()
    {
        // #227: every machine has disks, so each tile shows its biggest ones as used / total with a thin bar
        Assert.Contains("${storage(m)}", Page);
        Assert.Contains("(m.Storage || []).filter(d => d.TotalBytes > 0).sort((a, b) => b.TotalBytes - a.TotalBytes).slice(0, 3)", Page);
        Assert.Contains("<span class=\"dn\">${esc(d.Name)}</span>", Page);
        Assert.Contains("grid-template-areas:\"hd\" \"mx\" \"st\"", Page); // #231: a thin row under the numbers
    }

    [Fact]
    public void UptimeAndOsSitOnTheNameLine()
    {
        // #231: no line of their own under the name; small print beside it, in the header
        Assert.Contains("<span class=\"nm\">${esc(m.Name)}</span>${meta(m)}${badge}<span class=\"tl\">", Page);
        Assert.Contains("return two(\"up \" + up(m.UptimeSeconds), m.Platform ? esc(m.Platform) : \"\");", Page);
        Assert.DoesNotContain("<div class=\"sub\">${statusLine(m)}</div>", Page);
        Assert.DoesNotContain("\"sub\" \"mx\"", Page);
    }

    [Fact]
    public void TheNumbersFillTheTileWithLoadRamAndVram()
    {
        // #231: CPU, RAM, GPU, VRAM and fans across the tile, each a big number, then its percentage beside a bar
        Assert.Contains("${numbers(m)}", Page);
        Assert.Contains("grid-template-areas:\"cpu ram gpu vram fan\"", Page);
        Assert.Contains("metric(\"cpu\", \"CPU\", tempV(m.CpuTemperatureC), live ? m.CpuLoadPercent : null", Page);
        Assert.Contains("metric(\"gpu\", \"GPU\", tempV(m.GpuTemperatureC), live ? m.GpuLoadPercent : null", Page);
        Assert.Contains("metric(\"ram\", \"RAM\", gbV(m.RamUsedGb), live ? share(m.RamUsedGb, m.RamTotalGb) : null", Page);
        Assert.Contains("metric(\"vram\", \"VRAM\", gbV(m.VramUsedGb), live ? share(m.VramUsedGb, m.VramTotalGb) : null", Page);
        Assert.Contains("`<b class=\"${c}\">${p}<small>%</small></b>`", Page); // the load is a bold number, not grey small print
        Assert.DoesNotContain("pctLoad(m.CpuLoadPercent) : \"&nbsp;\"", Page);
    }

    [Fact]
    public void AMissingVramOrGpuShowsADashNeverNaN()
    {
        // #231: VRAM is optional (older agents, no GPU): a dash and no bar, never "NaN" or "undefined"
        Assert.Contains("const gbV = v => v == null || !isFinite(v) ? \"—\" : gbN(v) + \"<small>GB</small>\";", Page);
        Assert.Contains("const share = (used, total) => used != null && total > 0 ? used * 100 / total : null;", Page);
        Assert.Contains("const p = pct == null || !isFinite(pct) ? null :", Page);
        Assert.Contains("${p == null ? \"\" : `<span class=\"bar\">", Page);
        // a machine without a GPU has one wide GPU cell and no VRAM at all
        Assert.Contains("gpuless = live && m.GpuTemperatureC == null && m.GpuLoadPercent == null", Page);
        Assert.Contains("(gpuless ? metric(\"gpu\", \"GPU\", `<span class=\"faint\">—</span>`, null, { note: \"no GPU\" })", Page);
        Assert.Contains(".mx.nogpu { grid-template-areas:\"cpu ram gpu gpu fan\"; }", Page);
    }

    [Fact]
    public void TileLayoutsSuitWideTiles()
    {
        // #231: the numbers run across a tile, so the grid aims for wide tiles; a taller tile stacks RAM and VRAM
        // under CPU, GPU and fans, and a narrow one keeps CPU, GPU and fans
        Assert.Contains("Math.abs(Math.log((w / h) / 2))", Page);
        Assert.Contains("grid-template-areas:\"cpu cpu gpu gpu fan fan\" \"ram ram ram vram vram vram\"", Page);
        Assert.Contains("grid-template-areas:\"cpu gpu fan\"", Page);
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
    [InlineData("$(\"navCooling\").addEventListener(\"click\", () => go(\"cooling\"));")]
    [InlineData("$(\"navLighting\").addEventListener(\"click\", () => go(\"lighting\"));")]
    [InlineData("location.href = \"/screens\" + kioskQ")] // the fleet Screens page (#202)
    [InlineData("const screensLink = name => \"/screens\" + kioskQ + \"#\" + encodeURIComponent(name);")] // a drill-down links to its row there
    [InlineData("go(\"status\")")]
    [InlineData("${on(() => go(\"dash\"))}")] // the back button on every page behind the dashboard
    [InlineData("${on(() => go(\"m\", m.Name))}")] // a tile opens that machine's drill-down
    [InlineData("powerMenu(m.Name)")]
    [InlineData("askPower(m.Name, \"on\")")] // wake-on-LAN for a machine that is off
    [InlineData("updateNow(m.Name)")]
    [InlineData("osUpdate(m.Name)")]
    [InlineData("/api/fleet/machines/${encodeURIComponent(name)}/power")]
    [InlineData("/api/fleet/machines/${encodeURIComponent(name)}/update")]
    [InlineData("/api/fleet/machines/${encodeURIComponent(name)}/os-update")]
    [InlineData("/api/fleet/settings/lighting")]
    [InlineData("href=\"/m/${esc(encodeURIComponent(m.Name))}/${kioskQ}\"")] // the full agent page, one tap further
    public void TheKeyControlsAreThere(string control) => Assert.Contains(control, Page);

    [Fact]
    public void WritesStillAskForTheOperatorToken()
    {
        // #145: every write goes through opWrite, which asks for the token once when the hub says it's needed,
        // in the design guide's dialog (dmSignIn, #278), never the browser's prompt
        Assert.Contains("if (j && j.needToken && await dmSignIn())", Page);
        Assert.DoesNotContain("prompt(", Page);
        Assert.Contains("fetch(\"/api/session\"", Page); // #244: traded for an HttpOnly cookie ...
        Assert.DoesNotContain("sessionStorage.setItem", Page); // ... never kept where script can read it
        OnlyTheThemeIsKeptInLocalStorage(Page);
        Assert.DoesNotMatch(new Regex(@"fetch\((?!""/api/session"")[^)]*method:\s*""(PUT|POST)"""), Page);
    }

    [Fact]
    public void MachineDataIsAlwaysEscaped()
    {
        // #153: the escaper covers both quotes ...
        Assert.Contains("""const esc = s => String(s ?? "").replace(/[&<>"']/g""", Page);
        // ... handlers are functions keyed from the markup, never code text built from machine data (#243) ...
        Assert.Contains("const onEv = (ev, fn) => { const k = (++actSeq).toString(36); ACTS.set(k, fn); return `data-on-${ev}=\"${k}\"`; };", Page);
        // ... and no machine field is ever interpolated raw
        Assert.DoesNotMatch(new Regex(@"\$\{(m|d|x|full|s)\.(Name|Platform|Health|Error|OsSummary|Family|PushError|SyncError|MachineName|Source|Mode|Url|Current|TimeLeft|m)\}"), Page);
        Assert.Contains("<span class=\"nm\">${esc(m.Name)}</span>", Page);
    }

    [Fact]
    public void TheWallDisplayStaysInKioskModeAcrossPages()
    {
        // links out of the kiosk view carry ?kiosk=1; the pages they open come back to /display, by hand or after 2 idle minutes
        Assert.Contains("location.href = \"/screens\" + kioskQ", Page);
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
        var noNonce = (string html) => Regex.Replace(html, "<script nonce=\"[^\"]+\">", "<script>"); // a fresh nonce per response (#243)
        Assert.Equal(noNonce(root), noNonce(display)); // the kiosk look comes from the path, in the page
        Assert.Contains("<title>DeviceMaster</title>", root);
        Assert.DoesNotContain(DeviceMaster.Core.Lighting.ColorPalette.Placeholder, root); // the palette is filled in
    }

    [Theory]
    [InlineData("HubDashboardPage")]
    [InlineData("HubScreensPage")]
    [InlineData("AgentDashboardPage")]
    public void EveryPageHasTheSharedLook(string page)
    {
        // #267: the design guide's colours, light and dark (following the device unless one is picked), and its font
        var html = page switch
        {
            "HubDashboardPage" => HubDashboardPage.Html,
            "HubScreensPage" => HubScreensPage.Html,
            _ => AgentDashboardPage.Html,
        };
        Assert.Contains(WebTheme.Css, html);
        Assert.Contains(WebTheme.Script, html);
        Assert.Contains("@media (prefers-color-scheme: light)", html);
        Assert.Contains("--accent:#79B0FF", html);
        Assert.Contains("--grad:linear-gradient(90deg,#22D3EE,#A855F7)", html);
        Assert.DoesNotContain("#ff7a45", html); // the old orange accent
        Assert.DoesNotContain("text-transform:uppercase", html); // sentence case
        Assert.DoesNotContain("font:13px \"Segoe UI\"", html); // one font, from the theme
    }

    /// <summary>The only thing a page keeps in localStorage is the light or dark choice (#267), never a token (#244).</summary>
    private static void OnlyTheThemeIsKeptInLocalStorage(string html)
    {
        var uses = Regex.Matches(html, @"localStorage\.(getItem|setItem|removeItem)\(([^,)]*)");
        Assert.NotEmpty(uses);
        Assert.Equal(Regex.Matches(html, "localStorage").Count, uses.Count); // no other way in
        Assert.All(uses, m => Assert.Equal("THEME_KEY", m.Groups[2].Value));
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    [Theory]
    [InlineData("HubDashboardPage")]
    [InlineData("HubScreensPage")]
    [InlineData("AgentDashboardPage")]
    public void NoPageHasInlineHandlers(string page)
    {
        // #243: the pages are served with a nonce-only script-src, which blocks inline handlers; one left behind would
        // silently stop working
        var html = page switch
        {
            "HubDashboardPage" => HubDashboardPage.Html,
            "HubScreensPage" => HubScreensPage.Html,
            _ => AgentDashboardPage.Html,
        };
        Assert.DoesNotMatch(new Regex(@"\son[a-z]+\s*=\s*[""'`$]"), html);
        Assert.DoesNotContain("javascript:", html);
        Assert.Single(Regex.Matches(html, "<script>"));
    }

    [Theory]
    [InlineData("HubDashboardPage")]
    [InlineData("HubScreensPage")]
    [InlineData("AgentDashboardPage")]
    public void NoPageKeepsTheTokenWhereScriptCanReadIt(string page)
    {
        // #244: the pasted token goes once to /api/session for an HttpOnly cookie; the page stores nothing
        var html = page switch
        {
            "HubDashboardPage" => HubDashboardPage.Html,
            "HubScreensPage" => HubScreensPage.Html,
            _ => AgentDashboardPage.Html,
        };
        Assert.Contains("fetch(\"/api/session\"", html);
        Assert.DoesNotContain("sessionStorage.setItem", html);
        Assert.DoesNotContain("sessionStorage.getItem", html);
        OnlyTheThemeIsKeptInLocalStorage(html);
        Assert.DoesNotContain("document.cookie", html);
        Assert.Contains("sessionStorage.removeItem(\"dm-op-token\")", html); // clears one an older page left
    }

    [Fact]
    public void HandlersCopyTheirValuesWhenTheMarkupIsBuilt()
    {
        // #243: a click sends what the card showed when it was drawn (as the old JSON-in-the-handler did), and never
        // changes the shared settings object it was drawn from
        Assert.Contains("const set = patch => on(() => sendLight(scope, Object.assign(copy(Ls), patch)));", Page);
        Assert.Contains("${on(() => sendSection(s, null, copy(vs)))}", Page);
        Assert.DoesNotMatch(new Regex(@"Object\.assign\((L|v|Ls|vs),"), Page);
    }
}
