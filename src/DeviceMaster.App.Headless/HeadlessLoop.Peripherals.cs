using DeviceMaster.Control;
using DeviceMaster.Devices.AsusAura;
using DeviceMaster.Devices.MsiMysticLight;
using DeviceMaster.Devices.Turzx;
using DeviceMaster.Lcd.Skia;
using DeviceMaster.Platform.Linux;
using DeviceMaster.Sensors.Linux;

namespace DeviceMaster.App.Headless;

/// <summary>
/// The non-Corsair hardware of an air-cooled AI box: motherboard fan headers (Super I/O hwmon),
/// the ASUS Aura LED controller, the Turzx 8.8" dashboard and the local LLM status it shows.
/// Every piece is optional and absent hardware is simply skipped.
/// </summary>
public sealed partial class HeadlessLoop
{
    private const int MotherboardRefreshTicks = 30;
    private const int TurzxFrameMs = 3_000;          // a full 480×1920 serial push takes ~2.3 s
    private const int TurzxRetryMs = 15_000;
    private const int TurzxOffRefreshMs = 10_000;     // Off: black frame + brightness 0 again this often (#134)
    private const int TurzxLandscapeWidth = 1920, TurzxLandscapeHeight = 480;
    private const int StrataPollMs = 2_000;
    private const int GpuFanPollMs = 2_000;

    // motherboard fan headers
    private HwmonFanControl? _mbFans;
    private bool _mbFansProbed;
    private int _mbTicks;

    // ASUS Aura
    private AuraController? _aura;
    private string? _appliedAura;
    private DeviceMaster.Core.Lighting.RgbEffect? _auraWalkEffect; // the effect whose palette Aura is walking, if any
    private long _auraRetryAt;
    private string _auraSummary = "Aura: not opened yet";

    // local LLM status (polled off the tick)
    private StrataStatus? _strata;
    private volatile LlmStatus? _llm;
    private Thread? _strataThread;

    // Turzx dashboard (own thread: a frame push takes seconds)
    private Thread? _turzxThread;
    private readonly AutoResetEvent _turzxWake = new(false);
    private volatile TurzxDashboardData? _dashboard;

    // GPU fan speed, polled off the tick on its own thread (every machine, LLM server or not):
    // percent from nvidia-smi (the LLM server's GPU figures have none), RPM from NVML
    private Thread? _gpuFanThread;
    private double? _gpuFanPercent;
    private int? _gpuFanRpm;
    private NvmlFans? _nvmlFans;
    private long _nvmlRetryAt;

    private void StartPeripheralWorkers(CancellationToken token)
    {
        _turzxThread = new Thread(() => RunTurzx(token)) { IsBackground = true, Name = "DeviceMaster Turzx dashboard" };
        _turzxThread.Start();
        _strataThread = new Thread(() => RunStrata(token)) { IsBackground = true, Name = "DeviceMaster LLM status" };
        _strataThread.Start();
        _gpuFanThread = new Thread(() => RunGpuFan(token)) { IsBackground = true, Name = "DeviceMaster GPU fan" };
        _gpuFanThread.Start();
    }

    private void StopPeripheralWorkers()
    {
        _turzxWake.Set();
        _turzxThread?.Join(TimeSpan.FromSeconds(8));
        _strataThread?.Join(TimeSpan.FromSeconds(4));
        _gpuFanThread?.Join(TimeSpan.FromSeconds(4));
        _turzxThread = null;
        _strataThread = null;
        _gpuFanThread = null;
    }

    // ---------- motherboard fan headers ----------

