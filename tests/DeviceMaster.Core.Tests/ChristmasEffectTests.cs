using System.Text.Json;
using DeviceMaster.App.Headless;
using DeviceMaster.Control;
using DeviceMaster.Core.Lighting;
using DeviceMaster.Hub;

namespace DeviceMaster.Core.Tests;

/// <summary>The Christmas lighting effect and the effect dropdowns (#214).</summary>
public class ChristmasEffectTests
{
    // ---- the colour generator ----

    [Fact]
    public void TheSameTimeAndSeedGiveTheSameFrame()
    {
        foreach (var phase in new[] { 0.0, 0.123, 0.5, 0.999 })
        {
            Assert.Equal(RainbowEffect.Frame(120, phase, 80, RgbEffect.Christmas, seed: 7),
                RainbowEffect.Frame(120, phase, 80, RgbEffect.Christmas, seed: 7));
        }
    }

    [Fact]
    public void TheSeedMovesTheSparkles()
    {
        var differs = Enumerable.Range(0, 60).Any(k =>
            !RainbowEffect.Frame(120, k / 60.0, 100, RgbEffect.Christmas, seed: 1)
                .SequenceEqual(RainbowEffect.Frame(120, k / 60.0, 100, RgbEffect.Christmas, seed: 2)));
        Assert.True(differs);
    }

    [Fact]
    public void EveryLedShowsRedGreenBlueOrOrangeNeverWhiteOrYellow()
    {
        // each LED is one palette colour, dimmed in a dip or brightened by a twinkle, never a blend of
        // two: so no white, no yellow or gold, and no mixed hues anywhere in the loop (#218)
        var hues = RainbowEffect.ChristmasPalette;
        for (var k = 0; k < 240; k++)
        {
            var frame = RainbowEffect.Frame(97, k / 240.0, 100, RgbEffect.Christmas);
            for (var i = 0; i < frame.Length; i += 3)
            {
                var (r, g, b) = (frame[i], frame[i + 1], frame[i + 2]);
                var max = Math.Max(r, Math.Max(g, b));
                if (max < 8)
                {
                    continue; // dark, in a dip between two bulbs
                }

                Assert.True(hues.Any(h => SameHue(h, (r, g, b))), $"{r},{g},{b} is not red, green, blue or orange (frame {k}, LED {i / 3})");
                Assert.True(Math.Min(r, Math.Min(g, b)) <= max / 8, $"whitish {r},{g},{b} at frame {k}, LED {i / 3}");
                Assert.False(r > 40 && g > r / 3, $"yellowish {r},{g},{b} at frame {k}, LED {i / 3}");
            }
        }

        // a colour is a scaled palette colour: each channel within rounding of the hue's ratio
        static bool SameHue((byte R, byte G, byte B) h, (byte R, byte G, byte B) c)
        {
            var k = (double)Math.Max(c.R, Math.Max(c.G, c.B)) / RainbowEffect.ChristmasPeak;
            return Math.Abs(h.R * k - c.R) <= 2 && Math.Abs(h.G * k - c.G) <= 2 && Math.Abs(h.B * k - c.B) <= 2;
        }
    }

    [Fact]
    public void TheBandsHoldTheirPaletteColours()
    {
        var p = RainbowEffect.ChristmasPalette;
        Assert.Equal(4, p.Length);
        for (var k = 0; k < p.Length; k++)
        {
            Assert.Equal(p[k], RainbowEffect.ColorAt(RgbEffect.Christmas, (k + 0.3) / p.Length)); // mid-band: the colour itself
            Assert.Equal(RainbowEffect.ChristmasPeak, Math.Max(p[k].R, Math.Max(p[k].G, p[k].B)));
        }

        Assert.Equal(((byte)180, (byte)0, (byte)0), p[0]);   // red
        Assert.Equal(((byte)0, (byte)180, (byte)10), p[1]);  // green
        Assert.Equal(((byte)0, (byte)20, (byte)180), p[2]);  // blue
        Assert.Equal(((byte)180, (byte)34, (byte)0), p[3]);  // orange
    }

