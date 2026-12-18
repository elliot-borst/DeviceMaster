using System.IO;
using DeviceMaster.Core.Platform;

namespace DeviceMaster.Core.Tests;

public sealed class SystemExecutablesTests
{
    [Fact]
    public void ResolvesToAbsoluteSystem32PathOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // the System folder is Windows-only; the call sites never run elsewhere
        }

        var resolved = SystemExecutables.Path("schtasks.exe");

        Assert.True(Path.IsPathRooted(resolved), "must be an absolute path, not a bare name resolved via the search order");
        var system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        Assert.Equal(Path.Combine(system32, "schtasks.exe"), resolved);
        // Guards the #41 fix: a bare "schtasks" would let a planted binary win CreateProcess.
        Assert.NotEqual("schtasks.exe", resolved);
    }

    [Fact]
    public void KeepsTheRequestedFileName()
    {
        Assert.Equal("powershell.exe", Path.GetFileName(SystemExecutables.Path("powershell.exe")));
    }

    [Fact]
    public void PowerShellPointsAtAFileThatExists()
    {
        // #179: System32\powershell.exe doesn't exist; the updater's hand-off needs the real path
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.True(File.Exists(SystemExecutables.PowerShell), SystemExecutables.PowerShell);
        Assert.EndsWith(Path.Combine("WindowsPowerShell", "v1.0", "powershell.exe"), SystemExecutables.PowerShell);
    }
}
