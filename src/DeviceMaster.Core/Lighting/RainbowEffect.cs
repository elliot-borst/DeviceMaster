namespace DeviceMaster.Core.Lighting;

/// <summary>How the LEDs are lit: one static colour, or an effect cycling along the chain.</summary>
public enum RgbEffect
{
    Static = 0,
    Rainbow,

    /// <summary>GTA 6: the GTA VI logo's stripes, sunset orange through pinks and purples to blue, flowing along the chain (#109).</summary>
    Gta6,

    /// <summary>Christmas: red, green, blue and orange bulbs flowing along the chain, each twinkling brighter in its own colour (#214, #218).</summary>
    Christmas,
}

/// <summary>
/// Pure effect maths shared by every LED family and both apps: a full hue wheel (Rainbow), the
/// GTA 6 palette (Gta6) or the Christmas palette (Christmas) spread along the LEDs, rotating over time. Streamed families (Corsair hubs)
/// ask for one frame at a time; families that store and loop an animation themselves (Lian Li
/// SL V3) get a whole cycle.
/// </summary>
public static class RainbowEffect
{
    public const int MinSpeed = 1, MaxSpeed = 5, DefaultSpeed = 3;

    /// <summary>Seconds for one full trip round the colour wheel, by speed 1 (slow) … 5 (fast).</summary>
    public static double CycleSeconds(int speed) => Math.Clamp(speed, MinSpeed, MaxSpeed) switch
    {
        1 => 20,
        2 => 12,
        3 => 7,
        4 => 4,
        _ => 2,
    };

    /// <summary>
    /// The seven stripes of the GTA VI logo, bottom to top, in the order they flow: sunset orange →
    /// hot pink → deep pink → magenta → purple → indigo → blue, then back the same way, so the loop
    /// never jumps from blue straight to orange. The logo's own shades are mixed with white, which
    /// LEDs show as washed-out pastels; these keep each stripe's hue at full saturation, the two
    /// pinks spread apart so they stay distinct, and the second channel kept low (LEDs make a mid
    /// value look much brighter than it is, which whitens the colour) so every stripe reads deep (#109).
    /// </summary>
    public static readonly (byte R, byte G, byte B)[] Gta6Palette =
    [
        (255, 40, 0),  // sunset orange (logo #FE914C)
        (255, 0, 70),  // hot pink (logo #FD76A1)
        (255, 0, 120), // deep pink (logo #FE5D93)
        (255, 0, 190), // magenta (logo #DE3FBD)
        (120, 0, 255), // purple (logo #8E44C1)
        (40, 0, 255),  // indigo (logo #5848C2)
        (0, 25, 255),  // blue (logo #355DCE)
    ];

    /// <summary>
    /// The Christmas bands in the order they flow round the loop, like a string of coloured bulbs:
    /// red, green, blue, orange, then back to red (#214, #218). Only these four colours: no white and
    /// no yellow or gold. Each band holds its colour, and between bands the light dips through dark
    /// instead of blending, because a red-to-green blend passes through yellow. Every band peaks at
    /// the same level (<see cref="ChristmasPeak"/>), which leaves room for a twinkle to brighten it.
    /// Orange keeps its green channel low: LEDs make a mid value look much brighter than it is, so a
    /// higher one reads yellow.
    /// </summary>
    public static readonly (byte R, byte G, byte B)[] ChristmasPalette =
    [
        (180, 0, 0),  // red
        (0, 180, 10), // green
        (0, 20, 180), // blue
        (180, 34, 0), // orange
    ];

    /// <summary>The brightest channel of every Christmas band; a twinkle lifts it toward 255.</summary>
    public const byte ChristmasPeak = 180;

    /// <summary>Share of each Christmas band spent crossfading into the next one.</summary>
    private const double ChristmasFade = 0.25;

    /// <summary>Sparkle windows per loop: each LED gets this many chances to sparkle per trip round the loop.</summary>
    public const int SparkleWindows = 3;

    /// <summary>Chance that an LED sparkles in one window: a few LEDs at a time, never the whole chain.</summary>
    public const double SparkleDensity = 0.08;

    /// <summary>How far toward full brightness, in its own colour, an LED goes at the peak of its sparkle.</summary>
    public const double SparkleMix = 0.8;

