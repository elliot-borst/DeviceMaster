using DeviceMaster.Core.Devices;
using DeviceMaster.Devices.CorsairLink.Protocol;
using HidSharp;

namespace DeviceMaster.Devices.CorsairLink;

public sealed class LinkHubException : Exception
{
    public LinkHubException(string message, byte? errorCode = null, Exception? inner = null)
        : base(message, inner)
    {
        ErrorCode = errorCode;
    }

    public byte? ErrorCode { get; }

    public bool IsIncorrectMode => ErrorCode == LinkHubProtocol.ResponseStatus.IncorrectModeError;
}

/// <summary>
/// An open session to one iCUE LINK System Hub. Transport and sequencing ported from
/// EvanMulawski/FanControl.CorsairLink (MIT).
/// Safety: construction refuses devices that aren't a positively identified Link hub;
/// speed writes go through <see cref="LinkDutyPlanner"/> (fans only, unknowns abort);
/// Dispose restores hardware mode if this session put the hub into software mode.
/// </summary>
public sealed class LinkHub : IDisposable
{
    private const int IoTimeoutMs = 500;
    private const int WaitForDataTypeTimeoutMs = 500;

    private readonly HidDevice _device;
    private readonly Action<string>? _trace;
    private readonly object _ioLock = new();
    private HidStream? _stream;
    private bool _inSoftwareMode;
    private bool _supportsAdditionalSubDevices;
    private List<LinkChannel> _channels = [];

    private LinkHub(HidDevice device, Action<string>? trace)
    {
        var usbId = new UsbId((ushort)device.VendorID, (ushort)device.ProductID);
        if (KnownDeviceRegistry.Identify(usbId)?.Kind != DeviceKind.CorsairLinkHub
            || !KnownDeviceRegistry.IsWriteAllowed(usbId))
        {
            throw new InvalidOperationException($"Device {usbId} is not a recognized iCUE LINK hub; refusing to open.");
        }

        _device = device;
        _trace = trace;
        SerialNumber = TryGet(device.GetSerialNumber) ?? "?";
        ProductName = TryGet(device.GetProductName) ?? "iCUE LINK System Hub";
        DevicePath = device.DevicePath;

        static string? TryGet(Func<string> get)
        {
            try { return get(); } catch { return null; }
        }
    }

    public string SerialNumber { get; }
    public string ProductName { get; }
    public string DevicePath { get; }
    public string FirmwareVersion { get; private set; } = "?";
    public bool InSoftwareMode => _inSoftwareMode;
    public IReadOnlyList<LinkChannel> Channels => _channels;
    public bool HasUnknownChannels => _channels.Any(c => !c.IsKnown);

    /// <summary>All Link hub command interfaces present (the hub's MI_00 with output reports).</summary>
    public static IReadOnlyList<HidDevice> FindHubDevices() =>
        DeviceList.Local.GetHidDevices(KnownDeviceRegistry.CorsairVid, 0x0C3F)
            .Where(d =>
            {
                try { return d.GetMaxOutputReportLength() > 0; }
                catch { return false; }
            })
            .ToList();

    public static LinkHub Open(HidDevice device, Action<string>? trace = null)
    {
        var hub = new LinkHub(device, trace);
        try
        {
            if (!device.TryOpen(out var stream))
            {
                throw new LinkHubException($"Could not open HID stream for hub {hub.SerialNumber} — is another program holding it?");
            }

            stream.ReadTimeout = IoTimeoutMs;
            stream.WriteTimeout = IoTimeoutMs;
            hub._stream = stream;

            hub.FirmwareVersion = LinkHubParser.GetFirmwareVersion(hub.SendCommand(LinkHubProtocol.Commands.ReadFirmwareVersion));
            hub._supportsAdditionalSubDevices = SupportsAdditionalSubDevices(hub.FirmwareVersion);
            return hub;
        }
        catch
        {
            hub.Dispose();
            throw;
        }
    }

    /// <summary>Firmware 2.5+ returns the sub-device list across two endpoint reads (up to 24 devices).</summary>
    public static bool SupportsAdditionalSubDevices(string firmwareVersion)
    {
        var parts = firmwareVersion.Split('.');
        return parts.Length >= 2
            && int.TryParse(parts[0], out var major)
            && int.TryParse(parts[1], out var minor)
            && (major > 2 || (major == 2 && minor >= 5));
    }

    /// <summary>
    /// Enumerates the Link chain. If the hub rejects the read in hardware mode and
    /// <paramref name="allowEnterSoftwareMode"/> is set, switches to software mode and retries.
    /// Returns true if the mode switch happened.
    /// </summary>
    public bool EnumerateChannels(bool allowEnterSoftwareMode)
    {
        // whole operation under the I/O lock: an animation frame from another thread can land
        // between operations, never between this one's commands (interleaving corrupts the hub's state)
        lock (_ioLock)
        {
            try
            {
                LoadSubDevices();
                return false;
            }
            catch (LinkHubException ex) when (ex.IsIncorrectMode && (allowEnterSoftwareMode || _inSoftwareMode))
            {
                // either the hub is in hardware mode and we're allowed to switch, or it dropped
                // out of software mode behind our back — (re-)enter and retry once
                var wasInSoftwareMode = _inSoftwareMode;
                EnterSoftwareMode();
                LoadSubDevices();
                return !wasInSoftwareMode;
            }
        }
    }

