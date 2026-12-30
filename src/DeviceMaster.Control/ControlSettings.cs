using System.Text.Json;
using System.Text.Json.Serialization;
using DeviceMaster.Core.Curves;
using DeviceMaster.Core.Lighting;

namespace DeviceMaster.Control;

/// <summary>
/// Whether DeviceMaster drives the fans. The numbers are stable on the wire: 1 was the removed
/// Fixed ("Manual") mode (#116) — a constant speed is a flat curve — and loads as
/// <see cref="Curve"/> with a flat curve at its old duty (see <see cref="ControlModeJsonConverter"/>).
/// </summary>
[JsonConverter(typeof(ControlModeJsonConverter))]
public enum ControlMode
{
    /// <summary>DeviceMaster leaves the hardware alone (hub/firmware curves rule).</summary>
    Off = 0,

    /// <summary>The fans follow the curve (both points at one duty = a constant speed).</summary>
    Curve = 2,
}

/// <summary>
/// The temperature a fan curve follows. The numbers are stable on the wire (web patches, older
/// configs): 0 was the removed coolant source, which loads as <see cref="Hottest"/> (see
/// <see cref="CurveSourceJsonConverter"/>).
/// </summary>
[JsonConverter(typeof(CurveSourceJsonConverter))]
public enum CurveSource
{
    Cpu = 1,
    Gpu = 2,

    /// <summary>
    /// The hotter of CPU and GPU (smoothed) — the fleet-wide default (#33): fans ramp when either
    /// works hard. A machine with a GPU whose reading fails goes to failsafe, never CPU-only.
    /// </summary>
    Hottest = 3,
}

public enum LcdMode
{
    /// <summary>DeviceMaster never touches the screens — they show whatever they show.</summary>
    Unmanaged = 0,
    Off,
    Black,
    White,
    Metrics,
}

/// <summary>
/// A screen metric. The numbers are stable on the wire; the removed coolant and pump metrics
/// (0, 7, 12) load as <see cref="CpuTemp"/> (see <see cref="LcdMetricJsonConverter"/>).
/// </summary>
[JsonConverter(typeof(LcdMetricJsonConverter))]
public enum LcdMetric
{
    CpuTemp = 1,
    GpuTemp = 2,
    CpuLoad = 3,
    GpuLoad = 4,
    Clock = 5,
    RamLoad = 6,
    FanDuty = 8,
    Date = 9,
    VramLoad = 10,
    FanRpm = 11,
    GpuPower = 13,
    CpuPower = 14,
    GpuClock = 15,
    VramTemp = 16,
}

/// <summary>User-facing control configuration, persisted as JSON under %LOCALAPPDATA%\DeviceMaster.</summary>
/// <remarks>
/// Settings written before pump/coolant support was removed load safely: unknown properties
/// (PumpDutyPercent, the pump/fan LCD fields) are ignored, and a "Coolant" curve source becomes
/// <see cref="CurveSource.Hottest"/> with the Hottest curve — a coolant curve (25–38 °C) would
/// pin CPU-driven fans at 100% (see <see cref="OnDeserialized"/>). Settings saved in the removed
/// Fixed mode (#116: "Mode": "Manual" with ManualDutyPercent) load as Curve with a flat curve at
/// that duty on the same source, so the fans keep their speed.
/// </remarks>
public sealed class ControlSettings : IJsonOnDeserialized
{
    [JsonIgnore]
    public ControlMode Mode { get; set; } = ControlMode.Off;

    /// <summary>The JSON form of <see cref="Mode"/>: spots the removed Fixed mode so its duty becomes a flat curve.</summary>
    [JsonInclude]
    [JsonPropertyName(nameof(Mode))]
    private JsonElement ModeJson
    {
        get => JsonSerializer.SerializeToElement(Mode.ToString());
        set => Mode = ControlModeJsonConverter.Read(value, out _legacyFixed);
    }

    private bool _legacyFixed;