    /// <summary>
    /// How much of the effect's loop one chain shows at once. Rainbow's wheel is a circle, so a whole
    /// turn fits along the chain. GTA 6 goes orange → blue and back, so a whole loop along the chain
    /// would mirror itself (the 2nd fan matching the 2nd-last, #111): the chain shows half the loop,
    /// orange to blue once, and no two LEDs share a colour.
    /// </summary>
    public static double ChainSpread(RgbEffect effect) => effect == RgbEffect.Gta6 ? 0.5 : 1.0;

    /// <summary>
    /// True for the effects no LED controller has built in (GTA 6, Christmas): every family paints
    /// them frame by frame from here, and they are never saved to a device's flash (#111, #214).
    /// </summary>
    public static bool IsCustom(RgbEffect effect) => effect is RgbEffect.Gta6 or RgbEffect.Christmas;

    /// <summary>A short display name: "Colour", "Rainbow", "GTA 6", "Christmas".</summary>
    public static string DisplayName(RgbEffect effect) => effect switch
    {
        RgbEffect.Static => "Colour",
        RgbEffect.Gta6 => "GTA 6",
        _ => effect.ToString(),
    };

    /// <summary>
    /// Every effect as the web pages' effect dropdowns list it, in enum order (so an index is the
    /// effect's number): [["Static","Colour"],["Rainbow","Rainbow"],["Gta6","GTA 6"],…] (#214).
    /// </summary>
    public static string EffectsJsArray() =>
        "[" + string.Join(",", Enum.GetValues<RgbEffect>().Select(e => $"[\"{e}\",\"{DisplayName(e)}\"]")) + "]";

    /// <summary>Placeholder the web pages carry where the effect list goes; filled by <see cref="ColorPalette.Inject"/>.</summary>
    public const string EffectsPlaceholder = "/*EFFECTS*/[]";

    /// <summary>The colour at <paramref name="position"/> 0–1 round the effect's loop (no sparkles).</summary>
    public static (byte R, byte G, byte B) ColorAt(RgbEffect effect, double position)
    {
        if (effect == RgbEffect.Christmas)
        {
            return ChristmasBandAt(position);
        }

        if (effect != RgbEffect.Gta6)
        {
            return HueToRgb(position);
        }

        // there and back along the palette: 0 → orange, 0.5 → blue, 1 → orange again
        var t = Fraction(position) * 2;
        var along = (t <= 1 ? t : 2 - t) * (Gta6Palette.Length - 1);
        var index = Math.Min((int)Math.Floor(along), Gta6Palette.Length - 2);
        var f = along - index;
        var (a, b) = (Gta6Palette[index], Gta6Palette[index + 1]);
        byte Mix(byte from, byte to) => (byte)Math.Round(from + (to - from) * f);
        return (Mix(a.R, b.R), Mix(a.G, b.G), Mix(a.B, b.B));
    }

    /// <summary>
    /// One frame as interleaved R,G,B bytes. <paramref name="phase"/> 0–1 rotates the wheel;
    /// <paramref name="brightness"/> 0–100 scales it toward black like the static colour.
    /// </summary>
    public static byte[] Frame(int ledCount, double phase, int brightness) => Frame(ledCount, phase, brightness, RgbEffect.Rainbow);

    /// <summary>
    /// One frame of <paramref name="effect"/> (Rainbow, Gta6 or Christmas); see <see cref="Frame(int, double, int)"/>.
    /// Christmas LEDs also sparkle, placed by <paramref name="seed"/> (the same seed and phase give the same frame).
    /// </summary>
    public static byte[] Frame(int ledCount, double phase, int brightness, RgbEffect effect, int seed = 0)
    {
        var rgb = new byte[Math.Max(ledCount, 0) * 3];
        var scale = Math.Clamp(brightness, 0, 100) / 100.0;
        var spread = ChainSpread(effect);
        for (var i = 0; i < ledCount; i++)
        {
            var position = Fraction(phase + spread * i / ledCount);
            var (r, g, b) = effect == RgbEffect.Christmas ? ChristmasAt(position, i, phase, seed) : ColorAt(effect, position);
            rgb[i * 3] = (byte)Math.Round(r * scale);
            rgb[i * 3 + 1] = (byte)Math.Round(g * scale);
            rgb[i * 3 + 2] = (byte)Math.Round(b * scale);
        }

        return rgb;
    }