    [Fact]
    public void ATwinkleBrightensTheBulbInItsOwnColour()
    {
        // find a moment an LED sparkles fully over the red band: it shows a brighter red, not white
        for (var led = 0; led < 200; led++)
        {
            for (var k = 0; k < 600; k++)
            {
                var phase = k / 600.0;
                if (RainbowEffect.Sparkle(led, phase) < RainbowEffect.SparkleMix * 0.99)
                {
                    continue;
                }

                var c = RainbowEffect.ChristmasAt(0.1, led, phase); // 0.1: inside the red band
                Assert.InRange(c.R, (byte)250, (byte)255); // from 180 up to (nearly) full
                Assert.Equal(0, c.G);
                Assert.Equal(0, c.B);
                return;
            }
        }

        Assert.Fail("no LED reached a full sparkle");
    }

    [Fact]
    public void SparklesAreFewAndNeverStrobe()
    {
        const int leds = 120, frames = 240; // a smooth stream: 240 frames per trip round the loop
        var anySparkle = false;
        for (var k = 0; k < frames; k++)
        {
            var lit = Enumerable.Range(0, leds).Count(i => RainbowEffect.Sparkle(i, k / (double)frames) > 0.05);
            anySparkle |= lit > 0;
            Assert.True(lit <= leds / 5, $"{lit} of {leds} LEDs sparkling at once (frame {k})");
        }

        Assert.True(anySparkle);

        // each LED swells and fades: from one frame to the next its sparkle moves only a little
        for (var i = 0; i < leds; i++)
        {
            for (var k = 0; k < frames; k++)
            {
                var step = Math.Abs(RainbowEffect.Sparkle(i, (k + 1) / (double)frames) - RainbowEffect.Sparkle(i, k / (double)frames));
                Assert.True(step < 0.25, $"LED {i} jumps {step:0.00} at frame {k}");
            }
        }
    }

    [Fact]
    public void TheLoopIsSeamlessForDevicesThatPlayItThemselves()
    {
        // Lian Li SL V3 stores a cycle and loops it: the end must flow straight into the start
        const int leds = 24, frames = 60;
        var cycle = RainbowEffect.Cycle(leds, frames, 100, RgbEffect.Christmas);
        Assert.Equal(RainbowEffect.Frame(leds, 0, 100, RgbEffect.Christmas), cycle[..(leds * 3)]);
        Assert.Equal(RainbowEffect.Frame(leds, 0, 100, RgbEffect.Christmas), RainbowEffect.Frame(leds, 1, 100, RgbEffect.Christmas));
        for (var i = 0; i < leds; i++)
        {
            Assert.Equal(RainbowEffect.Sparkle(i, 0), RainbowEffect.Sparkle(i, 1 - 1e-9), 3);
        }
    }

    [Fact]
    public void BrightnessScalesItLikeEveryOtherEffect()
    {
        Assert.All(RainbowEffect.Frame(30, 0.4, 0, RgbEffect.Christmas), v => Assert.Equal(0, v));
        var full = RainbowEffect.Frame(30, 0.4, 100, RgbEffect.Christmas);
        var half = RainbowEffect.Frame(30, 0.4, 50, RgbEffect.Christmas);
        for (var i = 0; i < full.Length; i++)
        {
            Assert.InRange(half[i], full[i] / 2 - 1, full[i] / 2 + 1);
        }
    }

    [Fact]
    public void ItIsACustomEffectPaintedFrameByFrameNeverSavedToFlash()
    {
        Assert.True(RainbowEffect.IsCustom(RgbEffect.Christmas));
        Assert.True(RainbowEffect.IsCustom(RgbEffect.Gta6));
        Assert.False(RainbowEffect.IsCustom(RgbEffect.Rainbow)); // the chips' own rainbow
        Assert.False(RainbowEffect.IsCustom(RgbEffect.Static));

        var s = new ControlSettings { RgbEnabled = true, RgbEffect = RgbEffect.Christmas };
        Assert.True(s.CustomEffectActive);
        Assert.True(s.AnimatedActive);
        Assert.False(s.RainbowActive);
        s.RgbOff = true;
        Assert.False(s.CustomEffectActive);
        Assert.False(s.AnimatedActive);
    }

