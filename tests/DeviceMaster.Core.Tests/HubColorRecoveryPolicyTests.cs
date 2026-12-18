using DeviceMaster.Control;
using DeviceMaster.Core.Devices;
using DeviceMaster.Core.Discovery;
using DeviceMaster.Devices.CorsairLink;
using Xunit;

namespace DeviceMaster.Core.Tests;

/// <summary>
/// Locks the #184 escalation for a Link hub stuck refusing colour writes (error 0x07 on every reset
/// frame, for good): 5 failures → reopen the session, twice; then a USB power cycle, at most one per
/// 10 min and 3 in a row; one success starts the escalation over.
/// </summary>
public class HubColorRecoveryPolicyTests
{
    private const long Cooldown = 600_000;

    /// <summary>Fails <paramref name="times"/> times, reporting each decided power cycle as <paramref name="cyclesRun"/>.</summary>
    private static HubColorRecoveryStep[] Fail(HubColorRecoveryPolicy p, string hub, int times, ref long now,
        long stepMs = 3_000, bool cyclesRun = true)
    {
        var steps = new HubColorRecoveryStep[times];
        for (var i = 0; i < times; i++)
        {
            steps[i] = Step(p, hub, now, cyclesRun);
            now += stepMs;
        }

        return steps;
    }

    private static HubColorRecoveryStep Step(HubColorRecoveryPolicy p, string hub, long now, bool cycleRuns = true)
    {
        var step = p.NoteFailure(hub, now).Step;
        if (step == HubColorRecoveryStep.PowerCycleUsb)
        {
            p.NotePowerCycleResult(hub, now, cycleRuns);
        }

        return step;
    }

    [Fact]
    public void FifthFailureReopensTheSession()
    {
        var p = new HubColorRecoveryPolicy();
        long now = 0;
        var steps = Fail(p, "hub", 5, ref now);
        Assert.All(steps[..4], s => Assert.Equal(HubColorRecoveryStep.None, s));
        Assert.Equal(HubColorRecoveryStep.ReopenSession, steps[4]);
        Assert.Equal(5, p.Failures("hub"));
    }

    [Fact]
    public void TwoReopensThenAPowerCycle()
    {
        var p = new HubColorRecoveryPolicy();
        long now = 0;
        var steps = Fail(p, "hub", 15, ref now);
        Assert.Equal(HubColorRecoveryStep.ReopenSession, steps[4]);
        Assert.Equal(HubColorRecoveryStep.ReopenSession, steps[9]);
        Assert.Equal(HubColorRecoveryStep.PowerCycleUsb, steps[14]);
        Assert.Equal(3, steps.Count(s => s != HubColorRecoveryStep.None));
    }

    [Fact]
    public void AtMostOnePowerCyclePerTenMinutes()
    {
        var p = new HubColorRecoveryPolicy();
        long now = 0;
        Fail(p, "hub", 15, ref now); // reopen, reopen, power cycle at t = 42 s
        var cycledAt = now - 3_000;

        // still failing straight after the cycle: quiet retrying, no more reopens or cycles
        while (now < cycledAt + Cooldown - 3_000)
        {
            Assert.Equal(HubColorRecoveryStep.None, Step(p, "hub", now));
            now += 3_000;
        }

        // the cooldown is over: the next burst may cycle again
        var after = Fail(p, "hub", 5, ref now);
        Assert.Contains(HubColorRecoveryStep.PowerCycleUsb, after);
    }

    [Fact]
    public void GivesUpOnceAfterThreePowerCycles()
    {
        var p = new HubColorRecoveryPolicy();
        long now = 0;
        var cycles = 0;
        var giveUps = 0;
        for (var i = 0; i < 2_000; i++)
        {
            var step = Step(p, "hub", now);
            cycles += step == HubColorRecoveryStep.PowerCycleUsb ? 1 : 0;
            giveUps += step == HubColorRecoveryStep.GiveUp ? 1 : 0;
            now += 3_000; // 100 minutes of a hub failing every frame retry
        }

        Assert.Equal(HubColorRecoveryPolicy.DefaultMaxPowerCycles, cycles);
        Assert.Equal(1, giveUps);
    }

    [Fact]
    public void SuccessStartsTheEscalationOver()
    {
        var p = new HubColorRecoveryPolicy();
        long now = 0;
        Fail(p, "hub", 4, ref now);
        p.NoteSuccess("hub");
        Assert.Equal(0, p.Failures("hub"));

        // a fresh run needs 5 failures again, and gets its reopens again
        var steps = Fail(p, "hub", 10, ref now);
        Assert.Equal(HubColorRecoveryStep.None, steps[3]);
        Assert.Equal(HubColorRecoveryStep.ReopenSession, steps[4]);
        Assert.Equal(HubColorRecoveryStep.ReopenSession, steps[9]);
    }