    /// <summary>Same duty as every other fan (failsafe included); hands headers back to the BIOS in mode Off.</summary>
    private void ApplyMotherboardFans(HeadlessConfig cfg, int duty, bool off, List<DeviceReading> readings, List<string> warnings)
    {
        if (!cfg.MotherboardFans)
        {
            HandBackMotherboardFans(warnings); // non-blocking: over the next few ticks
            return;
        }

        if (!_mbFansProbed)
        {
            _mbFansProbed = true;
            try
            {
                _mbFans = HwmonFanControl.Open(log: _log);
                if (_mbFans is not null)
                {
                    _log($"headless: motherboard fans on {_mbFans.Chip}: controlling header(s) "
                        + $"[{string.Join(", ", _mbFans.Controlled.Select(i => $"pwm{i}"))}] (spinning at start-up)");
                }
            }
            catch (Exception ex)
            {
                _log($"headless: motherboard fan controller unavailable: {ex.Message}");
            }
        }

        if (_mbFans is null)
        {
            return;
        }

        try
        {
            if (off)
            {
                warnings.AddRange(_mbFans.HandBack().Select(p => $"motherboard fans: {p}")); // BIOS curve back in charge, non-blocking
            }
            else
            {
                warnings.AddRange(_mbFans.Apply(duty, refresh: ++_mbTicks % MotherboardRefreshTicks == 0)
                    .Select(w => $"motherboard fan write failed: {w}"));
            }

            // a header that never took a duty is on the BIOS curve for good — a note (MotherboardFanNotes),
            // not a standing orange warning. One that WAS under control and got dropped is a loss: a
            // warning until HwmonFanControl takes it back. A header that won't go back to the BIOS is
            // a warning too (it's set to full speed: see HandBack/FullSpeed).
            foreach (var (index, reason) in _mbFans.Dropped.Where(d => _mbFans.EverHeld.Contains(d.Key)))
            {
                var retake = _mbFans.RetakeAt.TryGetValue(index, out var at)
                    ? $"; taking it back in {Math.Max(0, (at - Environment.TickCount64) / 1000)} s"
                    : "";
                warnings.Add($"motherboard fan pwm{index} lost control ({reason}) — on the BIOS curve meanwhile{retake}");
            }

            foreach (var header in _mbFans.Headers().Where(h => _mbFans.Controlled.Contains(h.Index)))
            {
                readings.Add(new DeviceReading("motherboard", header.Label, header.Rpm,
                    off ? 0 : Math.Max(duty, Core.Safety.SafetyLimits.HeaderMinimumDutyPercent), Id: $"{_mbFans.Chip}:pwm{header.Index}"));
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"motherboard fan write failed: {ex.Message}");
        }
    }

    /// <summary>Headers the board won't let software drive, left on its own BIOS curve.</summary>
    private List<string> MotherboardFanNotes()
    {
        var never = _mbFans?.Dropped.Keys.Where(i => !_mbFans.EverHeld.Contains(i)).Order().ToList() ?? [];
        return never.Count == 0
            ? []
            : [$"Fan header{(never.Count > 1 ? "s" : "")} {string.Join(", ", never.Select(i => $"pwm{i}"))} "
                + "run on the board's own BIOS curve (the board rejected software speed control on them)"
                + (_mbFans?.Chip == "nct6687"
                    // MSI NCT6687D-R boards reject SYS_FAN duties unless the driver writes the whole curve (#85)
                    ? ": on MSI boards load the nct6687 driver with msi_fan_brute_force=1 (docs/LINUX.md)"
                    : "")];
    }

    private void HandBackMotherboardFans(List<string> warnings)
    {
        try
        {
            if (_mbFans is not null)
            {
                warnings.AddRange(_mbFans.HandBack().Select(p => $"motherboard fans: {p}"));
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"motherboard fan handback failed: {ex.Message}");
        }
    }

    /// <summary>Shutdown: blocking, verified handback of every header (#35, #37).</summary>
    private void ReleaseMotherboardFans()
    {
        try
        {
            // Release verifies every restore and logs any header it could not hand back (#35)
            _mbFans?.Release();
        }
        catch (Exception ex)
        {
            _log($"headless: motherboard fan release failed: {ex.Message}");
        }
    }

    // ---------- MSI Mystic Light (761 protocol) ----------

    private MysticLightController? _msi;
    private string? _appliedMsi;
    private long _msiRetryAt;
    private long _msiRefreshDue;
    private string _msiSummary = "Mystic Light: not opened yet";
    private const int MsiRefreshMs = 30_000;   // static re-sent so a board-side reset heals itself
    private const int MsiRainbowLeds = 24;     // one wheel per 24 LEDs, repeated along longer strips