    public void EnterSoftwareMode()
    {
        SendCommand(LinkHubProtocol.Commands.EnterSoftwareMode);
        _inSoftwareMode = true;

        // Reference parity (OpenLinkHub setSoftwareMode): the hub needs settle time after the
        // mode switch — endpoint traffic sent too early is ACKed but silently ignored.
        Thread.Sleep(500);
    }

    public void EnterHardwareMode()
    {
        SendCommand(LinkHubProtocol.Commands.EnterHardwareMode);
        _inSoftwareMode = false;
        _colorReady = false;
        _colorAttached = false;
    }

    public IReadOnlyList<LinkSpeedReading> ReadSpeeds() =>
        LinkHubParser.ParseSpeeds(ReadEndpoint(LinkHubProtocol.Endpoints.GetSpeeds, LinkHubProtocol.DataTypes.Speeds));

    public IReadOnlyList<LinkTemperatureReading> ReadTemperatures() =>
        LinkHubParser.ParseTemperatures(ReadEndpoint(LinkHubProtocol.Endpoints.GetTemperatures, LinkHubProtocol.DataTypes.Temperatures));

    /// <summary>
    /// Writes fixed duties for every populated channel (the hub expects the full map each time).
    /// Unknown devices abort — see <see cref="LinkDutyPlanner"/>.
    /// </summary>
    public IReadOnlyDictionary<int, byte> WriteFixedDuties(IReadOnlyDictionary<int, int>? requestedDuties = null)
    {
        if (_channels.Count == 0)
        {
            throw new InvalidOperationException("Channels not enumerated — call EnumerateChannels first.");
        }

        var duties = LinkDutyPlanner.BuildDutyMap(_channels, requestedDuties);
        var data = LinkHubPackets.CreateSoftwareSpeedFixedPercentData(duties);
        WriteEndpoint(LinkHubProtocol.Endpoints.SoftwareSpeedFixedPercent, LinkHubProtocol.DataTypes.SoftwareSpeedFixedPercent, data);
        return duties;
    }

    /// <summary>Fans to the reference default (50%) — a defined, safe state.</summary>
    public IReadOnlyDictionary<int, byte> WriteSafeDefaults() => WriteFixedDuties();

    // ---- RGB (ported from OpenLinkHub) ----

    private bool _colorReady;
    private IReadOnlyDictionary<int, int> _ledCounts = new Dictionary<int, int>();

    /// <summary>Total LEDs across all connected chain devices (0 before the first color write).</summary>
    public int TotalLeds => _ledCounts.Values.Sum();

    /// <summary>Per-channel LED counts the color buffer was sized from (diagnostics).</summary>
    public IReadOnlyDictionary<int, int> LedCounts => _ledCounts;

    /// <summary>LEDs of each chain device in color-buffer order (ascending channel), for per-fan effects (#221).</summary>
    public IReadOnlyList<int> LedCountsInOrder => _ledCounts.OrderBy(kv => kv.Key).Select(kv => kv.Value).ToArray();

    /// <summary>
    /// Sets every LED on the chain to one static color. On first use, sizes the per-channel
    /// LED map, opens the color endpoint (0x22, handle 0), and writes a black reset frame.
    /// The color buffer is interleaved R,G,B per LED in ascending channel order, wrapped in
    /// the write envelope and chunked at 508 bytes (first chunk 0x06 0x00, rest 0x07 0x00).
    /// </summary>
    /// <summary>
    /// Sets every LED individually: <paramref name="rgb"/> is interleaved R,G,B per LED in the
    /// same ascending-channel order as the static colour (shorter buffers leave the rest black).
    /// Used for animated effects, so a failure throws straight away rather than retrying in place.
    /// </summary>
    public void ApplyLedColors(ReadOnlySpan<byte> rgb)
    {
        // whole operation under the I/O lock: an animation frame from another thread can land
        // between operations, never between this one's commands (interleaving corrupts the hub's state)
        lock (_ioLock)
        {
            EnsureColorReady();
            var data = new byte[TotalLeds * 3];
            rgb[..Math.Min(rgb.Length, data.Length)].CopyTo(data);
            try
            {
                WriteColorData(data);
            }
            catch (LinkHubException)
            {
                _colorReady = false; // rebuilt on the next frame
                throw;
            }
        }
    }