    [Fact]
    public void EachDeviceSparklesInItsOwnPlaces()
    {
        // a seed from the device's name: the same on every run and machine, different per device
        Assert.Equal(RainbowEffect.SeedOf("hub-0123456789"), RainbowEffect.SeedOf("hub-0123456789"));
        Assert.Equal(unchecked((int)2166136261u), RainbowEffect.SeedOf("")); // FNV-1a, not the per-process string hash
        var seeds = new[] { "hub-A", "hub-B", "MACHINE1/ram/smbus/71", "MACHINE2/ram/smbus/71", "a1b2c3d4e5f6" }.Select(RainbowEffect.SeedOf).ToList();
        Assert.Equal(seeds.Count, seeds.Distinct().Count());

        var a = RainbowEffect.Frame(120, 0.3, 100, RgbEffect.Christmas, RainbowEffect.SeedOf("hub-A"));
        var b = RainbowEffect.Frame(120, 0.3, 100, RgbEffect.Christmas, RainbowEffect.SeedOf("hub-B"));
        Assert.NotEqual(a, b);
        // the seed only moves sparkles: Rainbow and GTA 6 don't change with it
        Assert.Equal(RainbowEffect.Frame(40, 0.3, 100, RgbEffect.Gta6), RainbowEffect.Frame(40, 0.3, 100, RgbEffect.Gta6, 12345));
        Assert.Equal(RainbowEffect.Cycle(24, 6, 100, RgbEffect.Christmas, 9)[..72], RainbowEffect.Frame(24, 0, 100, RgbEffect.Christmas, 9));
    }

    [Theory]
    [InlineData(RgbEffect.Christmas, false)]
    [InlineData(RgbEffect.Gta6, false)]
    [InlineData(RgbEffect.Rainbow, true)] // the chips' own rainbow mode, saved like a colour
    [InlineData(RgbEffect.Static, true)]
    public void AChipsFlashNeverGetsACustomEffectsFrame(RgbEffect effect, bool saves)
    {
        // ENE RAM/GPU on Linux and Windows: a settled colour is saved once; a moving frame never is (#111, #214)
        var s = new ControlSettings { RgbEnabled = true, RgbEffect = effect };
        Assert.Equal(saves, s.MaySaveRgbToFlash(applied: "k", persisted: null, key: "k"));
        Assert.False(s.MaySaveRgbToFlash(applied: null, persisted: null, key: "k")); // not applied yet
        Assert.False(s.MaySaveRgbToFlash(applied: "k", persisted: "k", key: "k")); // already saved
    }

    [Fact]
    public void EveryEffectHasAName()
    {
        Assert.Equal(["Colour", "Rainbow", "GTA 6", "Christmas"], Enum.GetValues<RgbEffect>().Select(RainbowEffect.DisplayName));
        Assert.Equal("""[["Static","Colour"],["Rainbow","Rainbow"],["Gta6","GTA 6"],["Christmas","Christmas"]]""", RainbowEffect.EffectsJsArray());
        // the pages index the list by the effect's number
        Assert.Equal(Enumerable.Range(0, Enum.GetValues<RgbEffect>().Length), Enum.GetValues<RgbEffect>().Select(e => (int)e));
    }

    // ---- JSON: round trip, and leniency toward effects this build doesn't know ----

    [Fact]
    public void ChristmasRoundTripsByName()
    {
        var json = JsonSerializer.Serialize(new FleetProfile { RgbEffect = RgbEffect.Christmas }, AgentApi.Json);
        Assert.Contains("\"RgbEffect\":\"Christmas\"", json);
        Assert.Equal(RgbEffect.Christmas, JsonSerializer.Deserialize<FleetProfile>(json, AgentApi.Json)!.RgbEffect);

        var cfg = new HeadlessConfig();
        cfg.Control.RgbEffect = RgbEffect.Christmas;
        var saved = JsonSerializer.Serialize(cfg.Control, AgentApi.Json);
        Assert.Equal(RgbEffect.Christmas, JsonSerializer.Deserialize<ControlSettings>(saved, AgentApi.Json)!.RgbEffect);

        var over = JsonSerializer.Deserialize<FleetOverride>("""{"RgbEffect":"christmas"}""", AgentApi.Json)!;
        Assert.Equal(RgbEffect.Christmas, over.RgbEffect);
        Assert.Equal(RgbEffect.Christmas, JsonSerializer.Deserialize<FleetProfile>("""{"RgbEffect":3}""")!.RgbEffect);
    }

