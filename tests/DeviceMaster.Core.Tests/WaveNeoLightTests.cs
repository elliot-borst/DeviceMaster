using DeviceMaster.Core.Devices;
using DeviceMaster.Devices.Elgato;
using Xunit;

namespace DeviceMaster.Core.Tests;

public class WaveNeoLightTests
{
    // blocks as Wave Link wrote them in the #76 capture: light at 0.196, then muted at 50 %
    private static readonly byte[] Captured = Convert.FromHexString("001b000000000000c401000000000000323200");
    private static readonly byte[] CapturedMuted = Convert.FromHexString("001b000001000000c4010000000000007f7f00");

    [Fact]
    public void CapturedBlocksAreRecognised()
    {
        Assert.True(WaveNeoLight.IsValid(Captured));
        Assert.True(WaveNeoLight.IsValid(CapturedMuted));
        Assert.Equal(0x32, WaveNeoLight.Level(Captured));
        Assert.Equal(0x7F, WaveNeoLight.Level(CapturedMuted));
    }

    [Fact]
    public void SettingTheLevelReproducesWaveLinksWrites()
    {
        // Wave Link's 100 % and 0 % writes differ from the 0.196 block only in bytes 16 and 17
        Assert.Equal(Convert.FromHexString("001b000000000000c401000000000000ffff00"), WaveNeoLight.WithLevel(Captured, 0xFF));
        Assert.Equal(Convert.FromHexString("001b000000000000c401000000000000000000"), WaveNeoLight.WithLevel(Captured, 0x00));
    }

    [Fact]
    public void SettingTheLevelKeepsMuteAndEverythingElse()
    {
        var dimmed = WaveNeoLight.WithLevel(CapturedMuted, 0x10);
        for (var i = 0; i < WaveNeoLight.BlockLength; i++)
        {
            Assert.Equal(i is WaveNeoLight.LedByteA or WaveNeoLight.LedByteB ? (byte)0x10 : CapturedMuted[i], dimmed[i]);
        }

        Assert.Equal(1, dimmed[WaveNeoLight.MuteByte]);
        Assert.Equal(0x7F, CapturedMuted[WaveNeoLight.LedByteA]); // the original is untouched
    }

    [Theory]
    [InlineData("001b000000000000c4010000000000003232")]   // 18 bytes
    [InlineData("001c000000000000c401000000000000323200")] // other header
    [InlineData("")]
    public void AnythingElseIsRefused(string hex)
    {
        var block = Convert.FromHexString(hex);
        Assert.False(WaveNeoLight.IsValid(block));
        Assert.Throws<ArgumentException>(() => WaveNeoLight.WithLevel(block, 0));
    }

    [Fact]
    public void TheLightTakesTheColoursStrength()
    {
        Assert.Equal(0, WaveNeoLight.LevelFor(0, 0, 0));
        Assert.Equal(255, WaveNeoLight.LevelFor(255, 255, 255));
        Assert.Equal(0x32, WaveNeoLight.LevelFor(0x10, 0x32, 0x05));
    }

    [Fact]
    public void FindsTheNeoInTheDriversInstanceId()
    {
        Assert.Equal(WaveNeoController.WaveNeoId, WaveNeoController.ParseUsbId(@"USB\VID_0FD9&PID_0098\ABC123"));
        Assert.Equal(new UsbId(0x0FD9, 0x0096), WaveNeoController.ParseUsbId(@"usb\vid_0fd9&pid_0096\x"));
        Assert.Null(WaveNeoController.ParseUsbId(@"USB\VID_0FD9"));
        Assert.Null(WaveNeoController.ParseUsbId("garbage"));
    }

    [Fact]
    public void OnlyTheNeoIsApprovedForWrites()
    {
        Assert.True(KnownDeviceRegistry.IsWriteAllowed(WaveNeoController.WaveNeoId));
        Assert.Equal(DeviceKind.PeripheralLights, KnownDeviceRegistry.Identify(WaveNeoController.WaveNeoId)?.Kind);
        Assert.False(KnownDeviceRegistry.IsWriteAllowed(new UsbId(0x0FD9, 0x0096))); // Elgato Virtual Audio
    }

    [Fact]
    public void TheControllerBindsNoVendorOrFirmwareFunction()
    {
        // vendor requests and the DFU functions can put the mic into firmware-update mode (#76)
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "DeviceMaster.Devices.Elgato", "WaveNeoController.cs"));
        foreach (var banned in new[] { "ClassVendorRequest", "Dfu", "Firmware", "SetMute", "SetVolume" })
        {
            Assert.DoesNotContain($"\"TUSBAUDIO_{banned}", source, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain($"TUSBAUDIO_Start{banned}", source, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DeviceMaster.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("DeviceMaster.sln");
    }
}