    public void ApplyStaticColor(byte r, byte g, byte b)
    {
        // whole operation under the I/O lock: an animation frame from another thread can land
        // between operations, never between this one's commands (interleaving corrupts the hub's state)
        lock (_ioLock)
        {
            try
            {
                EnsureColorReady();
                WriteColorBuffer(r, g, b);
            }
            catch (LinkHubException)
            {
                // the color handle/endpoint state on the hub is not durable — registry reads
                // share the handle and mode blips invalidate it. Rebuild the whole color path
                // (endpoint open + reset frame) and retry once, in place: waiting for the
                // caller's backoff turns every color change into a 10+ second affair.
                _colorReady = false;
                try
                {
                    EnsureColorReady();
                    WriteColorBuffer(r, g, b);
                }
                catch (LinkHubException)
                {
                    _colorReady = false;
                    throw;
                }
            }
        }
    }

    /// <summary>
    /// Diagnostic: paints each channel a different color, optionally overriding the per-device
    /// LED count. Which fan shows which color (or two colors at once) reveals the real LED
    /// count and stream ordering — the buffer is linear in ascending channel order.
    /// </summary>
    public void ApplyPerChannelColors(IReadOnlyDictionary<int, (byte R, byte G, byte B)> colors, int? ledsPerDeviceOverride = null)
    {
        // whole operation under the I/O lock: an animation frame from another thread can land
        // between operations, never between this one's commands (interleaving corrupts the hub's state)
        lock (_ioLock)
        {
            try
            {
                ApplyPerChannelColorsCore(colors, ledsPerDeviceOverride);
            }
            catch (LinkHubException)
            {
                _colorReady = false; // rebuild the color path and retry once, in place
                try
                {
                    ApplyPerChannelColorsCore(colors, ledsPerDeviceOverride);
                }
                catch (LinkHubException)
                {
                    _colorReady = false;
                    throw;
                }
            }
        }
    }

    private void ApplyPerChannelColorsCore(IReadOnlyDictionary<int, (byte R, byte G, byte B)> colors, int? ledsPerDeviceOverride)
    {
        EnsureColorReady();

        // slot layout mirrors _ledCounts (the hub's registry order), so each color lands on
        // the channel it was named for even when the registry differs from the chain
        var data = new List<byte>();
        foreach (var (channel, slotCount) in _ledCounts.OrderBy(kv => kv.Key))
        {
            var count = ledsPerDeviceOverride ?? slotCount;
            var color = colors.GetValueOrDefault(channel);
            for (var i = 0; i < count; i++)
            {
                data.Add(color.R);
                data.Add(color.G);
                data.Add(color.B);
            }
        }

        var envelope = LinkHubPackets.CreateWriteData(LinkHubProtocol.DataTypes.SetColor, data.ToArray());
        lock (_ioLock)
        {
            var offset = 0;
            var first = true;
            while (offset < envelope.Length)
            {
                var length = Math.Min(LinkHubProtocol.MaxColorChunk, envelope.Length - offset);
                SendCommand(
                    first ? LinkHubProtocol.Commands.WriteColor : LinkHubProtocol.Commands.WriteColorNext,
                    envelope.AsSpan(offset, length));
                first = false;
                offset += length;
            }
        }
    }

    /// <summary>Diagnostic: the raw GetSpeeds response (sensor count + per-channel status bytes).</summary>
    public byte[] ReadSpeedsRaw() =>
        ReadEndpoint(LinkHubProtocol.Endpoints.GetSpeeds, LinkHubProtocol.DataTypes.Speeds);

    private void WriteColorBuffer(byte r, byte g, byte b)
    {
        var total = TotalLeds;
        var data = new byte[total * 3];
        for (var i = 0; i < total; i++)
        {
            data[i * 3] = r;
            data[i * 3 + 1] = g;
            data[i * 3 + 2] = b;
        }

        WriteColorData(data);
    }

    private void WriteColorData(byte[] data)
    {
        var envelope = LinkHubPackets.CreateWriteData(LinkHubProtocol.DataTypes.SetColor, data);

        lock (_ioLock)
        {
            var offset = 0;
            var first = true;
            while (offset < envelope.Length)
            {
                var length = Math.Min(LinkHubProtocol.MaxColorChunk, envelope.Length - offset);
                SendCommand(
                    first ? LinkHubProtocol.Commands.WriteColor : LinkHubProtocol.Commands.WriteColorNext,
                    envelope.AsSpan(offset, length));
                first = false;
                offset += length;
            }
        }
    }

    // _colorReady = LED slot map is valid; _colorAttached = handle 0 currently targets the
    // color endpoint. Registry reads borrow the handle (cheap to re-attach); chain/registry
    // changes invalidate the slots (full rebuild incl. reset frame).
    private bool _colorAttached;

