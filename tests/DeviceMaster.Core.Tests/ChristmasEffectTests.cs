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
    public void EveryColourStaysInsideTheFestivePalette()
    {
        // every colour is a blend of two neighbouring bands, maybe brightened toward the warm-white
        // sparkle: each channel stays inside the palette's range, and blue never leads (nothing cold or purple)
        var all = RainbowEffect.ChristmasPalette.Append(RainbowEffect.ChristmasSparkle).ToArray();
        var (minR, maxR) = (all.Min(c => c.R), all.Max(c => c.R));
        var (minG, maxG) = (all.Min(c => c.G), all.Max(c => c.G));
        var (minB, maxB) = (all.Min(c => c.B), all.Max(c => c.B));
        for (var k = 0; k < 240; k++)
        {
            var frame = RainbowEffect.Frame(97, k / 240.0, 100, RgbEffect.Christmas);
            for (var i = 0; i < frame.Length; i += 3)
            {
                var (r, g, b) = (frame[i], frame[i + 1], frame[i + 2]);
                Assert.InRange(r, minR, maxR);
                Assert.InRange(g, minG, maxG);
                Assert.InRange(b, minB, maxB);
                Assert.True(b < Math.Max(r, g), $"bluish {r},{g},{b} at frame {k}, LED {i / 3}");
            }
        }
    }

    [Fact]
    public void TheBandsHoldTheirPaletteColours()
    {
        var p = RainbowEffect.ChristmasPalette;
        Assert.Equal(6, p.Length);
        for (var k = 0; k < p.Length; k++)
        {
            Assert.Equal(p[k], RainbowEffect.ColorAt(RgbEffect.Christmas, (k + 0.3) / p.Length)); // mid-band: the colour itself
        }

        Assert.Contains(((byte)200, (byte)0, (byte)4), p);    // deep red
        Assert.Contains(((byte)0, (byte)160, (byte)24), p);   // green
        Assert.Contains(((byte)255, (byte)120, (byte)0), p);  // gold
        Assert.Contains(((byte)255, (byte)170, (byte)80), p); // warm white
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
        // top bar: Colour (swatches) and Blackout stay buttons; the effects are one <select>
        Assert.Contains("effectSelect(\"chip effsel\", live ? L.RgbEffect : \"\"", page);
        Assert.Contains("<select class=\"${cls}", page);
        Assert.Contains("onclick=\"toggleBlackout()\">Blackout</button>", page);
        Assert.Contains("Colour</button>", page);
        // the old effect chips are gone, here and on the Lighting page
        Assert.DoesNotContain(">Rainbow</button>", page);
        Assert.DoesNotContain(">GTA 6</button>", page);
        Assert.DoesNotContain("RgbEffect:\"Gta6\"", page);
        Assert.DoesNotContain("RgbEffect:\"Rainbow\"", page);
        Assert.Contains("effectSelect(\"effsel\", md === \"off\" || md === \"blackout\" ? \"\" : (L.RgbEffect || \"Static\")", page);
        // never rebuilt under an open list
        Assert.Contains("if (briBusy || fxBusy) return;", page);
        Assert.Contains("if (editing || fxBusy) return;", page);
        // rounded rectangles, not pills (#209)
        Assert.Contains(".seg select.effsel { min-height:44px; border-radius:10px;", page);
    }

    [Fact]
    public void ChoosingAnEffectWhileEachServerKeepsItsOwnStillAsksFirst()
    {
        // #207: the top bar's effect goes through setLights, which asks before taking over each server's lighting
        var page = HubDashboardPage.Html;
        Assert.Contains("if (this.value) setLights({RgbEffect:this.value,RgbOff:false,Blackout:false})", page);
        Assert.Contains("if (fleetManaged()) return sendFleetLights(patch);", page);
        Assert.Contains("This sets every server's lighting to the fleet's", page);
    }

    [Fact]
    public void TheAgentPagePicksTheEffectFromADropdown()
    {
        var page = AgentDashboardPage.Html;
        Assert.Contains("<select class=\"effsel\" id=\"effectSel\" aria-label=\"Effect\"></select>", page);
        Assert.Contains("sel.onchange = () => apply({rgbEffect: +sel.value});", page);
        Assert.Contains("const ENUMS = { RgbEffect:EFFECTS.map(e => e[0]),", page);
        Assert.DoesNotContain("effectChips", page);
        Assert.DoesNotContain("[\"Static\",\"Rainbow\",\"GTA 6\"]", page);
        Assert.Contains(".preview.christmas {", page);
        Assert.Contains("select.effsel { appearance:none; -webkit-appearance:none; border-radius:10px;", page);
    }
}