    [Theory]
    [InlineData("\"Snowfall\"")] // an effect from a newer build
    [InlineData("99")]
    [InlineData("\"3\"")]       // a number in a string is not a name
    public void AnEffectThisBuildDoesNotKnowReadsAsStaticInsteadOfFailingTheDocument(string value)
    {
        var profile = JsonSerializer.Deserialize<FleetProfile>($$"""{"RgbEffect":{{value}},"RgbR":10}""", AgentApi.Json)!;
        Assert.Equal(RgbEffect.Static, profile.RgbEffect);
        Assert.Equal(10, profile.RgbR); // the rest of the document still loads

        var over = JsonSerializer.Deserialize<FleetOverride>($$"""{"RgbEffect":{{value}}}""", AgentApi.Json)!;
        Assert.Equal(RgbEffect.Static, over.RgbEffect);
        Assert.Equal(RgbEffect.Static, JsonSerializer.Deserialize<ControlSettings>($$"""{"RgbEffect":{{value}}}""", AgentApi.Json)!.RgbEffect);
    }

    [Fact]
    public void AnOverrideWithoutAnEffectStaysUnset()
    {
        Assert.Null(JsonSerializer.Deserialize<FleetOverride>("""{"RgbEffect":null}""", AgentApi.Json)!.RgbEffect);
        Assert.Null(JsonSerializer.Deserialize<FleetOverride>("""{}""", AgentApi.Json)!.RgbEffect);
    }

    // ---- a mixed fleet: what an older machine runs instead ----

    [Theory]
    [InlineData(RgbEffect.Christmas, "164.0.0", RgbEffect.Rainbow)]
    [InlineData(RgbEffect.Christmas, "165.0.0+abc", RgbEffect.Rainbow)]
    [InlineData(RgbEffect.Christmas, null, RgbEffect.Rainbow)]
    [InlineData(RgbEffect.Christmas, "unknown", RgbEffect.Rainbow)]
    [InlineData(RgbEffect.Christmas, "166.0.0", RgbEffect.Christmas)]
    [InlineData(RgbEffect.Christmas, "170.0.0+def", RgbEffect.Christmas)]
    [InlineData(RgbEffect.Gta6, null, RgbEffect.Gta6)]     // known everywhere the fleet runs
    [InlineData(RgbEffect.Static, "1.0.0", RgbEffect.Static)]
    public void AnOlderMachineGetsAnEffectItKnows(RgbEffect effect, string? version, RgbEffect expected) =>
        Assert.Equal(expected, RgbEffectSupport.For(effect, version));

    [Fact]
    public void TheFallbackChangesOnlyTheEffect()
    {
        var fleet = new FleetProfile { RgbEffect = RgbEffect.Christmas, RgbSpeed = 2, RgbBrightness = 60, RgbR = 1 };
        Assert.Equal(fleet with { RgbEffect = RgbEffect.Rainbow }, RgbEffectSupport.ForVersion(fleet, "165.0.0"));
        Assert.Same(fleet, RgbEffectSupport.ForVersion(fleet, "166.0.0"));
        // every fallback is an effect the fleet's oldest supported agents already know
        Assert.All(RgbEffectSupport.Table.Values, v => Assert.False(RgbEffectSupport.Table.ContainsKey(v.Fallback)));
    }