    private void EnsureColorReady()
    {
        if (_colorReady && _colorAttached)
        {
            return;
        }

        if (_colorReady)
        {
            AttachColorEndpoint(); // slots still valid — just re-target handle 0 (~20 ms)
            return;
        }

        if (_channels.Count == 0)
        {
            throw new InvalidOperationException("Channels not enumerated — call EnumerateChannels first.");
        }

        // LED counts come from the device catalog, as in OpenLinkHub (its endpoint 0x20 read
        // only ever overrides Commander Duo counts). On fw 3.10 that endpoint reports every
        // channel as disconnected, so it must not gate the color write.
        var counts = new Dictionary<int, int>();
        foreach (var channel in _channels)
        {
            if (channel.Info is { LedCount: > 0 } info)
            {
                counts[channel.Channel] = info.LedCount;
            }
        }

        try
        {
            var reported = LinkHubParser.ParseLedCounts(ReadEndpointOnce(LinkHubProtocol.Endpoints.GetLeds));
            _trace?.Invoke($"endpoint 0x20 reports: {(reported.Count == 0 ? "no connected LEDs" : string.Join(", ", reported.Select(kv => $"ch{kv.Key}={kv.Value}")))}");
            foreach (var (channel, leds) in reported)
            {
                // trust the hardware only where the catalog has no count (dynamic devices
                // like Commander Duo); catalog counts stay authoritative otherwise
                if (leds > 0 && !counts.ContainsKey(channel))
                {
                    counts[channel] = leds;
                }
            }
        }
        catch (LinkHubException ex)
        {
            _trace?.Invoke($"LED enumeration read failed: {ex.Message} (continuing with catalog counts)");
        }

        // The hub consumes the color stream by REGISTRY slot in ascending channel order —
        // verified live 2026-07-06 with a 4-entry registry variant on a 6-fan chain: the
        // stream shifted onto exactly the registered channels. So the buffer must be laid
        // out for the registered channels, not the raw chain; a registered channel missing
        // from the chain (phantom) still occupies its slot, sized via its command code.
        try
        {
            var registry = ReadLedRegistry();
            if (registry.Count > 0)
            {
                var slotCounts = new Dictionary<int, int>();
                foreach (var (channel, code) in registry)
                {
                    slotCounts[channel] = counts.TryGetValue(channel, out var known) && known > 0
                        ? known
                        : LinkDeviceCatalog.FindByLedCommandCode(code)?.LedCount ?? 8;
                }

                counts = slotCounts;
            }
        }
        catch (LinkHubException ex)
        {
            _trace?.Invoke($"LED registry read failed: {ex.Message} (color slots fall back to catalog counts)");
        }

        if (counts.Values.Sum() == 0)
        {
            throw new LinkHubException("no RGB-capable devices on this chain — RGB unavailable (will retry)");
        }

        _ledCounts = counts;
        AttachColorEndpoint();
        _colorReady = true;

        // Reference quirk (OpenLinkHub setDeviceColor): mixed QX/RX chains randomly stay dark
        // unless a reset frame is sent and 40 ms pass before the first real color packet.
        try
        {
            WriteColorBuffer(0, 0, 0);
        }
        catch (LinkHubException ex)
        {
            _colorReady = false;
            throw new LinkHubException($"initial reset frame failed: {ex.Message}", ex.ErrorCode);
        }

        Thread.Sleep(40);
    }

    /// <summary>(Re-)targets handle 0 at the color endpoint. Responses are best-effort on fw 3.10.</summary>
    private void AttachColorEndpoint()
    {
        lock (_ioLock)
        {
            // The reference (OpenLinkHub) ignores the responses to these two entirely — on
            // fw 3.10 the hub answers 0x03 (incorrect mode) yet color writes still work.
            try
            {
                SendCommand(LinkHubProtocol.Commands.CloseEndpoint, LinkHubProtocol.Endpoints.SetColor);
            }
            catch (LinkHubException)
            {
            }

            try
            {
                SendCommand(LinkHubProtocol.Commands.OpenColorEndpoint, LinkHubProtocol.Endpoints.SetColor);
            }
            catch (LinkHubException ex)
            {
                _trace?.Invoke($"color endpoint open answered: {ex.Message} (continuing — reference ignores this)");
            }
        }

        _colorAttached = true;
    }

    /// <summary>Close/open/read without waiting for a specific data type (single response read).</summary>
    private byte[] ReadEndpointOnce(ReadOnlySpan<byte> endpoint)
    {
        lock (_ioLock)
        {
            SendCommand(LinkHubProtocol.Commands.CloseEndpoint, endpoint);
            SendCommand(LinkHubProtocol.Commands.OpenEndpoint, endpoint);
            var response = SendCommand(LinkHubProtocol.Commands.Read);
            SendCommand(LinkHubProtocol.Commands.CloseEndpoint, endpoint);
            return response;
        }
    }

    public void Dispose()
    {
        if (_stream is not null && _inSoftwareMode)
        {
            try
            {
                EnterHardwareMode();
            }
            catch
            {
                // Best effort: the hub also recovers to hardware defaults on its own power cycle.
            }
        }

        _stream?.Dispose();
        _stream = null;
    }

