using DeviceMaster.Control;

namespace DeviceMaster.Core.Tests;

/// <summary>The fleet page's OS-update verdict and line (#129).</summary>
public class OsUpdateStatusTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);

    private static OsUpdateStatus Fresh(int? pending, int? security = null, int lastUpdatedDaysAgo = 1) => new()
    {
        Os = "CachyOS",
        Pending = pending,
        Security = security,
        LastUpdated = Now.AddDays(-lastUpdatedDaysAgo),
        CheckedAt = Now.AddHours(-1),
    };

    [Fact]
    public void RecentlyUpdatedWithAFewWaitingIsFine()
    {
        var s = Fresh(pending: 12, lastUpdatedDaysAgo: 3);
        Assert.False(s.IsBehind(Now));
        Assert.Equal("12 updates · updated 3 d ago", s.Summary(Now));
    }

    [Fact]
    public void UpdatesWaitingLongerThanTwoWeeksIsBehind()
    {
        Assert.True(Fresh(pending: 457, lastUpdatedDaysAgo: 18).IsBehind(Now));
        Assert.False(Fresh(pending: 0, lastUpdatedDaysAgo: 40).IsBehind(Now)); // nothing waiting: fine however long ago
    }

    [Fact]
    public void SecurityUpdatesRestartsAndNewReleasesWarnAtOnce()
    {
        Assert.True(Fresh(pending: 23, security: 2).IsBehind(Now));
        Assert.Equal("23 updates (2 security) · updated 1 d ago", Fresh(pending: 23, security: 2).Summary(Now));
        Assert.True((Fresh(pending: 0) with { RebootRequired = true }).IsBehind(Now));

        var unraid = new OsUpdateStatus { Os = "Unraid", Version = "7.4.0", Available = "7.4.1", CheckedAt = Now };
        Assert.True(unraid.IsBehind(Now));
        Assert.Equal("Unraid 7.4.1 available (running 7.4.0)", unraid.Summary(Now));
    }

    [Fact]
    public void AStaleReportSaysSoInsteadOfWarning()
    {
        var stale = Fresh(pending: 300, lastUpdatedDaysAgo: 30) with { CheckedAt = Now.AddDays(-5) };
        Assert.False(stale.IsBehind(Now));
        Assert.EndsWith("last checked 5 d ago", stale.Summary(Now));
    }

    [Fact]
    public void AFailedCheckIsReported() =>
        Assert.Equal("update check failed: checkupdates failed",
            new OsUpdateStatus { CheckedAt = Now, Error = "checkupdates failed" }.Summary(Now));

    [Fact]
    public void ReadsTheHostScriptsJson()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dm-os-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """
            {"os":"Ubuntu 26.04.1 LTS","version":null,"pending":23,"security":2,"available":null,"rebootRequired":false,
             "lastUpdated":"2026-12-02T06:25:19Z","checkedAt":"2026-12-02T23:15:13Z","error":null}
            """);
        try
        {
            var s = OsUpdateStatus.ReadFile(path)!;
            Assert.Equal(("Ubuntu 26.04.1 LTS", 23, 2), (s.Os, s.Pending, s.Security));
            Assert.Equal(new DateTimeOffset(2026, 12, 2, 6, 25, 19, TimeSpan.Zero), s.LastUpdated);
            Assert.Null(OsUpdateStatus.ReadFile(path + ".missing"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void OffersAnInstallOnlyWhenItCanAndSomethingIsWaiting()
    {
        var waiting = Fresh(pending: 65, lastUpdatedDaysAgo: 1) with { CanInstall = true };
        Assert.True(waiting.OffersInstall(Now));
        Assert.False((waiting with { CanInstall = false }).OffersInstall(Now)); // Unraid, or no helper on the host
        Assert.False((waiting with { Pending = 0 }).OffersInstall(Now));
        Assert.False((waiting with { InstallState = "running", InstallStartedAt = Now.AddMinutes(-5) }).OffersInstall(Now));
        // a helper that died mid-install doesn't hide the button for ever
        Assert.True((waiting with { InstallState = "running", InstallStartedAt = Now.AddHours(-3) }).OffersInstall(Now));
    }

    [Fact]
    public void TheLineShowsAnInstallsProgressAndResult()
    {
        var report = Fresh(pending: 65, lastUpdatedDaysAgo: 1);
        var running = report.WithInstall(new OsUpdateStatus { InstallState = "running", InstallStartedAt = Now.AddMinutes(-3) });
        Assert.Contains("installing updates", running.Summary(Now));

        var done = report.WithInstall(new OsUpdateStatus
            { InstallState = "done", InstallStartedAt = Now.AddMinutes(-20), InstallFinishedAt = Now.AddMinutes(-10), InstallMessage = "65 packages updated" });
        Assert.Contains("(65 packages updated)", done.Summary(Now));
        Assert.DoesNotContain("installed", done.Summary(Now.AddDays(1))); // an old result drops off the line

        var failed = report.WithInstall(new OsUpdateStatus
            { InstallState = "failed", InstallStartedAt = Now.AddMinutes(-20), InstallFinishedAt = Now.AddMinutes(-10), InstallMessage = "package manager exit 100" });
        Assert.Contains("install failed", failed.Summary(Now));
        Assert.Contains("package manager exit 100", failed.Summary(Now));
        Assert.Same(report, report.WithInstall(null));
    }

    [Fact]
    public void ReadsTheInstallHelpersJson()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dm-osi-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """
            {"installState":"done","installStartedAt":"2026-12-19T01:00:00Z","installFinishedAt":"2026-12-19T01:06:00Z","installMessage":"65 packages updated"}
            """);
        try
        {
            var s = OsUpdateStatus.ReadFile(path)!;
            Assert.Equal(("done", "65 packages updated"), (s.InstallState, s.InstallMessage));
            Assert.Equal(new DateTimeOffset(2026, 12, 19, 1, 6, 0, TimeSpan.Zero), s.InstallFinishedAt);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