    [Fact]
    public void SuccessKeepsThePowerCycleCooldown()
    {
        var p = new HubColorRecoveryPolicy();
        long now = 0;
        Fail(p, "hub", 15, ref now); // cycled
        p.NoteSuccess("hub");

        // it broke again a minute later: reopens come back, but no second cycle within 10 min
        now += 60_000;
        var steps = Fail(p, "hub", 15, ref now);
        Assert.Equal(2, steps.Count(s => s == HubColorRecoveryStep.ReopenSession));
        Assert.DoesNotContain(HubColorRecoveryStep.PowerCycleUsb, steps);
    }

    [Fact]
    public void HubsAreIndependent()
    {
        var p = new HubColorRecoveryPolicy();
        long now = 0;
        Fail(p, "a", 4, ref now);
        Assert.Equal(HubColorRecoveryStep.None, p.NoteFailure("b", now).Step);
        Assert.Equal(HubColorRecoveryStep.ReopenSession, p.NoteFailure("a", now).Step);
        Assert.Equal(1, p.Failures("b"));
    }

    [Fact]
    public void ThresholdsAreConfigurable()
    {
        var p = new HubColorRecoveryPolicy(failuresPerStep: 2, reopensBeforePowerCycle: 1, powerCycleCooldownMs: 0, maxPowerCycles: 1);
        long now = 0;
        var steps = Fail(p, "hub", 6, ref now);
        Assert.Equal(
            [HubColorRecoveryStep.None, HubColorRecoveryStep.ReopenSession,
             HubColorRecoveryStep.None, HubColorRecoveryStep.PowerCycleUsb,
             HubColorRecoveryStep.None, HubColorRecoveryStep.GiveUp],
            steps);
    }

    [Fact]
    public void NoNewStepWhileACycleIsInFlight()
    {
        var p = new HubColorRecoveryPolicy();
        long now = 0;
        Fail(p, "hub", 10, ref now); // two reopens
        for (var i = 0; i < 4; i++, now += 3_000) p.NoteFailure("hub", now);
        Assert.Equal(HubColorRecoveryStep.PowerCycleUsb, p.NoteFailure("hub", now).Step); // outcome not reported yet

        // the cycle is still running (minutes, say): failures keep coming but decide nothing
        for (var i = 0; i < 50; i++)
        {
            now += 3_000;
            Assert.Equal(HubColorRecoveryStep.None, p.NoteFailure("hub", now).Step);
        }
    }

    [Fact]
    public void ACycleThatCouldNotRunIsNotCharged()
    {
        var p = new HubColorRecoveryPolicy(failedCycleRetryMs: 300_000);
        long now = 0;
        var steps = Fail(p, "hub", 15, ref now, cyclesRun: false); // not elevated: the cycle never ran
        Assert.Equal(HubColorRecoveryStep.PowerCycleUsb, steps[14]);
        var refusedAt = now - 3_000;

        // offered again after the failed-cycle retry delay (5 min), not the 10 min cooldown
        while (now < refusedAt + 300_000 - 3_000)
        {
            Assert.Equal(HubColorRecoveryStep.None, Step(p, "hub", now, cycleRuns: false));
            now += 3_000;
        }

        Assert.Contains(HubColorRecoveryStep.PowerCycleUsb, Fail(p, "hub", 5, ref now, cyclesRun: false));
    }

    [Fact]
    public void CyclesThatCouldNotRunNeverUseUpTheMaximum()
    {
        var p = new HubColorRecoveryPolicy(failedCycleRetryMs: 300_000);
        long now = 0;
        var offered = 0;
        for (var i = 0; i < 2_000; i++, now += 3_000)
        {
            var step = Step(p, "hub", now, cycleRuns: false);
            offered += step == HubColorRecoveryStep.PowerCycleUsb ? 1 : 0;
            Assert.NotEqual(HubColorRecoveryStep.GiveUp, step);
        }

        Assert.True(offered > HubColorRecoveryPolicy.DefaultMaxPowerCycles); // never charged, never given up

        // once one does run, it is charged: the next real cycle waits for the 10 min cooldown
        while (Step(p, "hub", now, cycleRuns: true) != HubColorRecoveryStep.PowerCycleUsb)
        {
            now += 3_000;
        }

        var ranAt = now;
        do
        {
            now += 3_000;
        }
        while (Step(p, "hub", now) != HubColorRecoveryStep.PowerCycleUsb);

        Assert.True(now - ranAt >= Cooldown);
    }

