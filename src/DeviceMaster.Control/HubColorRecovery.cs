using System.Collections.Concurrent;
using System.ComponentModel;
using DeviceMaster.Core.Devices;
using DeviceMaster.Core.Discovery;
using DeviceMaster.Devices.CorsairLink;

namespace DeviceMaster.Control;

/// <summary>
/// #184: carries out <see cref="HubColorRecoveryPolicy"/> for the control loops. Colour writes report
/// here from any thread (the rainbow animator's frames, the loop's static colour); an escalation step
/// is queued together with the hub SESSION it was decided for, and the loop that owns the hub list
/// carries it out on its own thread (<see cref="TakePendingFor{T}"/>) — but only while that very
/// session is still open, so a stale step can never close a freshly reopened, healthy session. The
/// loop closes the session (the hub falls back to hardware mode, which is safe) and lets rediscovery
/// reopen it with the full init. A USB power cycle runs on a background task, so the fan-duty tick
/// never waits for it, and rediscovery skips the hub (by serial: on Linux it comes back as a new
/// hidraw node) until the cycle and its settle are over.
/// </summary>
public sealed class HubColorRecovery
{
    /// <summary>How long the hub stays unopened after its USB cycle, so it can re-enumerate first.</summary>
    private const int PowerCycleSettleMs = 3_000;

    private readonly object _gate = new();
    private readonly HubColorRecoveryPolicy _policy;
    private readonly Action<string>? _log;
    private readonly Func<long> _clock;
    private readonly ConcurrentQueue<(object Session, string Serial, HubColorRecoveryStep Step)> _pending = new();
    private readonly ConcurrentDictionary<object, byte> _closing = new(ReferenceEqualityComparer.Instance);
    private readonly ConcurrentDictionary<string, byte> _cycling = new(StringComparer.OrdinalIgnoreCase);
    private int _elevationWarned;

    public HubColorRecovery(Action<string>? log, HubColorRecoveryPolicy? policy = null, Func<long>? clock = null)
    {
        _log = log;
        _policy = policy ?? new HubColorRecoveryPolicy();
        _clock = clock ?? (static () => Environment.TickCount64);
    }

    /// <summary>
    /// One failed colour write on <paramref name="hub"/>. <paramref name="source"/> prefixes the log
    /// ("rainbow", "RGB"). Returns the failures counted since the hub's colour path last worked (0 when
    /// this failure is not one a reopen or power cycle could fix, and so is not counted).
    /// </summary>
    public int NoteFailure(LinkHub hub, Exception ex, string source) => NoteFailure(hub, hub.SerialNumber, ex, source);

    /// <summary>As <see cref="NoteFailure(LinkHub, Exception, string)"/>, for any session object (tests).</summary>
    public int NoteFailure(object session, string serial, Exception ex, string source)
    {
        if (!HubColorRecoveryPolicy.IsStuckHubFailure(ex))
        {
            return 0;
        }

        HubColorRecoveryDecision decision;
        lock (_gate)
        {
            decision = _policy.NoteFailure(serial, _clock());
        }

        var name = $"{source}: hub {Short(serial)}… stuck ({decision.Failures} failures)";
        switch (decision.Step)
        {
            case HubColorRecoveryStep.ReopenSession:
            case HubColorRecoveryStep.PowerCycleUsb:
                _log?.Invoke(decision.Step == HubColorRecoveryStep.ReopenSession
                    ? $"{name} — reopening the session"
                    : $"{name} — power-cycling its USB port");
                _closing[session] = 0; // the animator stops writing to it right away
                _pending.Enqueue((session, serial, decision.Step));
                break;
            case HubColorRecoveryStep.GiveUp:
                _log?.Invoke($"{name} — still failing after its USB power cycles; "
                    + "retrying quietly (replug the hub or restart the PC if its lights stay off)");
                break;
        }

        return decision.Failures;
    }

    /// <summary>A colour write on <paramref name="hub"/> worked: its escalation starts over.</summary>
    public void NoteSuccess(LinkHub hub) => NoteSuccess(hub.SerialNumber);