    [Theory]
    [InlineData("165.0.0+e92828bc", 165)]
    [InlineData("7", 7)]
    [InlineData("unknown", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void TheReleaseNumberIsReadFromTheReportedVersion(string? version, int? major) =>
        Assert.Equal(major, RgbEffectSupport.Major(version));

    // ---- the agent API ----

    [Theory]
    [InlineData("""{"rgbEffect":3}""")]
    [InlineData("""{"rgbEffect":"Christmas"}""")]
    [InlineData("""{"rgbEffect":"christmas"}""")]
    public void TheAgentApiTakesChristmasByNumberOrName(string patch)
    {
        var cfg = new HeadlessConfig();
        cfg.Control.RgbOff = true;
        var applied = ConfigPatcher.ApplyPatch(cfg.Control, patch, out var invalid);
        Assert.False(invalid);
        Assert.Equal(["rgbEffect=3"], applied);
        Assert.Equal(RgbEffect.Christmas, cfg.Control.RgbEffect);
        Assert.False(cfg.Control.RgbOff); // an effect clears lights-out
        Assert.True(cfg.Control.CustomEffectActive);
    }

    [Theory]
    [InlineData("""{"rgbEffect":"Snowfall"}""")]
    [InlineData("""{"rgbEffect":4}""")]
    [InlineData("""{"rgbEffect":"3"}""")]
    public void TheAgentApiIgnoresAnUnknownEffect(string patch)
    {
        var cfg = new HeadlessConfig();
        Assert.Empty(ConfigPatcher.ApplyPatch(cfg.Control, patch, out _));
        Assert.Equal(RgbEffect.Static, cfg.Control.RgbEffect);
    }

    // ---- the effect dropdowns on the web pages ----

    [Theory]
    [MemberData(nameof(Pages))]
    public void EveryPageGetsTheEffectListFromCore(string page)
    {
        Assert.Contains(RainbowEffect.EffectsPlaceholder, page); // filled when served, never hard-coded
        var served = ColorPalette.Inject(page);
        Assert.DoesNotContain(RainbowEffect.EffectsPlaceholder, served);
        Assert.Contains("[\"Christmas\",\"Christmas\"]", served);
    }

    public static TheoryData<string> Pages => new() { HubDashboardPage.Html, AgentDashboardPage.Html };

    [Fact]
    public void TheFleetDashboardPicksTheEffectFromADropdown()
    {
        var page = HubDashboardPage.Html;
        // top bar: the effects (and Blackout, #227) are one <select>; the colour chip opens the swatches
        Assert.Contains("effectSelect(\"chip effsel\", blackout ? BLACKOUT : live ? L.RgbEffect : \"\"", page);
        Assert.Contains("<select class=\"${cls}", page);
        Assert.Contains("class=\"chip colourbtn\" title=\"Colour\"", page);
        // the old effect chips are gone, here and on the Lighting page
        Assert.DoesNotContain(">Rainbow</button>", page);
        Assert.DoesNotContain(">GTA 6</button>", page);
        Assert.DoesNotContain("RgbEffect:\"Gta6\"", page);
        Assert.DoesNotContain("RgbEffect:\"Rainbow\"", page);
        Assert.Contains("effectSelect(\"effsel\", md === \"off\" || md === \"blackout\" ? \"\" : (L.RgbEffect || \"Static\")", page);
        // never rebuilt under an open list, and an open list never holds things up for long (Escape,
        // a tap elsewhere or a few idle seconds end it); only this page's own list holds a page redraw
        Assert.Contains("if (briBusy || fxOpen()) return;", page);
        Assert.Contains("function fxOpen(){ return !!fxSel && Date.now() - fxAt < FX_IDLE_MS; }", page);
        Assert.Contains("document.addEventListener(\"keyup\", e => { if (e.key === \"Escape\") { fxEnd();", page);
        Assert.Contains("document.addEventListener(\"pointerdown\", e => { if (fxSel && e.target !== fxSel) fxEnd(); }, true);", page);
        Assert.Contains("if (fxOpen() && $(\"page\").contains(fxSel)) return;", page);
        Assert.DoesNotContain("fxBusy", page);
        // arrow keys on the closed list don't apply every effect they pass
        Assert.Contains("if (now || fxPointer) go(); else { fxAt = Date.now(); fxTimer = setTimeout(go, FX_KEY_MS); }", page);
        Assert.Contains("FX_KEY_MS = 600", page);
        // rounded rectangles, not pills (#209)
        Assert.Contains(".seg select.effsel { min-height:44px; border-radius:10px;", page);
    }

    [Fact]
    public void ChoosingAnEffectWhileEachServerKeepsItsOwnStillAsksFirst()
    {
        // #207: the top bar's effect goes through setLights, which asks before taking over each server's lighting
        var page = HubDashboardPage.Html;
        Assert.Contains("effectSelect(\"chip effsel\", blackout ? BLACKOUT : live ? L.RgbEffect : \"\", v => pickTopEffect(v), [[BLACKOUT, \"Blackout\"]])", page);
        Assert.Contains("  setLights({RgbEffect:v,RgbOff:false,Blackout:false});", page);
        Assert.Contains("if (fleetManaged()) return sendFleetLights(patch);", page);
        Assert.Contains("This sets every server's lighting to the fleet's", page);
    }

    [Fact]
    public void TheAgentPagePicksTheEffectFromADropdown()
    {
        var page = AgentDashboardPage.Html;
        Assert.Contains("<select class=\"effsel\" id=\"effectSel\" aria-label=\"Effect\"></select>", page);
        Assert.Contains("const go = () => { clearTimeout(timer); pointer = false; apply({rgbEffect: +sel.value}); };", page);
        Assert.Contains("sel.onchange = () => { clearTimeout(timer); if (pointer) go(); else timer = setTimeout(go, 600); };", page);
        Assert.Contains("const ENUMS = { RgbEffect:EFFECTS.map(e => e[0]),", page);
        Assert.DoesNotContain("effectChips", page);
        Assert.DoesNotContain("[\"Static\",\"Rainbow\",\"GTA 6\"]", page);
        Assert.Contains(".preview.christmas {", page);
        Assert.Contains("select.effsel { appearance:none; -webkit-appearance:none; border-radius:10px;", page);
    }

    [Fact]
    public void ChristmasLightsEachCorsairFanOneColourAndCutsToTheNext()
    {
        // five 8-LED fans: each fan one solid palette colour, neighbours different, and every
        // quarter of the loop all fans cut straight to their next colour (#224)
        int[] fans = [8, 8, 8, 8, 8];
        var p = RainbowEffect.ChristmasPalette;
        for (var k = 0; k < 80; k++)
        {
            var phase = k / 80.0;
            var step = (int)(phase * 4);
            var frame = RainbowEffect.FanFrame(fans, phase, 100, RgbEffect.Christmas, seed: 9);
            Assert.Equal(40 * 3, frame.Length);
            for (var fan = 0; fan < fans.Length; fan++)
            {
                var want = p[(fan + step) % 4];
                for (var j = 0; j < 8; j++)
                {
                    var led = fan * 8 + j;
                    Assert.Equal(want, (frame[led * 3], frame[led * 3 + 1], frame[led * 3 + 2]));
                }
            }
        }

        // a hard cut: just before and just after a step every fan changes colour, nothing in between
        var before = RainbowEffect.FanFrame([8], 0.2499, 100, RgbEffect.Christmas);
        var after = RainbowEffect.FanFrame([8], 0.2501, 100, RgbEffect.Christmas);
        Assert.Equal(p[0], (before[0], before[1], before[2]));
        Assert.Equal(p[1], (after[0], after[1], after[2]));

        // brightness scales it, and a fan with no LEDs takes no colour slot
        var half = RainbowEffect.FanFrame([4], 0.1, 50, RgbEffect.Christmas);
        Assert.Equal((byte)90, half[0]);
        var skip = RainbowEffect.FanFrame([2, 0, 2], 0.1, 100, RgbEffect.Christmas);
        Assert.Equal(p[1], (skip[6], skip[7], skip[8]));
    }

    [Fact]
    public void OtherEffectsStillFlowAlongTheWholeChain()
    {
        int[] fans = [8, 34, 18];
        foreach (var effect in new[] { RgbEffect.Rainbow, RgbEffect.Gta6 })
        {
            Assert.Equal(RainbowEffect.Frame(60, 0.3, 80, effect, 5), RainbowEffect.FanFrame(fans, 0.3, 80, effect, 5));
        }

        Assert.Empty(RainbowEffect.FanFrame([], 0.3, 80, RgbEffect.Christmas));
    }
}