    private void LoadSubDevices()
    {
        byte[] first;
        byte[]? continuation = null;

        lock (_ioLock)
        {
            if (!_supportsAdditionalSubDevices)
            {
                first = ReadEndpoint(LinkHubProtocol.Endpoints.GetSubDevices, LinkHubProtocol.DataTypes.SubDevices);
            }
            else
            {
                SendCommand(LinkHubProtocol.Commands.CloseEndpoint, LinkHubProtocol.Endpoints.GetSubDevices);
                SendCommand(LinkHubProtocol.Commands.OpenEndpoint, LinkHubProtocol.Endpoints.GetSubDevices);
                first = SendCommand(LinkHubProtocol.Commands.Read, waitForDataType: LinkHubProtocol.DataTypes.SubDevices);
                continuation = SendCommand(LinkHubProtocol.Commands.Read);
                SendCommand(LinkHubProtocol.Commands.CloseEndpoint, LinkHubProtocol.Endpoints.GetSubDevices);
            }
        }

        var previous = ChannelSignature();
        _channels = LinkHubParser.ParseSubDevices(first, continuation ?? default)
            .Select(d => new LinkChannel(d.Channel, d.Id, d.Model, d.Variant, LinkDeviceCatalog.Find(d.Model, d.Variant)))
            .ToList();

        if (previous.Length > 0 && previous != ChannelSignature())
        {
            _colorReady = false; // chain changed — LED map and color endpoint must be rebuilt
        }
    }

    /// <summary>Stable fingerprint of the enumerated chain, for change detection across re-enumerations.</summary>
    public string ChannelSignature() =>
        string.Join("|", _channels.Select(c => $"{c.Channel}:{c.Id}:{c.Model:X2}"));

    /// <summary>
    /// Diagnostic: the hub's own per-channel LED data, read through the color handle the way
    /// OpenLinkHub's getLedDeviceTypes does — command codes from endpoint 0x1E, LED counts
    /// from endpoint 0x1D. Returns the raw payloads (offsets are firmware-defined).
    /// </summary>
    public (byte[] CommandCodes, byte[] LedCounts) ReadLedDeviceInfo()
    {
        lock (_ioLock)
        {
            return (
                ReadViaColorHandle(0x1E, LinkHubProtocol.DataTypes.LedRegistry),
                ReadViaColorHandle(0x1D, LinkHubProtocol.DataTypes.LedCounts));
        }
    }

    private List<int> _lastUnenrolled = [];
    private string? _pendingRegistryPlan;
    private long _registryWriteNotBeforeTicks;
    private long? _pulseRetryAtTicks;

    /// <summary>Floor between registry flash writes — the hub must never be hammered if a write doesn't stick.</summary>
    private const int RegistryWriteCooldownMs = 10 * 60_000;

    /// <summary>Retry interval after a failed LED power pulse (seen live: chronic error 0x07).</summary>
    private const int PulseRetryCooldownMs = 5 * 60_000;