    public void NoteSuccess(string serial)
    {
        lock (_gate)
        {
            _policy.NoteSuccess(serial);
        }
    }

    /// <summary>
    /// True while a step is queued to close this session: the rainbow animator leaves it alone, so the
    /// loop's close never waits on the hub's I/O lock behind a frame.
    /// </summary>
    public bool IsClosing(object session) => _closing.ContainsKey(session);

    /// <summary>
    /// Drains the queued steps (call from the loop's thread) and returns those whose session is still in
    /// <paramref name="open"/>, compared by reference — one per session, the strongest. Steps for a
    /// session that is already gone are dropped; a power cycle dropped that way is reported as not run.
    /// </summary>
    public List<(T Session, HubColorRecoveryStep Step)> TakePendingFor<T>(IReadOnlyCollection<T> open)
        where T : class
    {
        var result = new List<(T Session, HubColorRecoveryStep Step)>();
        while (_pending.TryDequeue(out var item))
        {
            var live = open.FirstOrDefault(s => ReferenceEquals(s, item.Session));
            if (live is null)
            {
                _closing.TryRemove(item.Session, out _);
                if (item.Step == HubColorRecoveryStep.PowerCycleUsb)
                {
                    NotePowerCycleResult(item.Serial, ran: false);
                }

                continue;
            }

            var existing = result.FindIndex(r => ReferenceEquals(r.Session, live));
            if (existing < 0)
            {
                result.Add((live, item.Step));
            }
            else if (item.Step > result[existing].Step)
            {
                if (result[existing].Step == HubColorRecoveryStep.PowerCycleUsb)
                {
                    NotePowerCycleResult(item.Serial, ran: false);
                }

                result[existing] = (live, item.Step);
            }
            else if (item.Step == HubColorRecoveryStep.PowerCycleUsb)
            {
                NotePowerCycleResult(item.Serial, ran: false); // a duplicate cycle for the same session
            }
        }

        return result;
    }

    /// <summary>The loop has closed <paramref name="session"/> (call after its Dispose).</summary>
    public void Closed(object session) => _closing.TryRemove(session, out _);

    /// <summary>True while any hub is being power-cycled (lets rediscovery skip reading serials).</summary>
    public bool AnyPowerCycling => !_cycling.IsEmpty;

    /// <summary>True while the hub with this serial is being power-cycled (do not reopen it yet).</summary>
    public bool IsPowerCycling(string serial) => _cycling.ContainsKey(serial);

    /// <summary>
    /// Checks, on the caller's thread and before the session is closed, that a power cycle of the hub at
    /// <paramref name="devicePath"/> can run at all. When it cannot, the outcome is reported to the
    /// policy (not charged) and the caller should treat the step as a reopen.
    /// </summary>
    public bool CanPowerCycle(string serial, string devicePath)
    {
        string? reason = null;
        if (_cycling.ContainsKey(serial))
        {
            reason = "a power cycle is already running";
        }
        else if (!Environment.IsPrivilegedProcess)
        {
            WarnElevationOnce();
            reason = "DeviceMaster is not elevated";
        }
        else if (ResolveTarget(devicePath, out var target) is { } refused)
        {
            reason = refused;
        }
        else if (target is null)
        {
            reason = "its USB device was not found";
        }

        if (reason is null)
        {
            return true;
        }

        _log?.Invoke($"hub {Short(serial)}… USB power cycle skipped: {reason} — reopening the session instead");
        NotePowerCycleResult(serial, ran: false);
        return false;
    }

