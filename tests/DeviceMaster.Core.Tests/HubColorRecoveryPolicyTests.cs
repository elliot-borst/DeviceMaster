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

    private static HubColorRecoveryStep[] Fail(HubColorRecoveryPolicy p, string hub, int times, ref long now, long stepMs = 3_000)
    {
        var steps = new HubColorRecoveryStep[times];
        for (var i = 0; i < times; i++)
        {
            steps[i] = p.NoteFailure(hub, now).Step;
            now += stepMs;
        }

        return steps;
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
            Assert.Equal(HubColorRecoveryStep.None, p.NoteFailure("hub", now).Step);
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
            var step = p.NoteFailure("hub", now).Step;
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