    /// <summary>
    /// Reconciles the hub's LED registry (endpoint 0x1E) with the enumerated chain — WITHOUT
    /// fighting the hub. Live observation (2026-07-06): the hub maintains this registry
    /// itself as fans complete LED enrollment; entries appear and decay on their own.
    /// Force-writing entries for fans the hub cannot enroll never lit anything and risks
    /// clobbering the hub's own enrollment bookkeeping. So this only:
    ///  1. removes PHANTOM entries and repairs junk command codes (see LedRegistryPlanner) —
    ///     and only when TWO consecutive reads agree on the same plan: a single disagreeing
    ///     read has historically been a misparsed foreign packet, and flash-writing one
    ///     shredded the hub's own enrollment (all Corsair fans dark, 2026-08),
    ///  2. pulses LED power when the set of unenrolled LED-capable fans changes (retrying on
    ///     a cooldown if the pulse itself fails), giving the hub a fresh chance to enroll,
    ///  3. flags registry drift so the color slots (built from the registry) get rebuilt.
    /// Returns true when colors must be re-applied.
    /// </summary>
    public bool SyncLedRegistry(Action<string>? log = null)
    {
        // whole operation under the I/O lock: an animation frame from another thread can land
        // between operations, never between this one's commands (interleaving corrupts the hub's state)
        lock (_ioLock)
        {
            if (_channels.Count == 0)
            {
                return false;
            }

            var current = ReadLedRegistry();
            var ledCodes = _channels
                .Where(c => c.Info is { LedCount: > 0 })
                .ToDictionary(c => c.Channel, c => c.Info!.LedCommandCode);

            var mustReapply = false;
            var pulsed = false;

            var plan = LedRegistryPlanner.Compute(current, ledCodes);
            if (plan is null)
            {
                _pendingRegistryPlan = null;
            }
            else if (plan.Signature != _pendingRegistryPlan)
            {
                _pendingRegistryPlan = plan.Signature;
                log?.Invoke($"hub {SerialNumber[..8]}… LED registry looks stale (phantom ch[{string.Join(",", plan.Phantoms)}], "
                    + $"code repairs ch[{string.Join(",", plan.CodeRepairs)}]) — rewriting if the next check agrees");
            }
            else if (Environment.TickCount64 < _registryWriteNotBeforeTicks)
            {
                log?.Invoke($"hub {SerialNumber[..8]}… LED registry rewrite confirmed but inside the write cooldown — skipped");
            }
            else
            {
                log?.Invoke($"hub {SerialNumber[..8]}… rewriting LED registry to [{Describe(plan.Target)}] "
                    + $"(dropping phantom ch[{string.Join(",", plan.Phantoms)}], repairing codes on ch[{string.Join(",", plan.CodeRepairs)}])");
                _registryWriteNotBeforeTicks = Environment.TickCount64 + RegistryWriteCooldownMs;
                _pendingRegistryPlan = null;
                WriteLedRegistryEntries(plan.Target); // throws on failure → flash untouched, sync aborts
                current = plan.Target;
                mustReapply = true;

                try
                {
                    PulseLedPower();
                    pulsed = true;
                }
                catch (LinkHubException ex)
                {
                    _pulseRetryAtTicks = Environment.TickCount64 + PulseRetryCooldownMs;
                    log?.Invoke($"hub {SerialNumber[..8]}… LED power pulse after the registry write failed: {ex.Message} "
                        + $"— colors still re-apply; pulse retries in ~{PulseRetryCooldownMs / 60_000} min");
                }
            }

            var unenrolled = ledCodes.Keys.Where(ch => !current.ContainsKey(ch)).OrderBy(ch => ch).ToList();
            if (unenrolled.Count == 0)
            {
                _lastUnenrolled = [];
                _pulseRetryAtTicks = null;
            }
            else if (pulsed)
            {
                _lastUnenrolled = unenrolled; // the write's pulse already nudged enrollment this pass
            }
            else if (!unenrolled.SequenceEqual(_lastUnenrolled)
                || (_pulseRetryAtTicks is { } retryAt && Environment.TickCount64 >= retryAt))
            {
                // pulse once per change of the unenrolled set — not every rescan, a pulse visibly
                // blinks the chain. But a FAILED pulse must retry on the cooldown: latching the
                // set on failure left unenrolled fans without their nudge for weeks (2026-08)
                log?.Invoke($"hub {SerialNumber[..8]}… has not LED-enrolled ch{string.Join(", ch", unenrolled)} "
                    + "— pulsing LED power so it retries");
                try
                {
                    PulseLedPower();
                    _lastUnenrolled = unenrolled;
                    _pulseRetryAtTicks = null;
                    mustReapply = true;
                }
                catch (LinkHubException ex)
                {
                    _pulseRetryAtTicks = Environment.TickCount64 + PulseRetryCooldownMs;
                    log?.Invoke($"hub {SerialNumber[..8]}… LED power pulse failed: {ex.Message} "
                        + $"— retrying in ~{PulseRetryCooldownMs / 60_000} min");
                }
            }

            // the hub enrolled or dropped fans on its own — the color slots no longer match
            if (!mustReapply && _colorReady
                && !_ledCounts.Keys.OrderBy(k => k).SequenceEqual(current.Keys.OrderBy(k => k)))
            {
                log?.Invoke($"hub {SerialNumber[..8]}… LED registry changed on its own: now [{Describe(current)}] "
                    + "— rebuilding color slots");
                _colorReady = false;
                mustReapply = true;
            }

            return mustReapply;

            static string Describe(IReadOnlyDictionary<int, byte> registry) =>
                string.Join(", ", registry.OrderBy(kv => kv.Key).Select(kv => $"ch{kv.Key}=0x{kv.Value:X2}"));
        }
    }

    /// <summary>Chains carry at most 24 devices (two-packet enumeration, fw 2.5+) — larger slot counts are garbage.</summary>
    private const int MaxRegistrySlots = 24;

    /// <summary>The hub's current persisted LED registry (channel → LED command code).</summary>
    public IReadOnlyDictionary<int, byte> ReadLedRegistry()
    {
        lock (_ioLock)
        {
            var packet = ReadViaColorHandle(0x1E, LinkHubProtocol.DataTypes.LedRegistry);
            int slots = packet[6];
            if (slots > MaxRegistrySlots)
            {
                throw new LinkHubException(
                    $"LED registry read reports {slots} slots (chain max {MaxRegistrySlots}) — discarded as garbage");
            }

            return LinkHubParser.ParseLedRegistry(packet);
        }
    }