    [Fact]
    public void AStaleStepNeverClosesANewerSession()
    {
        var log = new List<string>();
        var recovery = new HubColorRecovery(log.Add, new HubColorRecoveryPolicy(failuresPerStep: 1), () => 0);
        var oldSession = new object();
        var stuck = new LinkHubException("Hub returned error 0x07 for command 0600", 0x07);
        recovery.NoteFailure(oldSession, "SERIAL01", stuck, "rainbow"); // queued for the old session
        Assert.True(recovery.IsClosing(oldSession));

        // the loop has since reopened the hub: a new session object with the same serial
        var newSession = new object();
        Assert.Empty(recovery.TakePendingFor(new[] { newSession }));
        Assert.False(recovery.IsClosing(oldSession));
        Assert.False(recovery.IsClosing(newSession));
    }

    [Fact]
    public void AStepForTheOpenSessionIsCarriedOutOnce()
    {
        var recovery = new HubColorRecovery(null, new HubColorRecoveryPolicy(failuresPerStep: 1), () => 0);
        var session = new object();
        var stuck = new LinkHubException("Hub returned error 0x07 for command 0600", 0x07);
        recovery.NoteFailure(session, "SERIAL01", stuck, "rainbow");
        recovery.NoteFailure(session, "SERIAL01", stuck, "RGB"); // a second step for the same session

        var steps = recovery.TakePendingFor(new[] { new object(), session });
        var only = Assert.Single(steps);
        Assert.Same(session, only.Session);
        Assert.Equal(HubColorRecoveryStep.ReopenSession, only.Step);
        Assert.True(recovery.IsClosing(session)); // until the loop reports it closed
        recovery.Closed(session);
        Assert.False(recovery.IsClosing(session));
        Assert.Empty(recovery.TakePendingFor(new[] { session }));
    }

    [Fact]
    public void FailuresThatAreNotStuckQueueNothing()
    {
        var recovery = new HubColorRecovery(null, new HubColorRecoveryPolicy(failuresPerStep: 1), () => 0);
        var session = new object();
        Assert.Equal(0, recovery.NoteFailure(session, "S", new ObjectDisposedException("stream"), "rainbow"));
        Assert.False(recovery.IsClosing(session));
        Assert.Empty(recovery.TakePendingFor(new[] { session }));
    }

    [Fact]
    public void OnlyStuckHubFailuresCount()
    {
        // the live case: the hub answers the reset frame with an error status
        Assert.True(HubColorRecoveryPolicy.IsStuckHubFailure(
            new LinkHubException("initial reset frame failed: Hub returned error 0x07 for command 0600", 0x07)));
        Assert.True(HubColorRecoveryPolicy.IsStuckHubFailure(new TimeoutException("read timed out")));

        // nothing a reopen or a power cycle can fix
        Assert.False(HubColorRecoveryPolicy.IsStuckHubFailure(
            new LinkHubException("no RGB-capable devices on this chain — RGB unavailable (will retry)")));
        Assert.False(HubColorRecoveryPolicy.IsStuckHubFailure(new InvalidOperationException("Hub session is not open.")));
        Assert.False(HubColorRecoveryPolicy.IsStuckHubFailure(new ObjectDisposedException("stream")));
    }

    [Fact]
    public void PowerCyclesOnlyLinkHubs()
    {
        Assert.True(HubColorRecovery.IsLinkHub(new UsbId(0x1B1C, 0x0C3F)));
        Assert.False(HubColorRecovery.IsLinkHub(new UsbId(0x1B1C, 0x0000)));
        Assert.False(HubColorRecovery.IsLinkHub(new UsbId(0x05E3, 0x0610))); // a generic USB hub
    }

    [Theory]
    [InlineData(@"USB\VID_1B1C&PID_0C3F\ABCDEF0123", true)]
    [InlineData(@"USB\VID_1B1C&PID_0C3F&MI_00\6&1234&0&0000", false)] // one of its interfaces
    [InlineData(@"HID\VID_1B1C&PID_0C3F&MI_00\7&1234&0&0000", false)]
    [InlineData(@"USB\ROOT_HUB30\4&1234&0&0", false)]
    public void UsbDeviceNodeIsTheWholeDevice(string instanceId, bool expected) =>
        Assert.Equal(expected, UsbHubPorts.IsUsbDeviceNode(instanceId));
}