    private void ApplyMysticLight(HeadlessConfig cfg, List<string> warnings)
    {
        if (!cfg.AuraEnabled || !cfg.Control.RgbEnabled) // the one "motherboard RGB" switch
        {
            return;
        }

        if (_msi is null)
        {
            if (Environment.TickCount64 < _msiRetryAt)
            {
                return;
            }

            _msiRetryAt = Environment.TickCount64 + 60_000;
            try
            {
                if (MysticLightController.FindDevices().FirstOrDefault() is { } device)
                {
                    _msi = MysticLightController.Open(device);
                    _appliedMsi = null;
                    _msiSummary = _msi.Describe();
                    _log($"headless: opened {_msiSummary}");
                }
                else
                {
                    _msiSummary = "Mystic Light: no 761-protocol controller found (HID 0DB0:0076)";
                }
            }
            catch (Exception ex)
            {
                var summary = $"Mystic Light: controller unavailable: {ex.Message}";
                if (summary != _msiSummary)
                {
                    _log($"headless: {summary}");
                }

                _msiSummary = summary;
            }

            if (_msi is null)
            {
                return;
            }
        }

        var (r, g, b) = RgbTarget(cfg);
        var rainbow = cfg.Control.AnimatedActive && !cfg.Control.RgbOff; // Rainbow, GTA 6 or Christmas (#109, #214)
        var key = rainbow ? $"{cfg.Control.RgbEffect}:{cfg.Control.RgbSpeed}:{cfg.Control.RgbBrightness}" : $"{r},{g},{b}";
        if (!rainbow && key == _appliedMsi && Environment.TickCount64 < _msiRefreshDue)
        {
            return;
        }

        try
        {
            if (rainbow)
            {
                // no built-in effect on this protocol: one wheel step per tick, painted from here
                var phase = DeviceMaster.Core.Lighting.RainbowEffect.PhaseAt(Environment.TickCount64, cfg.Control.RgbSpeed);
                _msi.ApplyFrame(DeviceMaster.Core.Lighting.RainbowEffect.Frame(MsiRainbowLeds, phase, cfg.Control.RgbBrightness, cfg.Control.RgbEffect,
                    DeviceMaster.Core.Lighting.RainbowEffect.SeedOf(Environment.MachineName + _msi.DevicePath)));
            }
            else
            {
                _msi.ApplyStaticColor(r, g, b);
            }

            if (key != _appliedMsi)
            {
                _log($"RGB applied on {_msi.Describe()}: {key}");
            }

            _appliedMsi = key;
            _msiRefreshDue = Environment.TickCount64 + MsiRefreshMs;
            _msiSummary = _msi.Describe();
        }
        catch (Exception ex)
        {
            _msiSummary = $"Mystic Light: apply failed: {ex.Message}";
            warnings.Add($"Mystic Light RGB failed: {ex.Message}");
            _log($"headless: {_msiSummary} — reopening");
            _msi.Dispose();
            _msi = null;
            _msiRetryAt = Environment.TickCount64 + 10_000;
        }
    }

    // ---------- ASUS Aura ----------

    private void ApplyAura(HeadlessConfig cfg, List<string> warnings)
    {
        if (!cfg.AuraEnabled || !cfg.Control.RgbEnabled)
        {
            return;
        }

        if (_aura is null)
        {
            if (Environment.TickCount64 < _auraRetryAt)
            {
                return;
            }

            _auraRetryAt = Environment.TickCount64 + 60_000;
            try
            {
                if (AuraController.FindDevices().FirstOrDefault() is { } device)
                {
                    _aura = AuraController.Open(device);
                    _appliedAura = null;
                    _auraSummary = _aura.Describe();
                    _log($"headless: opened {_auraSummary}");
                }
                else
                {
                    _auraSummary = "Aura: no mainboard LED controller found (HID 0B05, 65-byte reports)";
                }
            }
            catch (Exception ex)
            {
                _auraSummary = $"Aura: controller unavailable: {ex.Message}";
                _log($"headless: {_auraSummary}");
            }

            if (_aura is null)
            {
                return;
            }
        }

        var (r, g, b) = RgbTarget(cfg);
        var rainbow = cfg.Control.RainbowActive;
        var custom = cfg.Control.CustomEffectActive;
        if (custom)
        {
            // no custom effects in the controller: walk the effect's palette, one colour per tick (#109, #214)
            (r, g, b) = DeviceMaster.Core.Lighting.RainbowEffect.Now(cfg.Control.RgbEffect, cfg.Control.RgbSpeed, cfg.Control.RgbBrightness);
        }

        var key = rainbow ? "rainbow" : $"{r},{g},{b}";
        if (key == _appliedAura)
        {
            return;
        }

        try
        {
            // the palette walk changes colour every tick: log it once per effect walked (GTA 6 → Christmas logs again)
            var walking = custom ? cfg.Control.RgbEffect : (DeviceMaster.Core.Lighting.RgbEffect?)null;
            var logIt = walking is null || walking != _auraWalkEffect;
            if (rainbow)
            {
                _aura.ApplyRainbow();
            }
            else
            {
                _aura.ApplyStaticColor(r, g, b);
            }

            _appliedAura = key;
            _auraWalkEffect = walking;
            _auraSummary = _aura.Describe();
            if (logIt)
            {
                _log($"RGB applied on Aura ({_aura.Zones.Count} zones): {(custom ? $"{DeviceMaster.Core.Lighting.RainbowEffect.DisplayName(cfg.Control.RgbEffect)} palette walk" : key)}");
            }

            if (_aura.LastZoneErrors.Count > 0)
            {
                _log($"headless: Aura zone errors: {string.Join("; ", _aura.LastZoneErrors)}");
            }
        }
        catch (Exception ex)
        {
            _auraSummary = $"Aura: apply failed: {ex.Message} — {_aura.Describe()}";
            warnings.Add($"Aura RGB failed: {ex.Message}");
            _aura.Dispose();
            _aura = null; // reopen after the retry window
        }
    }