    /// <summary>The removed Fixed mode's duty, read from older settings only (never written).</summary>
    [JsonInclude]
    [JsonPropertyName("ManualDutyPercent")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    private int? LegacyFixedDuty
    {
        get => null;
        set => _legacyFixedDuty = value;
    }

    private int? _legacyFixedDuty;

    [JsonIgnore]
    public CurveSource Source { get; set; } = CurveSource.Hottest;

    /// <summary>The JSON form of <see cref="Source"/>: spots a legacy "Coolant" (or 0) so its curve is replaced too.</summary>
    [JsonInclude]
    [JsonPropertyName(nameof(Source))]
    private JsonElement SourceJson
    {
        get => JsonSerializer.SerializeToElement(Source.ToString());
        set
        {
            _legacySource = !CurveSourceJsonConverter.TryParse(value, out var source);
            Source = source;
        }
    }

    private bool _legacySource;

    /// <summary>The active curve — always repaired to the shared two-point rules, including when a
    /// settings file written by an older build (4–5 points) is loaded.</summary>
    public List<CurvePoint> CurvePoints
    {
        get => _curvePoints;
        set => _curvePoints = CurveRules.Normalize(value) ?? CurveRules.Default.ToList();
    }

    private List<CurvePoint> _curvePoints = CurveRules.Default.ToList();

    /// <summary>
    /// Curves remembered for the sources that aren't active (key = source name); <see cref="SetSource"/> swaps them.
    /// </summary>
    public Dictionary<string, List<CurvePoint>> SourceCurves { get; set; } = [];

    /// <summary>
    /// Migrates a legacy coolant source (Hottest with its remembered, or the default, curve) and the
    /// removed Fixed mode (Curve, flat at the fixed duty — the old default 50% when none was saved).
    /// </summary>
    void IJsonOnDeserialized.OnDeserialized() => OnDeserialized();

    private void OnDeserialized()
    {
        if (_legacySource)
        {
            _legacySource = false;
            Source = CurveSource.Hottest;
            CurvePoints = SourceCurves.TryGetValue(nameof(CurveSource.Hottest), out var hottest) && CurveRules.Normalize(hottest) is { } repaired
                ? repaired
                : CurveRules.Default.ToList();
        }

        if (_legacyFixed)
        {
            _legacyFixed = false;
            Mode = ControlMode.Curve;
            CurvePoints = CurveRules.Flat(_legacyFixedDuty ?? LegacyFixedDefaultDuty, CurvePoints);
        }

        _legacyFixedDuty = null;
        SourceCurves.Remove("Coolant");
    }

    /// <summary>The duty the removed Fixed mode defaulted to.</summary>
    public const int LegacyFixedDefaultDuty = 50;

    /// <summary>Switches the curve source, saving the current curve and loading the new source's (or its default).</summary>
    public bool SetSource(CurveSource source)
    {
        if (source == Source)
        {
            return false;
        }

        SourceCurves[Source.ToString()] = CurvePoints.ToList();
        Source = source;
        CurvePoints = SourceCurves.TryGetValue(source.ToString(), out var saved) && CurveRules.Normalize(saved) is { } repaired
            ? repaired
            : CurveRules.Default.ToList();
        return true;
    }

    /// <summary>Validates and stores an edited curve for the active source. False = not a usable curve.</summary>
    public bool SetCurve(IEnumerable<CurvePoint> points)
    {
        if (CurveRules.Normalize(points) is not { } curve)
        {
            return false;
        }

        CurvePoints = curve;
        return true;
    }

    /// <summary>When enabled, DeviceMaster drives all lighting with one static color.</summary>
    public bool RgbEnabled { get; set; }

    /// <summary>
    /// Lights out: actively paints every LED black (and persists it) instead of the selected
    /// color. Distinct from <see cref="RgbEnabled"/> = false, which stops writing entirely and
    /// lets devices fall back to their own (rainbow) effects.
    /// </summary>
    public bool RgbOff { get; set; }

    /// <summary>Registers the logon scheduled task ("start with Windows"). On by default; the app manages it.</summary>
    public bool StartWithWindows { get; set; } = true;

    /// <summary>Auto-started launches stay in the tray; off = show the window on every launch.</summary>
    public bool StartHidden { get; set; } = true;

    public int RgbR { get; set; } = 86;
    public int RgbG { get; set; } = 130;
    public int RgbB { get; set; } = 255;

    /// <summary>Static-color brightness 0–100; scales the RGB value sent to every LED (100 = the chosen color as-is).</summary>
    public int RgbBrightness { get; set; } = 100;

    /// <summary>Static colour, or an effect (Rainbow, GTA 6, Christmas) cycling along every LED chain (Blackout/Off still paints black).</summary>
    [JsonConverter(typeof(RgbEffectJsonConverter))]
    public RgbEffect RgbEffect { get; set; } = RgbEffect.Static;

    /// <summary>Effect speed 1 (slow) … 5 (fast); see <see cref="RainbowEffect.CycleSeconds"/>.</summary>
    public int RgbSpeed { get; set; } = RainbowEffect.DefaultSpeed;

    /// <summary>True when the LEDs should show the rainbow right now (enabled, not blacked out).</summary>
    [JsonIgnore]
    public bool RainbowActive => RgbEnabled && !RgbOff && RgbEffect == RgbEffect.Rainbow;

    /// <summary>
    /// True when the LEDs should show an effect no controller has built in (GTA 6 #109, Christmas #214)
    /// right now: every family paints it frame by frame (ENE chips in direct mode), never saved to flash.
    /// </summary>
    [JsonIgnore]
    public bool CustomEffectActive => RgbEnabled && !RgbOff && RainbowEffect.IsCustom(RgbEffect);

    /// <summary>
    /// Whether a settled colour of <paramref name="key"/> may now be saved to a volatile chip's flash
    /// (ENE RAM/GPU): applied, not saved yet, and never while a custom effect streams frames, since
    /// one of its moving frames would become the chip's power-on colour (#111, #214).
    /// </summary>
    public bool MaySaveRgbToFlash(string? applied, string? persisted, string key) =>
        !CustomEffectActive && applied == key && persisted != key;

    /// <summary>True for any moving effect (Rainbow, GTA 6, Christmas): streamed families animate it from here.</summary>
    [JsonIgnore]
    public bool AnimatedActive => RainbowActive || CustomEffectActive;

    // ---- Turzx 8.8" serial screen ----

    /// <summary>Turzx 8.8" screen: leave alone, backlight off, a solid background, or live metrics.</summary>
    [JsonConverter(typeof(LcdModeJsonConverter))]
    public LcdMode TurzxScreen { get; set; } = LcdMode.Unmanaged;

    /// <summary>Metric shown on the Turzx screen while <see cref="TurzxScreen"/> is Metrics.</summary>
    [JsonConverter(typeof(LcdMetricJsonConverter))]
    public LcdMetric TurzxMetric { get; set; } = LcdMetric.CpuTemp;

    /// <summary>Turzx backlight brightness 0–100.</summary>
    public int TurzxBrightness { get; set; } = 100;

    /// <summary>Mount orientation: 0 = landscape, 180 = landscape flipped the other way up.</summary>
    public int TurzxRotation { get; set; }

    /// <summary>Movie mode: one switch that blacks out every LED and screen; restores on toggle-off.</summary>
    public bool BlackoutActive { get; set; }
    public bool BlackoutPrevRgbEnabled { get; set; } = true;
    public bool BlackoutPrevRgbOff { get; set; }
    [JsonConverter(typeof(LcdModeJsonConverter))]
    public LcdMode BlackoutPrevTurzx { get; set; } = LcdMode.Unmanaged;

    /// <summary>
    /// Movie mode on/off: on remembers the current lighting/screen state and blacks out every LED
    /// and screen (LEDs are actively painted black, not just released); off restores it.
    /// Returns false when already in that state. Shared by the desktop toggle and the web API.
    /// </summary>
    public bool SetBlackout(bool on)
    {
        if (on == BlackoutActive)
        {
            return false;
        }

        if (on)
        {
            BlackoutPrevRgbEnabled = RgbEnabled;
            BlackoutPrevRgbOff = RgbOff;
            BlackoutPrevTurzx = TurzxScreen;
            RgbEnabled = true; // paint black, don't just stop controlling
            RgbOff = true;
            TurzxScreen = LcdMode.Off;
        }
        else
        {
            RgbEnabled = BlackoutPrevRgbEnabled;
            RgbOff = BlackoutPrevRgbOff;
            TurzxScreen = BlackoutPrevTurzx;
        }

        BlackoutActive = on;
        return true;
    }

    /// <summary>The Windows app's colours (#267): follow Windows (default), light or dark. Machine-only.</summary>
    [JsonConverter(typeof(ThemeChoiceJsonConverter))]
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;

    /// <summary>Fleet hub address the Fleet page embeds (#33, #201), e.g. https://devicemaster.&lt;tailnet&gt;.ts.net. Machine-only.</summary>
    public string HubUrl { get; set; } = "";

    /// <summary>Every fan device id ever seen — the expected set behind the "N/N fans" roll-up.</summary>
    public List<string> SeenFanIds { get; set; } = [];

    /// <summary>Every hardware identity ever seen — the expected set behind the device roll-up.</summary>
    public List<string> SeenDeviceIds { get; set; } = [];

    [JsonIgnore]
    public FanCurve Curve => new(CurvePoints);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string ConfigPath =>
        Environment.GetEnvironmentVariable("DEVICEMASTER_CONFIG") is { Length: > 0 } overridePath
            ? overridePath
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DeviceMaster", "config.json");

    public static ControlSettings Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                return FromJson(File.ReadAllText(ConfigPath));
            }
        }
        catch
        {
            // corrupt config -> defaults
        }

        return new ControlSettings();
    }

    /// <summary>Reads settings JSON as <see cref="Load"/> does (throws on malformed JSON).</summary>
    public static ControlSettings FromJson(string json) =>
        JsonSerializer.Deserialize<ControlSettings>(json, JsonOptions) ?? new ControlSettings();

    /// <summary>The settings as <see cref="Save"/> writes them.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    private static readonly object SaveGate = new();

    public void Save() => SaveTo(ConfigPath);

    /// <summary>
    /// Writes the settings crash-safely (#257): to a temp file flushed to disk, then swapped in. Writing
    /// config.json in place left it empty or cut short when the PC powered off mid-write, and the next
    /// start then fell back to defaults (the Turzx screen to Unmanaged).
    /// </summary>
    public void SaveTo(string path)
    {
        var json = ToJson();
        lock (SaveGate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var tmp = path + ".tmp";
            using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            File.Move(tmp, path, overwrite: true);
        }
    }
}
