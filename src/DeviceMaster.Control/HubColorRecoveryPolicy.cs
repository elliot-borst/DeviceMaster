using DeviceMaster.Devices.CorsairLink;

namespace DeviceMaster.Control;

/// <summary>What to do about a Link hub whose colour path keeps failing.</summary>
public enum HubColorRecoveryStep
{
    /// <summary>Keep retrying quietly.</summary>
    None,

    /// <summary>Close the hub session and open it again (software mode, colour endpoint, reset frame).</summary>
    ReopenSession,

    /// <summary>Close the session and power-cycle the hub's own USB connection.</summary>
    PowerCycleUsb,

    /// <summary>Every allowed power cycle has been spent: say so once, then keep retrying quietly.</summary>
    GiveUp,
}

/// <summary>A decision, with the failures counted since the hub's colour path last worked.</summary>
public readonly record struct HubColorRecoveryDecision(HubColorRecoveryStep Step, int Failures);

/// <summary>
/// #184: escalation for a Link hub that keeps refusing colour writes. Seen live after an installer
/// force-closed the app mid-animation: the hub answered every reset frame with error 0x07 for good,
/// while fan duties still went through. Retrying the same frame never healed it, so after
/// <c>failuresPerStep</c> consecutive failures this escalates: reopen the session (up to
/// <c>reopensBeforePowerCycle</c> times), then power-cycle the hub's USB port, at most once per
/// <c>powerCycleCooldownMs</c> and <c>maxPowerCycles</c> times in a row, then give up (quiet
/// retries go on). One success resets the escalation; the power-cycle cooldown survives it.
/// The caller reports each power cycle's outcome (<see cref="NotePowerCycleResult"/>): only a cycle
/// that actually ran is charged to the cooldown and the count; one that could not run (not elevated,
/// not an identified Link hub) is offered again after <c>failedCycleRetryMs</c>, so the hub is never
/// closed every few seconds for a cycle that cannot happen. No new step is decided while a cycle is
/// in flight. Pure and clock-injected so the thresholds have tests; not thread-safe (callers lock).
/// </summary>
public sealed class HubColorRecoveryPolicy
{
    public const int DefaultFailuresPerStep = 5;
    public const int DefaultReopensBeforePowerCycle = 2;
    public const long DefaultPowerCycleCooldownMs = 10 * 60_000;
    public const int DefaultMaxPowerCycles = 3;
    public const long DefaultFailedCycleRetryMs = 5 * 60_000;

    private readonly int _failuresPerStep;
    private readonly int _reopensBeforePowerCycle;
    private readonly long _powerCycleCooldownMs;
    private readonly int _maxPowerCycles;
    private readonly long _failedCycleRetryMs;
    private readonly Dictionary<string, State> _hubs = new(StringComparer.OrdinalIgnoreCase);

    private sealed class State
    {
        public int Failures;       // since the colour path last worked
        public int SinceLastStep;  // failures since the last escalation step (a step needs a fresh burst)
        public int Reopens;
        public int PowerCycles;
        public long? LastPowerCycleAt;  // last cycle that actually ran
        public long NextCycleAttemptAt; // after a cycle that could not run
        public bool CyclePending;       // decided, outcome not reported yet
        public bool GaveUp;
    }

    public HubColorRecoveryPolicy(
        int failuresPerStep = DefaultFailuresPerStep,
        int reopensBeforePowerCycle = DefaultReopensBeforePowerCycle,
        long powerCycleCooldownMs = DefaultPowerCycleCooldownMs,
        int maxPowerCycles = DefaultMaxPowerCycles,
        long failedCycleRetryMs = DefaultFailedCycleRetryMs)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(failuresPerStep, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(reopensBeforePowerCycle);
        ArgumentOutOfRangeException.ThrowIfNegative(powerCycleCooldownMs);
        ArgumentOutOfRangeException.ThrowIfNegative(maxPowerCycles);
        ArgumentOutOfRangeException.ThrowIfNegative(failedCycleRetryMs);
        _failuresPerStep = failuresPerStep;
        _reopensBeforePowerCycle = reopensBeforePowerCycle;
        _powerCycleCooldownMs = powerCycleCooldownMs;
        _maxPowerCycles = maxPowerCycles;
        _failedCycleRetryMs = failedCycleRetryMs;
    }

    /// <summary>
    /// A failure that points at a stuck hub: an error status from the hub itself, or a missed reply.
    /// Not counted: a chain with no RGB devices, a session closed under the writer, and the like —
    /// reopening or power-cycling the hub cannot fix those.
    /// </summary>
    public static bool IsStuckHubFailure(Exception ex) =>
        ex is LinkHubException { ErrorCode: not null } || ControlLoop.IsTransientTimeout(ex);

    /// <summary>Records one failed colour write for the hub and says what to do now.</summary>
    public HubColorRecoveryDecision NoteFailure(string hub, long nowMs)
    {
        if (!_hubs.TryGetValue(hub, out var s))
        {
            _hubs[hub] = s = new State();
        }

        s.Failures++;
        if (++s.SinceLastStep < _failuresPerStep)
        {
            return new(HubColorRecoveryStep.None, s.Failures);
        }

        s.SinceLastStep = 0;
        if (s.Reopens < _reopensBeforePowerCycle)
        {
            s.Reopens++;
            return new(HubColorRecoveryStep.ReopenSession, s.Failures);
        }

        if (s.PowerCycles >= _maxPowerCycles)
        {
            var first = !s.GaveUp;
            s.GaveUp = true;
            return new(first ? HubColorRecoveryStep.GiveUp : HubColorRecoveryStep.None, s.Failures);
        }

        if (s.CyclePending
            || (s.LastPowerCycleAt is { } last && nowMs - last < _powerCycleCooldownMs)
            || nowMs < s.NextCycleAttemptAt)
        {
            return new(HubColorRecoveryStep.None, s.Failures); // back off: quiet retrying
        }

        s.CyclePending = true;
        return new(HubColorRecoveryStep.PowerCycleUsb, s.Failures);
    }

    /// <summary>
    /// The outcome of a <see cref="HubColorRecoveryStep.PowerCycleUsb"/> decision. Only a cycle that
    /// <paramref name="ran"/> starts the cooldown and counts toward the maximum; one that was skipped
    /// or failed is offered again after the failed-cycle retry delay.
    /// </summary>
    public void NotePowerCycleResult(string hub, long nowMs, bool ran)
    {
        if (!_hubs.TryGetValue(hub, out var s))
        {
            return;
        }

        s.CyclePending = false;
        if (ran)
        {
            s.PowerCycles++;
            s.LastPowerCycleAt = nowMs;
        }
        else
        {
            s.NextCycleAttemptAt = nowMs + _failedCycleRetryMs;
        }
    }

    /// <summary>The hub's colour path worked: the escalation starts over (the power-cycle cooldown stays).</summary>
    public void NoteSuccess(string hub)
    {
        if (_hubs.TryGetValue(hub, out var s))
        {
            s.Failures = 0;
            s.SinceLastStep = 0;
            s.Reopens = 0;
            s.PowerCycles = 0;
            s.GaveUp = false;
        }
    }

    /// <summary>Failures counted since the hub's colour path last worked.</summary>
    public int Failures(string hub) => _hubs.TryGetValue(hub, out var s) ? s.Failures : 0;
}