    /// <summary>
    /// Writes an EXPLICIT LED registry (diagnostics: registry-variant experiments). Channels
    /// absent from <paramref name="entries"/> get an empty slot. Persists in hub flash until
    /// rewritten.
    /// </summary>
    public void WriteLedRegistry(IReadOnlyDictionary<int, byte> entries)
    {
        WriteLedRegistryEntries(entries);
        PulseLedPower();
    }

    /// <summary>The registry block alone — callers own the follow-up LED power pulse.</summary>
    private void WriteLedRegistryEntries(IReadOnlyDictionary<int, byte> entries)
    {
        var maxChannel = Math.Max(
            _channels.Count == 0 ? 0 : _channels.Max(c => c.Channel),
            entries.Keys.DefaultIfEmpty(0).Max());

        lock (_ioLock)
        {
            WriteEndpoint(
                [0x1E],
                LinkHubProtocol.DataTypes.LedRegistry,
                LinkHubPackets.CreateLedRegistryData(maxChannel, entries));
            Thread.Sleep(100); // hub settle time before any follow-up command (reference behaviour)
        }

        _colorReady = false;
    }

    /// <summary>
    /// Forces the next color write to rebuild the whole color path: registry read, endpoint
    /// re-open, black reset frame + 40 ms. A chain device that renegotiated its hub link
    /// (seen after a link blip, 2026-08-29) keeps ACK-ing re-streamed frames without
    /// painting them — only this init sequence makes it accept color again.
    /// </summary>
    public void InvalidateColorPath()
    {
        // whole operation under the I/O lock: an animation frame from another thread can land
        // between operations, never between this one's commands (interleaving corrupts the hub's state)
        lock (_ioLock)
        {
            _colorReady = false;
            _colorAttached = false;
        }
    }

    /// <summary>
    /// Pulses chain LED power (0x15 0x01) so the hub re-registers its LED devices. Used when a
    /// fan's link comes alive mid-session (physical reseat) — colors must be re-applied after.
    /// </summary>
    public void PulseLedPower()
    {
        lock (_ioLock)
        {
            SendCommand(LinkHubProtocol.Commands.ResetLedPower);
        }

        _colorReady = false; // the color endpoint must be rebuilt before the next write
    }

    private byte[] ReadViaColorHandle(byte endpoint, ReadOnlySpan<byte> dataType)
    {
        try
        {
            return ReadViaColorHandleCore(endpoint, dataType);
        }
        catch (LinkHubException ex) when (ex.IsIncorrectMode && _inSoftwareMode)
        {
            RecoverSoftwareMode();
            return ReadViaColorHandleCore(endpoint, dataType);
        }
    }

    private byte[] ReadViaColorHandleCore(byte endpoint, ReadOnlySpan<byte> dataType)
    {
        // this REPURPOSES the color handle (0) and closes it afterwards — the endpoint must
        // be re-attached before the next color write (this is why every 30 s registry check
        // used to make the following color change fail its first attempt); the slot map
        // itself stays valid
        _colorAttached = false;

        // open (0x0d 0x00 + endpoint) → read (0x08 0x00) → close (0x05 0x01); responses to
        // open/close are best-effort on fw 3.10, like the color endpoint itself
        try
        {
            SendCommand(LinkHubProtocol.Commands.OpenColorEndpoint, [endpoint]);
        }
        catch (LinkHubException)
        {
        }

        try
        {
            // the data-type wait both validates the response and consumes any stale queued
            // packet: an unvalidated read here parsed foreign packets as the LED registry,
            // and writing those parses back to flash destroyed the hub's own enrollment
            // (all Corsair fans dark, 2026-08)
            return SendCommand([0x08, 0x00], waitForDataType: dataType);
        }
        finally
        {
            try
            {
                SendCommand([0x05, 0x01]);
            }
            catch (LinkHubException)
            {
            }
        }
    }

    private byte[] ReadEndpoint(ReadOnlySpan<byte> endpoint, ReadOnlySpan<byte> dataType)
    {
        try
        {
            return ReadEndpointCore(endpoint, dataType);
        }
        catch (LinkHubException ex) when (ex.IsIncorrectMode && _inSoftwareMode)
        {
            RecoverSoftwareMode();
            return ReadEndpointCore(endpoint, dataType);
        }
    }

    private byte[] ReadEndpointCore(ReadOnlySpan<byte> endpoint, ReadOnlySpan<byte> dataType)
    {
        lock (_ioLock)
        {
            SendCommand(LinkHubProtocol.Commands.CloseEndpoint, endpoint);
            SendCommand(LinkHubProtocol.Commands.OpenEndpoint, endpoint);
            var response = SendCommand(LinkHubProtocol.Commands.Read, waitForDataType: dataType);
            SendCommand(LinkHubProtocol.Commands.CloseEndpoint, endpoint);
            return response;
        }
    }