    private List<string> RgbDiagnostics()
    {
        var lines = new List<string>();
        lines.Add(_auraSummary);
        lines.Add(_msiSummary);
        lines.Add(_ramRgbSummary);
        if (_aura?.LastZoneErrors.Count > 0)
        {
            lines.Add($"Aura zone errors: {string.Join("; ", _aura.LastZoneErrors)}");
        }

        return lines;
    }

    // ---------- local LLM status (restored for the AI server's screen, #72) ----------

    private void RunStrata(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var cfg = _config;
            if (cfg.StrataUrl is { Length: > 0 } url)
            {
                try
                {
                    _strata ??= new StrataStatus(url, StrataStatus.ReadKeyFile(cfg.StrataKeyFile));
                    _llm = _strata.ReadAsync(token).GetAwaiter().GetResult() ?? _llm;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    // server down or restarting: the dashboard shows it offline once the reading ages out
                }
            }

            token.WaitHandle.WaitOne(StrataPollMs);
        }

        _strata?.Dispose();
        _strata = null;
    }

    // ---------- GPU fan speed ----------

    private void RunGpuFan(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var cfg = _config;
                _gpuFanPercent = File.Exists(cfg.NvidiaSmiPath) ? NvidiaSmi.ReadFirst(cfg.NvidiaSmiPath)?.FanPercent : null;
                _gpuFanRpm = ReadGpuFanRpm();
            }
            catch
            {
                // no NVIDIA driver or the read failed: the dashboard falls back to percent
            }

            token.WaitHandle.WaitOne(GpuFanPollMs);
        }

        _nvmlFans?.Dispose();
        _nvmlFans = null;
    }

    private int? ReadGpuFanRpm()
    {
        if (_nvmlFans is null && Environment.TickCount64 >= _nvmlRetryAt)
        {
            _nvmlRetryAt = Environment.TickCount64 + 60_000;
            _nvmlFans = NvmlFans.TryOpen();
        }

        return _nvmlFans?.ReadRpm();
    }

    /// <summary>A recent LLM reading (≤ 10 s old), or null.</summary>
    private LlmStatus? FreshLlm() =>
        _llm is { } llm && DateTime.UtcNow - llm.ReadAtUtc < TimeSpan.FromSeconds(10) ? llm : null;

    /// <summary>GPU figures from the LLM server's own sampling, when it's running (no nvidia-smi needed in the container).</summary>
    private GpuReading? GpuFromLlm() =>
        FreshLlm() is { GpuTempC: { } temp } llm
            ? new GpuReading(llm.GpuName ?? "GPU", temp, llm.GpuUtil, llm.GpuPowerW, llm.GpuMemUsedMb, llm.GpuMemTotalMb)
            : null;

    // ---------- Turzx 8.8" dashboard ----------

    /// <summary>Builds the dashboard snapshot from this tick's status (rendered and pushed by the Turzx thread).</summary>
    private void UpdateDashboard(HeadlessConfig cfg, ControlStatus status)
    {
        var llm = FreshLlm();
        var fan = status.Devices.FirstOrDefault(d => d.Family == "motherboard" && d.Rpm is > 0)
            ?? status.Devices.FirstOrDefault(d => d.Rpm is > 0);
        _dashboard = new TurzxDashboardData
        {
            HasLlm = cfg.StrataUrl is { Length: > 0 },
            // a server with no local AI (a NAS): STORAGE in the centre (#104, #205); the right card is the GPU
            // when there is one (an integrated GPU counts, #98), else SERVER
            ShowServer = cfg.StrataUrl is not { Length: > 0 } && status.Storage.Count > 0,
            GpuPresent = status.GpuName is not null || status.GpuTemperatureC is not null || _gpuTempSeen,
            Storage = status.Storage.Select(p => new DashboardStorage(p.Name, p.UsedBytes, p.TotalBytes)).ToList(),
            ContainersRunning = status.Docker?.Running,
            ContainersTotal = status.Docker?.Total,
            StoppedContainers = status.Docker?.Stopped ?? [],
            UptimeSeconds = status.UptimeSeconds,
            FanCount = status.Devices.Count,
            LlmReachable = llm is not null,
            LlmModel = llm?.Model ?? "",
            LlmState = llm?.State ?? "offline",
            LlmPhase = llm?.Phase,
            LlmRunning = llm?.Running ?? 0,
            LlmTokPerSec = llm?.TokPerSec,
            LlmTokHistory = llm?.TokHistory ?? [],
            LlmSlots = llm?.Slots.Select(s => new DashboardSlot(s.State, s.HeldTokens)).ToList() ?? [],
            LlmQueued = llm?.Queued ?? 0,
            LlmReply = llm?.Reply is { } reply
                ? new DashboardReply(reply.Live, reply.Reading, reply.Seconds, reply.CacheHitPercent, reply.GuessHitPercent, reply.Written)
                : null,
            LlmContextUsed = llm?.ContextUsed,
            LlmContextMax = llm?.ContextMax,
            GpuName = status.GpuName ?? "GPU",
            GpuTempC = status.GpuTemperatureC,
            GpuUtil = status.GpuLoadPercent,
            GpuPowerW = status.GpuPowerW,
            GpuFanPercent = status.GpuFanPercent,
            GpuFanRpm = status.GpuFanRpm,
            VramUsedGb = status.VramUsedGb,
            VramTotalGb = status.VramTotalGb,
            CpuName = status.CpuName ?? "CPU",
            CpuTempC = status.CpuTemperatureC,
            CpuLoad = status.CpuLoadPercent,
            CpuPowerW = status.CpuPowerW,
            RamUsedGb = status.RamUsedGb,
            RamTotalGb = status.RamTotalGb,
            RamInstalledGb = status.RamInstalledGb,
            FanRpm = fan?.Rpm,
            FanDuty = status.TargetDutyPercent,
            Failsafe = status.FailsafeActive,
        };
    }

    // whether a Turzx screen is attached (open, or found by a once-a-minute probe while unmanaged)
    private volatile bool _turzxOpen;

    /// <summary>The last frame the Turzx screen was sent, for the fleet Screens page's preview (#213).</summary>
    public TurzxPreview TurzxPreview { get; } = new();
    private bool _turzxSeen;
    private long _turzxProbeDue;

    private bool TurzxPresent()
    {
        if (_turzxOpen)
        {
            _turzxSeen = true;
        }
        else if (Environment.TickCount64 >= _turzxProbeDue)
        {
            _turzxProbeDue = Environment.TickCount64 + 60_000;
            try
            {
                _turzxSeen = TurzxScreen.FindLinuxDataPort() is not null;
            }
            catch
            {
                // leave the last answer
            }
        }

        return _turzxSeen;
    }

    private void RunTurzx(CancellationToken token)
    {
        // either panel generation: the serial one (CA88 + gadget-serial DATA port) or V1.x over USB (#102)
        TurzxScreen? screen = null;
        TurzxUsbScreen? usb = null;
        int? brightness = null;
        long retryAt = 0;
        long offRefreshAt = 0;
        while (!token.IsCancellationRequested)
        {
            var cfg = _config;
            var mode = cfg.Control.TurzxScreen;
            try
            {
                if (mode == LcdMode.Unmanaged)
                {
                    TurzxPreview.Clear();
                    CloseTurzx(ref screen, ref usb);
                    brightness = null;
                }
                else if (Environment.TickCount64 >= retryAt && _dashboard is { } data)
                {
                    if (screen is null && usb is null)
                    {
                        if (TurzxScreen.FindLinuxDataPort() is { } port)
                        {
                            screen = TurzxScreen.Open(port);
                            _log($"headless: opened Turzx 8.8\" screen on {port}");
                        }
                        else if (UsbfsTurzxTransport.Find() is { } node)
                        {
                            usb = TurzxUsbScreen.Open(UsbfsTurzxTransport.Open(node));
                            _log($"headless: opened Turzx 8.8\" V1.x screen on {node} (firmware {usb.Firmware ?? "?"})");
                        }
                        else
                        {
                            TurzxPreview.Clear();
                            retryAt = Environment.TickCount64 + TurzxRetryMs;
                            throw new InvalidOperationException("no Turzx screen found");
                        }

                        brightness = null;
                    }

                    var flip = cfg.Control.TurzxRotation == 180;
                    var wanted = mode == LcdMode.Off ? 0 : Math.Clamp(cfg.Control.TurzxBrightness, 0, 100);
                    if (brightness != wanted)
                    {
                        screen?.SetBrightness(wanted);
                        usb?.SetBrightness(wanted);
                        brightness = wanted;
                        offRefreshAt = 0;
                    }

                    if (mode == LcdMode.Off)
                    {
                        // brightness 0 alone leaves the panels lit (#134): show black too, and repeat both
                        // now and then so the firmware never falls back to its own picture
                        if (Environment.TickCount64 >= offRefreshAt)
                        {
                            screen?.SetBrightness(0);
                            usb?.SetBrightness(0);
                            screen?.SendJpegFrame(LcdFrames.Solid(TurzxLandscapeWidth, TurzxLandscapeHeight, 0, 0, 0));
                            usb?.SendJpeg(TurzxDashboard.SolidJpeg(0, 0, 0));
                            TurzxPreview.Off();
                            offRefreshAt = Environment.TickCount64 + TurzxOffRefreshMs;
                        }
                    }
                    else
                    {
                        if (screen is not null)
                        {
                            screen.FlipLandscape = flip;
                            var native = TurzxDashboard.RenderNative(data, flip);
                            screen.SendNativeFrame(native);
                            TurzxPreview.Native(native, flip);
                        }
                        else
                        {
                            var jpeg = TurzxDashboard.RenderNativeJpeg(data, flip);
                            usb!.SendJpeg(jpeg);
                            TurzxPreview.Portrait(jpeg, flip);
                        }
                    }
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                TurzxPreview.Clear(); // a failed panel's last picture is not what it shows now
                if (screen is not null || usb is not null)
                {
                    _log($"headless: Turzx screen error ({ex.Message}) — reopening in {TurzxRetryMs / 1000} s");
                    CloseTurzx(ref screen, ref usb);
                    retryAt = Environment.TickCount64 + TurzxRetryMs;
                }
            }

            _turzxOpen = screen is not null || usb is not null;
            _turzxWake.WaitOne(TurzxFrameMs);
        }

        CloseTurzx(ref screen, ref usb); // the panel keeps showing the last frame
        _turzxOpen = false;
    }

    private static void CloseTurzx(ref TurzxScreen? screen, ref TurzxUsbScreen? usb)
    {
        try
        {
            screen?.Dispose();
            usb?.Dispose();
        }
        catch
        {
            // already gone
        }

        screen = null;
        usb = null;
    }

    private void ReleasePeripherals()
    {
        ReleaseMotherboardFans();
        _mbFans = null;
        _mbFansProbed = false;
        try
        {
            _aura?.Dispose();
        }
        catch
        {
        }

        _aura = null;
        try
        {
            _msi?.Dispose(); // direct colours stay until the board resets; nothing is saved to its flash
        }
        catch
        {
        }

        _msi = null;
        ReleaseRamRgb();
    }
}
