namespace DeviceMaster.Core.Platform;

/// <summary>
/// Resolves Windows system utilities (schtasks, powershell, cmd, shutdown, netsh, …) to their
/// absolute %SystemRoot%\System32 path.
///
/// <para>
/// Launching one of these by bare name lets the OS resolve it through the CreateProcess search
/// order, which includes the application directory and the current working directory. Because
/// DeviceMaster installs per-user under a writable location and some of these calls run from the
/// elevated (/RL HIGHEST) scheduled task, a same-privilege attacker who drops a matching
/// <c>schtasks.exe</c>/<c>powershell.exe</c> beside the app (or in the working directory) could have
/// it executed elevated — a local privilege-escalation primitive. Always launch system tools by the
/// full System32 path instead. (SecurityStack DeviceMaster audit 2026-12-12, #41 family.)
/// </para>
/// </summary>
public static class SystemExecutables
{
    private static readonly string System32 =
        Environment.GetFolderPath(Environment.SpecialFolder.System);

    /// <summary>
    /// Absolute path to a System32 executable, e.g. <c>SystemExecutables.Path("schtasks.exe")</c>.
    /// On platforms where the System folder is unknown (non-Windows), falls back to the bare name;
    /// these call sites are Windows-only, so the fallback never runs in practice.
    /// </summary>
    public static string Path(string exe) =>
        string.IsNullOrEmpty(System32) ? exe : System.IO.Path.Combine(System32, exe);

    /// <summary>
    /// Windows PowerShell. It is NOT in System32 itself but in <c>System32WindowsPowerShell1.0</c> (#179):
    /// <c>Path("powershell.exe")</c> names a file that doesn't exist, which broke every auto-update.
    /// </summary>
    public static string PowerShell => Path(System.IO.Path.Combine("WindowsPowerShell", "v1.0", "powershell.exe"));
}
