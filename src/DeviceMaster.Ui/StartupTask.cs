using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using DeviceMaster.Control;
using DeviceMaster.Core.Platform;

namespace DeviceMaster.Ui;

/// <summary>
/// Silent elevation without per-launch UAC. The exe is asInvoker; real launches route
/// through highest-run-level scheduled tasks:
///   "DeviceMaster"          — on demand (Start menu/desktop double-click redirects here)
///   "DeviceMaster Startup"  — at logon, --minimized (replaces the shell:startup shortcut,
///                             which Windows silently ignores for elevated apps)
///   "DeviceMaster Watchdog" — every 5 minutes as SYSTEM (#177): restarts the app through the
///                             startup task if it is gone or its heartbeat is stale
/// Only the very first elevated run (which registers the tasks) shows a UAC prompt.
/// If the user declines elevation, the app runs with reduced features (no SuperIO/SMBus).
/// </summary>
internal static class ElevationBroker
{
    private const string RunTask = "DeviceMaster";
    private const string StartupTaskName = "DeviceMaster Startup";

    /// <summary>Marker the tasks pass so an unelevated relaunch can't loop forever.</summary>
    public const string ViaTaskArg = "--via-task";

    public static bool IsElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>
    /// Called when running unelevated. Returns true when another (elevated) instance has been
    /// started and this process should exit; false to continue unelevated.
    /// </summary>
    public static bool TryRelaunchElevated(string[] args)
    {
        if (args.Contains(ViaTaskArg, StringComparer.OrdinalIgnoreCase))
        {
            return false; // task ran us without elevation (non-admin account) — run degraded
        }

        // plain launches go through the registered task: silent elevation
        if (args.Length == 0 && RunSchtasks($"/Run /TN \"{RunTask}\"") == 0)
        {
            return true;
        }

        // no task yet (first run) or special args — one explicit UAC self-elevation
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is null)
            {
                return false;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = string.Join(' ', args.Select(a => $"\"{a}\"")),
                UseShellExecute = true,
                Verb = "runas",
            });
            return true;
        }
        catch
        {
            return false; // UAC declined — continue without elevation
        }
    }

    /// <summary>
    /// Registers/refreshes the tasks (elevated only) and retires the legacy startup shortcut.
    /// Start-with-Windows defaults ON and is controlled from the app's header toggle.
    /// </summary>
    public static void EnsureTasks(bool startWithWindows)
    {
        var exe = Environment.ProcessPath;
        if (exe is null || !IsElevated)
        {
            return;
        }

        RunSchtasks($"/Create /F /TN \"{RunTask}\" /SC ONDEMAND /RL HIGHEST /TR \"\\\"{exe}\\\" {ViaTaskArg}\"");
        SetStartWithWindows(startWithWindows);
        EnsureWatchdogTask();

        var shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "DeviceMaster.lnk");
        if (File.Exists(shortcut))
        {
            try
            {
                File.Delete(shortcut); // superseded by the logon task (and ignored by Windows anyway)
            }
            catch
            {
                // harmless leftover
            }
        }
    }

    /// <summary>Creates or removes the logon task; called from the header toggle and at startup.</summary>
    public static void SetStartWithWindows(bool enabled)
    {
        var exe = Environment.ProcessPath;
        if (exe is null || !IsElevated)
        {
            return;
        }

        if (enabled)
        {
            RunSchtasks($"/Create /F /TN \"{StartupTaskName}\" /SC ONLOGON /RL HIGHEST /TR \"\\\"{exe}\\\" --minimized {ViaTaskArg}\"");
        }
        else if (TaskExists(StartupTaskName))
        {
            RunSchtasks($"/Delete /F /TN \"{StartupTaskName}\"");
        }
    }

    /// <summary>
    /// The external watchdog's folder (#177): admin-only (under Program Files, like the update downloads),
    /// because the checker script in it runs as SYSTEM and the markers in it steer what it does.
    /// </summary>
    public static string WatchdogDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DeviceMaster", "watchdog");

    /// <summary>
    /// Writes the checker script and registers "DeviceMaster Watchdog" (#177): every 5 minutes, as SYSTEM, so no
    /// console window flashes and it can end a stuck elevated process. It never starts the app itself: it runs the
    /// startup task, which starts it in the user's session. Elevated only.
    /// </summary>
    private static void EnsureWatchdogTask()
    {
        try
        {
            var dir = WatchdogDir;
            Directory.CreateDirectory(dir);
            var script = Path.Combine(dir, WindowsWatchdog.ScriptFile);
            using var identity = WindowsIdentity.GetCurrent(); // the startup task's owner: only act while they are signed in
            var content = WindowsWatchdog.CheckerScript(dir, SystemExecutables.Path("schtasks.exe"), identity.Name);
            if (!File.Exists(script) || File.ReadAllText(script) != content)
            {
                File.WriteAllText(script, content);
            }

            var command = WindowsWatchdog.TaskCommand(SystemExecutables.PowerShell, script).Replace("\"", "\\\"");
            RunSchtasks($"/Create /F /TN \"{WindowsWatchdog.TaskName}\" /SC MINUTE /MO 5 /RU SYSTEM /RL HIGHEST /TR \"{command}\"");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MainWindow.LogLine($"watchdog: could not set up the watchdog task ({ex.Message})");
        }
    }

    /// <summary>Writes (or, with null, removes) one of the watchdog's marker files; quiet when not elevated.</summary>
    public static void SetWatchdogFile(string name, string? content)
    {
        try
        {
            var path = Path.Combine(WatchdogDir, name);
            if (content is null)
            {
                File.Delete(path);
            }
            else if (Directory.Exists(WatchdogDir))
            {
                File.WriteAllText(path + ".tmp", content);
                File.Move(path + ".tmp", path, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // unelevated (degraded) run: the watchdog task isn't ours to steer
        }
    }

    /// <summary>Reads a watchdog file, or null.</summary>
    public static string? ReadWatchdogFile(string name)
    {
        try
        {
            var path = Path.Combine(WatchdogDir, name);
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool TaskExists(string name) => RunSchtasks($"/Query /TN \"{name}\"") == 0;

    private static int RunSchtasks(string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = SystemExecutables.Path("schtasks.exe"),
                Arguments = arguments,
                CreateNoWindow = true,
                UseShellExecute = false,
            });
            if (process is null)
            {
                return -1;
            }

            return process.WaitForExit(15_000) ? process.ExitCode : -1;
        }
        catch
        {
            return -1;
        }
    }
}