    /// <summary>
    /// One frame for a chain of fans, <paramref name="ledCounts"/> LEDs each in chain order (#221).
    /// Christmas lights each fan as one bulb (#224): the whole ring is one solid colour, fan k showing
    /// <see cref="ChristmasPalette"/>[(k + step) % 4], so neighbouring fans differ, and at every step
    /// (a quarter of the loop) all fans cut straight to their next colour, no fade and no twinkles.
    /// Every other effect flows along the
    /// whole chain, exactly as <see cref="Frame(int, double, int, RgbEffect, int)"/> paints it.
    /// </summary>
    public static byte[] FanFrame(IReadOnlyList<int> ledCounts, double phase, int brightness, RgbEffect effect, int seed = 0)
    {
        var total = 0;
        foreach (var n in ledCounts)
        {
            total += Math.Max(n, 0);
        }

        if (effect != RgbEffect.Christmas)
        {
            return Frame(total, phase, brightness, effect, seed);
        }

        var rgb = new byte[total * 3];
        var scale = Math.Clamp(brightness, 0, 100) / 100.0;
        var colours = ChristmasPalette.Length;
        var step = Math.Min((int)Math.Floor(Fraction(phase) * colours), colours - 1);
        var led = 0;
        var fan = 0;
        foreach (var n in ledCounts)
        {
            var (r, g, b) = ChristmasPalette[(fan + step) % colours];
            var (sr, sg, sb) = ((byte)Math.Round(r * scale), (byte)Math.Round(g * scale), (byte)Math.Round(b * scale));
            for (var j = 0; j < n; j++, led++)
            {
                rgb[led * 3] = sr;
                rgb[led * 3 + 1] = sg;
                rgb[led * 3 + 2] = sb;
            }

            if (n > 0)
            {
                fan++;
            }
        }

        return rgb;
    }

    /// <summary>A whole loop of <paramref name="frames"/> frames, back to back (for devices that play it themselves).</summary>
    public static byte[] Cycle(int ledCount, int frames, int brightness, RgbEffect effect = RgbEffect.Rainbow, int seed = 0)
    {
        var all = new byte[ledCount * 3 * frames];
        for (var f = 0; f < frames; f++)
        {
            Frame(ledCount, (double)f / frames, brightness, effect, seed).CopyTo(all, f * ledCount * 3);
        }

        return all;
    }

    /// <summary>Phase 0–1 for the current moment, so every hub and app shows the same point in the cycle.</summary>
    public static double PhaseAt(long milliseconds, int speed) =>
        Fraction(milliseconds / 1000.0 / CycleSeconds(speed));

    /// <summary>
    /// The colour a single-LED device shows right now (VKB head, Aura zones), brightness applied. It
    /// walks the effect's colours without sparkles: a sparkle there would flash the whole device.
    /// </summary>
    public static (byte R, byte G, byte B) Now(RgbEffect effect, int speed, int brightness)
    {
        var (r, g, b) = ColorAt(effect, PhaseAt(Environment.TickCount64, speed));
        var scale = Math.Clamp(brightness, 0, 100) / 100.0;
        return ((byte)Math.Round(r * scale), (byte)Math.Round(g * scale), (byte)Math.Round(b * scale));
    }

    /// <summary>
    /// The Christmas colour of LED <paramref name="led"/> at <paramref name="position"/> round the loop,
    /// with its sparkle at <paramref name="phase"/> mixed in (see <see cref="Sparkle"/>). Pure: the
    /// same arguments always give the same colour.
    /// </summary>
    public static (byte R, byte G, byte B) ChristmasAt(double position, int led, double phase, int seed = 0)
    {
        var band = ChristmasBandAt(position);
        var s = Sparkle(led, phase, seed);
        if (s <= 0)
        {
            return band;
        }

        // brighten in its own colour (never toward white): at a full sparkle the band's peak reaches
        // 255; a band dimmed in a dip between colours brightens in proportion and stays dim
        var boost = 1 + (255.0 / ChristmasPeak - 1) * (s / SparkleMix);
        byte Lift(byte v) => (byte)Math.Min(255, Math.Round(v * boost));
        return (Lift(band.R), Lift(band.G), Lift(band.B));
    }