    private void WriteEndpoint(ReadOnlySpan<byte> endpoint, ReadOnlySpan<byte> dataType, ReadOnlySpan<byte> data)
    {
        try
        {
            WriteEndpointCore(endpoint, dataType, data);
        }
        catch (LinkHubException ex) when (ex.IsIncorrectMode && _inSoftwareMode)
        {
            RecoverSoftwareMode();
            WriteEndpointCore(endpoint, dataType, data);
        }
    }

    private void WriteEndpointCore(ReadOnlySpan<byte> endpoint, ReadOnlySpan<byte> dataType, ReadOnlySpan<byte> data)
    {
        var writeData = LinkHubPackets.CreateWriteData(dataType, data);

        lock (_ioLock)
        {
            SendCommand(LinkHubProtocol.Commands.CloseEndpoint, endpoint);
            SendCommand(LinkHubProtocol.Commands.OpenEndpoint, endpoint);
            SendCommand(LinkHubProtocol.Commands.Write, writeData);
            SendCommand(LinkHubProtocol.Commands.CloseEndpoint, endpoint);
        }
    }

    /// <summary>
    /// The hub occasionally answers 0x03 to endpoint traffic even though this session put it in
    /// software mode — seen live right after a mode change and when another process touched the
    /// hub. Reference behaviour (FanControl.CorsairLink) is to re-enter software mode and go
    /// again; we retry the failed endpoint operation once after re-entering.
    /// </summary>
    private void RecoverSoftwareMode()
    {
        _trace?.Invoke($"hub {SerialNumber[..Math.Min(8, SerialNumber.Length)]}: 0x03 while in software mode — re-entering and retrying once");
        EnterSoftwareMode();
    }

    private byte[] SendCommand(ReadOnlySpan<byte> command, ReadOnlySpan<byte> data = default, ReadOnlySpan<byte> waitForDataType = default)
    {
        var stream = _stream ?? throw new InvalidOperationException("Hub session is not open.");
        var packet = LinkHubPackets.CreateCommandPacket(command, data);
        var response = new byte[LinkHubProtocol.PacketSize];

        lock (_ioLock)
        {
            DrainPendingReports(stream);

            Trace("WRITE", packet);
            stream.Write(packet, 0, packet.Length);
            ReadPacket(stream, response);
            Trace("READ ", response);

            var errorCode = response[4];
            if (errorCode != LinkHubProtocol.ResponseStatus.Ok)
            {
                throw new LinkHubException(
                    $"Hub returned error 0x{errorCode:X2} for command {Convert.ToHexString(command)}"
                    + (errorCode == LinkHubProtocol.ResponseStatus.IncorrectModeError ? " (incorrect device mode)" : ""),
                    errorCode);
            }

            if (waitForDataType.Length == 2)
            {
                var deadline = Environment.TickCount64 + WaitForDataTypeTimeoutMs;
                while (!response.AsSpan(5, 2).SequenceEqual(waitForDataType))
                {
                    if (Environment.TickCount64 > deadline)
                    {
                        throw new LinkHubException(
                            $"Timed out waiting for data type {Convert.ToHexString(waitForDataType)} from the hub.");
                    }

                    ReadPacket(stream, response);
                    Trace("READ ", response);
                }
            }

            return response.AsSpan(1).ToArray();
        }
    }

    /// <summary>A HID stream returns exactly one input report per Read call — one call is the whole packet.</summary>
    private static void ReadPacket(HidStream stream, byte[] buffer)
    {
#pragma warning disable CA2022 // inexact read is the correct unit for HID report streams
        _ = stream.Read(buffer, 0, buffer.Length);
#pragma warning restore CA2022
    }

    /// <summary>Discards queued input reports so the next read matches the next write (reference behaviour).</summary>
    private static void DrainPendingReports(HidStream stream)
    {
        var originalTimeout = stream.ReadTimeout;
        stream.ReadTimeout = 1;
        try
        {
            // Bounded by a total deadline and an iteration cap: a continuously-streaming or
            // malicious device would otherwise never let the 1 ms read time out, wedging the
            // single control-tick thread and defeating the 100%-on-error thermal fail-safe
            // (SecurityStack audit 2026-12-12, #148). A real queue drains well within these.
            const int budgetMs = 100;
            const int maxReports = 1024;
            var deadline = Environment.TickCount64 + budgetMs;
            for (var i = 0; i < maxReports && Environment.TickCount64 <= deadline; i++)
            {
                _ = stream.Read();
            }
        }
        catch (TimeoutException)
        {
            // queue is empty
        }
        finally
        {
            stream.ReadTimeout = originalTimeout;
        }
    }

    private void Trace(string direction, byte[] buffer)
    {
        if (_trace is null)
        {
            return;
        }

        var significant = buffer.AsSpan(0, Math.Min(buffer.Length, 48));
        _trace($"{direction} {SerialNumber[..Math.Min(8, SerialNumber.Length)]}: {Convert.ToHexString(significant)}...");
    }
}