    /// <summary>
    /// Power-cycles the USB connection of the (already closed) hub on a background task and reports the
    /// outcome to the policy. Windows: its port on the parent hub, falling back to a restart of its USB
    /// device node; Linux: the sysfs authorized toggle. Only ever a device the registry calls a Link hub.
    /// </summary>
    public void PowerCycleInBackground(string serial, string devicePath)
    {
        if (!_cycling.TryAdd(serial, 0))
        {
            NotePowerCycleResult(serial, ran: false);
            return;
        }

        _ = Task.Run(async () =>
        {
            var ran = false;
            try
            {
                ran = PowerCycle(serial, devicePath);
                if (ran)
                {
                    await Task.Delay(PowerCycleSettleMs).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                if (IsAccessDenied(ex))
                {
                    WarnElevationOnce();
                }

                _log?.Invoke($"hub {Short(serial)}… USB power cycle failed: {ex.Message}");
            }
            finally
            {
                NotePowerCycleResult(serial, ran);
                _cycling.TryRemove(serial, out _);
            }
        });
    }

    private void NotePowerCycleResult(string serial, bool ran)
    {
        lock (_gate)
        {
            _policy.NotePowerCycleResult(serial, _clock(), ran);
        }
    }

    /// <summary>Returns true when a cycle ran; false when it was refused (logged).</summary>
    private bool PowerCycle(string serial, string devicePath)
    {
        var hub = $"hub {Short(serial)}…";
        var refused = ResolveTarget(devicePath, out var target);
        if (refused is not null || target is null)
        {
            _log?.Invoke($"{hub} USB power cycle skipped: {refused ?? "its USB device was not found"}");
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                var (parent, port) = UsbHubPorts.CycleDevicePort(target);
                _log?.Invoke($"{hub} USB port {port} of {parent} power-cycled — rediscovery reopens the hub");
                return true;
            }
            catch (Exception ex)
            {
                _log?.Invoke($"{hub} USB port cycle failed ({ex.Message}) — restarting its USB device node {target} instead");
            }

            UsbDeviceRestarter.Restart(target);
            _log?.Invoke($"{hub} USB device node {target} restarted — rediscovery reopens the hub");
            return true;
        }

        _log?.Invoke($"{hub} replugging USB device {Path.GetFileName(target)} in software (sysfs authorized toggle)");
        LinuxUsbRestarter.Reauthorize(target);
        _log?.Invoke($"{hub} USB device {Path.GetFileName(target)} replugged — rediscovery reopens the hub");
        return true;
    }

    /// <summary>
    /// The hub's whole USB device (Windows: its USB device node; Linux: its sysfs device dir). Returns a
    /// refusal reason when the resolved device is not one the registry calls a Link hub.
    /// </summary>
    private static string? ResolveTarget(string devicePath, out string? target)
    {
        if (OperatingSystem.IsWindows())
        {
            target = UsbHubPorts.UsbDeviceNodeOf(devicePath);
            return target is not null && (!UsbId.TryFromPnpInstanceId(target, out var id) || !IsLinkHub(id))
                ? $"its USB device node {target} is not an identified Link hub"
                : null;
        }

        target = LinuxUsbRestarter.ResolveUsbDeviceDir(devicePath);
        return target is not null && (LinuxUsbRestarter.TryReadUsbId(target) is not { } linuxId || !IsLinkHub(linuxId))
            ? $"its USB device {Path.GetFileName(target)} is not an identified Link hub"
            : null;
    }

    private void WarnElevationOnce()
    {
        if (Interlocked.Exchange(ref _elevationWarned, 1) == 0)
        {
            _log?.Invoke("Link hub USB power cycles need DeviceMaster to run elevated (root on Linux); "
                + "stuck hubs only get their session reopened until then");
        }
    }

    private static bool IsAccessDenied(Exception ex) =>
        ex is UnauthorizedAccessException || ex is Win32Exception { NativeErrorCode: 5 };

    /// <summary>The safety gate for a power cycle: a writable device the registry calls a Link hub.</summary>
    public static bool IsLinkHub(UsbId id) =>
        KnownDeviceRegistry.Identify(id)?.Kind == DeviceKind.CorsairLinkHub && KnownDeviceRegistry.IsWriteAllowed(id);

    private static string Short(string serial) => serial[..Math.Min(8, serial.Length)];
}
