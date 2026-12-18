using DeviceMaster.Core.Updating;

namespace DeviceMaster.Core.Tests;

public class InstallerVersionTests
{
    private static bool Check(string? product, string? fileVersion, string tag, string running) =>
        InstallerVersion.Check(product, fileVersion, WholeVersion.Parse(tag), WholeVersion.Parse(running), out _);

    [Fact]
    public void Accepts_TheReleaseItWasPublishedAs_WhenNewer() =>
        Assert.True(Check("DeviceMaster", "158.0.0.0", "v158", "157"));

    [Theory]
    [InlineData("DeviceMaster", "157.0.0.0", "v158", "157")] // older signed setup re-published under a newer tag
    [InlineData("DeviceMaster", "157.0.0.0", "v157", "157")] // same as running: no reinstall loop
    [InlineData("DeviceMaster", "157.0.0.0", "v157", "160")] // downgrade
    [InlineData("DeviceMaster", "0.0.0.0", "v158", "157")]   // pre-#161 setup: no embedded version
    [InlineData("DeviceMaster", "150.0.0.0", "v150", "140")] // below the hard floor
    [InlineData("DeviceMaster", null, "v158", "157")]
    [InlineData("StarMaster", "158.0.0.0", "v158", "157")]   // another owner-signed product
    [InlineData(null, "158.0.0.0", "v158", "157")]
    [InlineData("DeviceMaster", "158.0.0.0", "", "157")]     // no tag
    public void Rejects(string? product, string? fileVersion, string tag, string running) =>
        Assert.False(Check(product, fileVersion, tag, running));

    [Fact]
    public void Rejection_SaysWhy()
    {
        Assert.False(InstallerVersion.Check("DeviceMaster", "157.0.0.0", [158], [157], out var reason));
        Assert.Contains("published as 158", reason);
    }

    [Theory]
    [InlineData("DeviceMaster                                                ")]
    [InlineData("DeviceMaster\0\0")]
    [InlineData(" DeviceMaster ")]
    public void AProductNamePaddedByTheInstallerStillMatches(string product) =>
        Assert.True(InstallerVersion.Check(product, "160.0.0.0", [160], [158], out var reason), reason);

    [Fact]
    public void ADifferentProductIsStillRefused() =>
        Assert.False(InstallerVersion.Check("DeviceMasterX   ", "160.0.0.0", [160], [158], out _));
}
