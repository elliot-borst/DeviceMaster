using System.Collections.Concurrent;
using DeviceMaster.Core.Devices;
using DeviceMaster.Core.Discovery;
using DeviceMaster.Devices.CorsairLink;

namespace DeviceMaster.Control;

/// <summary>
/// #184: carries out <see cref="HubColorRecoveryPolicy"/> for the control loops. Colour writes report
/// here from any thread (the rainbow animator's frames, the loop's static colour); an escalation step
/// is queued, and the loop that owns the hub list carries it out on its own thread
/// (<see cref="TakePending"/>): it closes the session (the hub falls back to hardware mode, which is
/// safe) and lets rediscovery reopen it with the full init. A USB power cycle runs on a background
/// task, so the fan-duty tick never waits for it, and rediscovery skips the hub until it is done.
/// </summary>
public sealed class HubColorRecovery
{
    /// <summary>How long the hub stays unopened after its USB cycle, so it can re-enumerate first.</summary>
    private const int PowerCycleSettleMs = 3_000;

    private readonly object _gate = new();
    private readonly HubColorRecoveryPolicy _policy;
    private readonly Action<string>? _log;
    private readonly ConcurrentQueue<(string Serial, HubColorRecoveryStep Step)> _pending = new();
    private readonly ConcurrentDictionary<string, byte> _cycling = new(StringComparer.OrdinalIgnoreCase);

    public HubColorRecovery(Action<string>? log, HubColorRecoveryPolicy? policy = null)
    {
        _log = log;
        _policy = policy ?? new HubColorRecoveryPolicy();
    }

    /// <summary>
    /// One failed colour write on <paramref name="hub"/>. <paramref name="source"/> prefixes the log
    /// ("rainbow", "RGB"). Returns the failures counted since the hub's colour path last worked (0 when
    /// this failure is not one a reopen or power cycle could fix, and so is not counted).
    /// </summary>
    public int NoteFailure(LinkHub hub, Exception ex, string source)
    {
        if (!HubColorRecoveryPolicy.IsStuckHubFailure(ex))
        {
            return 0;
        }

        HubColorRecoveryDecision decision;
        lock (_gate)
        {
            decision = _policy.NoteFailure(hub.SerialNumber, Environment.TickCount64);
        }

        var name = $"{source}: hub {Short(hub.SerialNumber)}… stuck ({decision.Failures} failures)";
        switch (decision.Step)
        {
            case HubColorRecoveryStep.ReopenSession:
                _log?.Invoke($"{name} — reopening the session");
                _pending.Enqueue((hub.SerialNumber, decision.Step));
                break;
            case HubColorRecoveryStep.PowerCycleUsb:
                _log?.Invoke($"{name} — power-cycling its USB port");
                _pending.Enqueue((hub.SerialNumber, decision.Step));
                break;
            case HubColorRecoveryStep.GiveUp:
                _log?.Invoke($"{name} — still failing after its USB power cycles; "
                    + "retrying quietly (replug the hub or restart the PC if its lights stay off)");
                break;
        }

        return decision.Failures;
    }

    /// <summary>A colour write on <paramref name="hub"/> worked: its escalation starts over.</summary>
    public void NoteSuccess(LinkHub hub)
    {
        lock (_gate)
        {
            _policy.NoteSuccess(hub.SerialNumber);
        }
    }

    /// <summary>Escalation steps waiting for the owning loop (drained; call from the loop's thread).</summary>
    public List<(string Serial, HubColorRecoveryStep Step)> TakePending()
    {
        var steps = new List<(string, HubColorRecoveryStep)>();
        while (_pending.TryDequeue(out var step))
        {
            steps.Add(step);
        }

        return steps;
    }

    /// <summary>True while the hub at this HID path is being power-cycled (do not reopen it yet).</summary>
    public bool IsPowerCycling(string devicePath) => _cycling.ContainsKey(devicePath);

    /// <summary>
    /// Power-cycles the USB connection of the (already closed) hub at <paramref name="devicePath"/> on a
    /// background task. Windows: its port on the parent hub, falling back to a restart of its USB device
    /// node; Linux: the sysfs authorized toggle. Only ever a device the registry identifies as a Link hub.
    /// </summary>
    public void PowerCycleInBackground(string serial, string devicePath)
    {
        if (!_cycling.TryAdd(devicePath, 0))
        {
            return; // already on it
        }

        _ = Task.Run(async () =>
        {
            try
            {
                PowerCycle(serial, devicePath);
                await Task.Delay(PowerCycleSettleMs).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log?.Invoke($"hub {Short(serial)}… USB power cycle failed: {ex.Message}");
            }
            finally
            {
                _cycling.TryRemove(devicePath, out _);
            }
        });
    }

    private void PowerCycle(string serial, string devicePath)
    {
        var hub = $"hub {Short(serial)}…";
        if (OperatingSystem.IsWindows())
        {
            var node = UsbHubPorts.UsbDeviceNodeOf(devicePath);
            if (node is null || !UsbId.TryFromPnpInstanceId(node, out var id) || !IsLinkHub(id))
            {
                _log?.Invoke($"{hub} USB power cycle skipped: its USB device node ({node ?? "not found"}) is not an identified Link hub");
                return;
            }

            try
            {
                var (parent, port) = UsbHubPorts.CycleDevicePort(node);
                _log?.Invoke($"{hub} USB port {port} of {parent} power-cycled — rediscovery reopens the hub");
                return;
            }
            catch (Exception ex)
            {
                _log?.Invoke($"{hub} USB port cycle failed ({ex.Message}) — restarting its USB device node {node} instead");
            }

            UsbDeviceRestarter.Restart(node);
            _log?.Invoke($"{hub} USB device node {node} restarted — rediscovery reopens the hub");
        }
        else
        {
            var dir = LinuxUsbRestarter.ResolveUsbDeviceDir(devicePath);
            if (dir is null || LinuxUsbRestarter.TryReadUsbId(dir) is not { } id || !IsLinkHub(id))
            {
                _log?.Invoke($"{hub} USB power cycle skipped: its USB device ({dir ?? "not found"}) is not an identified Link hub");
                return;
            }

            _log?.Invoke($"{hub} replugging USB device {Path.GetFileName(dir)} in software (sysfs authorized toggle)");
            LinuxUsbRestarter.Reauthorize(dir);
            _log?.Invoke($"{hub} USB device {Path.GetFileName(dir)} replugged — rediscovery reopens the hub");
        }
    }

    /// <summary>The safety gate for a power cycle: a writable device the registry calls a Link hub.</summary>
    public static bool IsLinkHub(UsbId id) =>
        KnownDeviceRegistry.Identify(id)?.Kind == DeviceKind.CorsairLinkHub && KnownDeviceRegistry.IsWriteAllowed(id);

    private static string Short(string serial) => serial[..Math.Min(8, serial.Length)];
}