    /// <summary>
    /// How much LED <paramref name="led"/> sparkles (0 none … <see cref="SparkleMix"/>) at <paramref name="phase"/>.
    /// Each LED has <see cref="SparkleWindows"/> windows per loop, offset by a hash of its index so
    /// the sparkles never peak together; in each window it sparkles with chance
    /// <see cref="SparkleDensity"/>, swelling and fading on a smooth sin⁴ curve (no strobing). The
    /// windows repeat every loop, so a stored cycle (Lian Li) loops seamlessly.
    /// </summary>
    public static double Sparkle(int led, double phase, int seed = 0)
    {
        var local = Fraction(phase) * SparkleWindows + Unit(Hash(led, -1, seed));
        var window = (int)Math.Floor(local) % SparkleWindows;
        if (Unit(Hash(led, window, seed)) >= SparkleDensity)
        {
            return 0;
        }

        var swell = Math.Sin(Math.PI * Fraction(local));
        return SparkleMix * swell * swell * swell * swell;
    }

    private static (byte R, byte G, byte B) ChristmasBandAt(double position)
    {
        var n = ChristmasPalette.Length;
        var along = Fraction(position) * n;
        var index = Math.Min((int)Math.Floor(along), n - 1);
        var f = along - index;
        var a = ChristmasPalette[index];
        if (f <= 1 - ChristmasFade)
        {
            return a; // the band holds its colour
        }

        var b = ChristmasPalette[(index + 1) % n];
        var t = (f - (1 - ChristmasFade)) / ChristmasFade;
        // dip through dark instead of blending, so two colours never mix (red + green would read
        // yellow): the band fades out over the first half, the next fades in over the second
        var (c, level) = t < 0.5 ? (a, 1 - 2 * t) : (b, 2 * t - 1);
        level = level * level * (3 - 2 * level); // smoothstep: eases in and out
        byte Dim(byte v) => (byte)Math.Round(v * level);
        return (Dim(c.R), Dim(c.G), Dim(c.B));
    }

    /// <summary>
    /// A sparkle seed for one device, from something that names it (a hub serial, a MAC, a device path
    /// with the machine name): every device sparkles in its own places instead of all of them in step,
    /// on this machine and across the fleet. FNV-1a, so it is the same on every run and every machine.
    /// </summary>
    public static int SeedOf(string id)
    {
        unchecked
        {
            var h = 2166136261u;
            foreach (var c in id)
            {
                h = (h ^ c) * 16777619u;
            }

            return (int)h;
        }
    }

    /// <summary>A well-mixed 32-bit hash of an LED, a window and a seed (pure integer maths, the same on every machine).</summary>
    private static uint Hash(int led, int window, int seed)
    {
        unchecked
        {
            var h = (uint)seed * 0x9E3779B9u ^ (uint)led * 0x85EBCA6Bu ^ (uint)window * 0xC2B2AE35u;
            h ^= h >> 16;
            h *= 0x7FEB352Du;
            h ^= h >> 15;
            h *= 0x846CA68Bu;
            h ^= h >> 16;
            return h;
        }
    }

    private static double Unit(uint h) => h / 4294967296.0;

    /// <summary>Fully saturated, full-value hue (0–1) to 8-bit RGB.</summary>
    public static (byte R, byte G, byte B) HueToRgb(double hue)
    {
        var h = Fraction(hue) * 6;
        var sector = (int)Math.Floor(h);
        var t = h - sector;
        byte Up() => (byte)Math.Round(255 * t);
        byte Down() => (byte)Math.Round(255 * (1 - t));
        return sector switch
        {
            0 => (255, Up(), 0),
            1 => (Down(), 255, 0),
            2 => (0, 255, Up()),
            3 => (0, Down(), 255),
            4 => (Up(), 0, 255),
            _ => (255, 0, Down()),
        };
    }

    private static double Fraction(double x) => x - Math.Floor(x);
}
