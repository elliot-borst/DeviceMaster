using System.Diagnostics;

namespace DeviceMaster.Control;

/// <summary>What the in-process watchdog makes of one check (#177).</summary>
public enum WatchdogVerdict
{
    /// <summary>Every watched part made progress recently.</summary>
    Ok,

    /// <summary>A part made no progress for too long: log, relaunch (Windows) or let the supervisor restart us, exit.</summary>
    Restart,

    /// <summary>Not judged this time: the app is exiting or updating, or the watchdog itself was paused (sleep).</summary>
    Suppressed,
}

public sealed record WatchdogDecision(WatchdogVerdict Verdict, string Reason);

/// <summary>
/// The in-process watchdog's decision (#177), pure for tests. Each watched part (the control loop's tick,
/// the UI thread) reports when it last made progress, on a millisecond clock. A part that made none for
/// <see cref="StaleMs"/> means the process is stuck and must be restarted. Progress is judged from
/// <c>graceFrom</c> at the earliest, so a fresh start or a resume from sleep never counts as a freeze.
/// </summary>
public static class WatchdogPolicy
{
    /// <summary>No progress for this long is a freeze.</summary>
    public const long StaleMs = 120_000;

    /// <summary>How often the watchdog thread checks.</summary>
    public const long CheckMs = 15_000;

    /// <param name="now">The clock now.</param>
    /// <param name="lastCheck">When the watchdog last checked: a much longer gap means it was paused itself (sleep, resume).</param>
    /// <param name="graceFrom">Progress is counted from here at the earliest (start-up, resume).</param>
    /// <param name="beats">Each part's last progress; null = that part isn't running, so it isn't judged.</param>
    /// <param name="suppressedBecause">Non-null while the app is exiting or installing an update: never restart then.</param>
    public static WatchdogDecision Decide(long now, long lastCheck, long graceFrom, IEnumerable<(string Name, long? LastBeat)> beats,
        string? suppressedBecause, long staleMs = StaleMs, long checkMs = CheckMs)
    {
        if (suppressedBecause is not null)
        {
            return new(WatchdogVerdict.Suppressed, suppressedBecause);
        }

        var gap = now - lastCheck;
        if (gap > Math.Max(4 * checkMs, staleMs / 2))
        {
            return new(WatchdogVerdict.Suppressed, $"the watchdog itself was paused for {gap / 1000} s (sleep or resume): starting the count again");
        }

        foreach (var (name, beat) in beats)
        {
            if (beat is not { } b)
            {
                continue;
            }

            var quiet = now - Math.Max(b, graceFrom);
            if (quiet > staleMs)
            {
                return new(WatchdogVerdict.Restart, $"{name} made no progress for {quiet / 1000} s");
            }
        }

        return new(WatchdogVerdict.Ok, "");
    }

    /// <summary>
    /// systemd watchdog ping (#177): only when the watched loop made progress since the last ping, and not
    /// more often than <paramref name="everyMs"/>. A loop that stops ticking stops the pings, so systemd
    /// restarts the service even when this process's own watchdog thread is stuck too.
    /// </summary>
    public static bool ShouldPing(long progress, long progressAtLastPing, long now, long lastPingAt, long everyMs) =>
        progress != progressAtLastPing && now - lastPingAt >= everyMs;
}

/// <summary>
/// The in-process watchdog thread (#177): every <see cref="WatchdogPolicy.CheckMs"/> it asks
/// <see cref="WatchdogPolicy"/> about the watched parts. Healthy: <c>onHealthy</c> (heartbeat file,
/// systemd ping). Stuck: logs and calls <c>onStale</c> once, which restarts the app. On Windows the
/// app relaunches itself; on Linux the supervisor (systemd, Docker's restart policy) starts it again.
/// </summary>
public sealed class ProgressWatchdog : IDisposable
{
    private readonly IReadOnlyList<(string Name, Func<long?> Beat)> _beats;
    private readonly Func<string?> _suppressed;
    private readonly Action<string> _onStale;
    private readonly Action? _onHealthy;
    private readonly Action<string>? _log;
    private readonly long _checkMs;
    private long _staleMs;
    private readonly CancellationTokenSource _cts = new();
    private Thread? _thread;

    public ProgressWatchdog(IReadOnlyList<(string Name, Func<long?> Beat)> beats, Func<string?> suppressed, Action<string> onStale,
        Action? onHealthy = null, Action<string>? log = null, long checkMs = WatchdogPolicy.CheckMs, long staleMs = WatchdogPolicy.StaleMs)
    {
        _beats = beats;
        _suppressed = suppressed;
        _onStale = onStale;
        _onHealthy = onHealthy;
        _log = log;
        _checkMs = checkMs;
        _staleMs = staleMs;
    }

    /// <summary>No progress for this long is a freeze; raised when a slower loop joins (a hub with a long poll interval).</summary>
    public long StaleMs
    {
        get => Interlocked.Read(ref _staleMs);
        set => Interlocked.Exchange(ref _staleMs, Math.Max(value, WatchdogPolicy.StaleMs));
    }

    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "DeviceMaster watchdog" };
        _thread.Start();
    }

    private void Run()
    {
        var graceFrom = Environment.TickCount64;
        var lastCheck = graceFrom;
        var pausedLogged = false;
        while (!_cts.Token.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(_checkMs)))
        {
            var now = Environment.TickCount64;
            WatchdogDecision decision;
            try
            {
                decision = WatchdogPolicy.Decide(now, lastCheck, graceFrom, _beats.Select(b => (b.Name, b.Beat())), _suppressed(), StaleMs, _checkMs);
            }
            catch (Exception ex)
            {
                _log?.Invoke($"watchdog: check failed: {ex.Message}");
                lastCheck = now;
                continue;
            }

            lastCheck = now;
            switch (decision.Verdict)
            {
                case WatchdogVerdict.Ok:
                    pausedLogged = false;
                    try { _onHealthy?.Invoke(); } catch { /* a heartbeat write must never stop the watchdog */ }
                    break;
                case WatchdogVerdict.Suppressed when decision.Reason.StartsWith("the watchdog itself", StringComparison.Ordinal):
                    graceFrom = now;
                    if (!pausedLogged)
                    {
                        _log?.Invoke("watchdog: " + decision.Reason);
                        pausedLogged = true;
                    }

                    break;
                case WatchdogVerdict.Suppressed:
                    break;
                case WatchdogVerdict.Restart:
                    try { _log?.Invoke($"watchdog: FROZEN — {decision.Reason}; restarting DeviceMaster"); } catch { /* never block the restart */ }
                    _onStale(decision.Reason);
                    return;
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="action"/> on its own thread and waits at most <paramref name="limit"/>: a best-effort
    /// step (hand the fans back to the hardware) that may itself be stuck must never stop the restart.
    /// </summary>
    public static bool TryBounded(Action action, TimeSpan limit)
    {
        var done = new ManualResetEventSlim();
        var worker = new Thread(() =>
        {
            try { action(); } catch { /* best effort */ }
            done.Set();
        }) { IsBackground = true, Name = "DeviceMaster watchdog step" };
        worker.Start();
        return done.Wait(limit);
    }

    /// <summary>Ends the process; if <see cref="Environment.Exit"/> itself hangs (a stuck exit handler), kills it after 10 s.</summary>
    public static void ExitNow(int code)
    {
        new Thread(() =>
        {
            Thread.Sleep(10_000);
            try { Process.GetCurrentProcess().Kill(); } catch { /* nothing left to try */ }
        }) { IsBackground = true, Name = "DeviceMaster watchdog kill" }.Start();
        Environment.Exit(code);
    }

    public void Dispose()
    {
        _cts.Cancel();
        if (_thread is not null && _thread != Thread.CurrentThread)
        {
            _thread.Join(TimeSpan.FromSeconds(2));
        }

        _cts.Dispose();
    }
}

/// <summary>
/// The Windows watchdog's files and scripts (#177), pure for tests. Everything lives in an admin-only folder
/// (under Program Files, like the update downloads) because the checker runs as SYSTEM: a script or marker
/// a user-level process could write would be a privilege-escalation path.
/// <list type="bullet">
/// <item><c>heartbeat</c> — "&lt;pid&gt; &lt;unix ms&gt;", rewritten by the healthy app every 15 s</item>
/// <item><c>updating</c> — written before an update installs, removed when the app starts (ignored after 30 min)</item>
/// <item><c>exited-by-user</c> — written by tray Exit, removed when the app starts</item>
/// <item><c>watchdog-restart</c> — why the in-app watchdog restarted the app (logged and removed at the next start)</item>
/// <item><c>suspect</c>, <c>last-restart</c>, <c>watchdog.log</c> — the external checker's own state</item>
/// </list>
/// </summary>
public static class WindowsWatchdog
{
    public const string TaskName = "DeviceMaster Watchdog";
    public const string StartupTaskName = "DeviceMaster Startup";
    public const string RunTaskName = "DeviceMaster";
    public const string HeartbeatFile = "heartbeat";
    public const string UpdatingFile = "updating";
    public const string ExitedByUserFile = "exited-by-user";
    public const string RestartMarkerFile = "watchdog-restart";
    public const string ScriptFile = "watchdog.ps1";

    /// <summary>The heartbeat line: which process wrote it, and when (UTC, unix milliseconds).</summary>
    public static string HeartbeatLine(int pid, DateTimeOffset utc) => $"{pid} {utc.ToUnixTimeMilliseconds()}";

    private static string Q(string s) => "'" + s.Replace("'", "''") + "'";

    /// <summary>
    /// Run (hidden, detached) by the in-app watchdog just before it exits: waits for the frozen process to end
    /// (force-stopping it after 30 s, so the single-instance lock is free), then starts the app again through
    /// the startup task — or, if that task is missing, the exe itself, minimized to the tray.
    /// </summary>
    public static string RelaunchScript(int pid, string schtasksPath, string appExe) => string.Join("; ",
        $"$p = Get-Process -Id {pid} -ErrorAction SilentlyContinue",
        "if ($p) { if (-not $p.WaitForExit(30000)) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue; Start-Sleep -Seconds 2 } }",
        "Start-Sleep -Seconds 3",
        "if (-not (Get-Process -Name DeviceMaster -ErrorAction SilentlyContinue)) { "
            + $"& {Q(schtasksPath)} /Run /TN {Q(StartupTaskName)} | Out-Null; "
            + $"if ($LASTEXITCODE -ne 0) {{ Start-Process -FilePath {Q(appExe)} -ArgumentList '--minimized' }} }}");

    /// <summary>
    /// The external checker the "DeviceMaster Watchdog" task runs every 5 minutes as SYSTEM. It acts only when
    /// the app ran since boot (a heartbeat newer than the boot), wasn't exited by the user, isn't updating, and
    /// is either gone or its heartbeat is older than 5 minutes while the process that wrote it still runs. It
    /// acts on the second bad check in a row (so a resume from sleep or a hand-run setup never trips it), at
    /// most once per 10 minutes: end the startup task, kill DeviceMaster, run the startup task again (the app
    /// starts in the user's session, minimized). It never starts the app itself: as SYSTEM that would be the
    /// wrong session. And only while <paramref name="user"/> (DOMAIN\name, who owns the startup task) is signed in
    /// interactively (their explorer.exe runs): at the lock screen after Fast Startup or a sign-out it would only loop.
    /// </summary>
    public static string CheckerScript(string stateDir, string schtasksPath, string user) => string.Join("\r\n",
        "# DeviceMaster external watchdog (#177). Written by the app; run by the 'DeviceMaster Watchdog' task as SYSTEM.",
        "$ErrorActionPreference = 'SilentlyContinue'",
        $"$dir = {Q(stateDir)}",
        $"$st = {Q(schtasksPath)}",
        "function Log($m) { Add-Content -Path (Join-Path $dir 'watchdog.log') -Value ((Get-Date).ToUniversalTime().ToString('u') + ' ' + $m) }",
        "$now = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()",
        "function Age($name) { $f = Join-Path $dir $name; if (Test-Path $f) { $now - ([DateTimeOffset](Get-Item $f).LastWriteTimeUtc).ToUnixTimeMilliseconds() } else { $null } }",
        $"if (Test-Path (Join-Path $dir '{ExitedByUserFile}')) {{ exit 0 }}",
        $"$u = Age '{UpdatingFile}'; if ($u -ne $null -and $u -lt 1800000) {{ exit 0 }}",
        $"$hb = Join-Path $dir '{HeartbeatFile}'",
        "if (-not (Test-Path $hb)) { exit 0 }",
        "$parts = ((Get-Content $hb -TotalCount 1) -split ' ')",
        "$hbPid = [int]$parts[0]; $hbAt = [long]$parts[1]",
        "$boot = ([DateTimeOffset](Get-CimInstance Win32_OperatingSystem).LastBootUpTime).ToUnixTimeMilliseconds()",
        "if ($hbAt -lt $boot) { exit 0 }",
        $"$user = {Q(user)}",
        "try { $signedIn = @(Get-Process -Name explorer -IncludeUserName -ErrorAction Stop | Where-Object { $_.UserName -eq $user }).Count -gt 0 } catch { $signedIn = $false }",
        "if (-not $signedIn) { Remove-Item (Join-Path $dir 'suspect'); exit 0 }",
        "$procs = @(Get-Process -Name DeviceMaster)",
        "$bad = $null",
        "if ($procs.Count -eq 0) { $bad = 'not running' }",
        "elseif (($now - $hbAt) -gt 300000 -and ($procs | Where-Object { $_.Id -eq $hbPid })) { $bad = 'no heartbeat for ' + [int](($now - $hbAt) / 1000) + ' s' }",
        "$suspect = Join-Path $dir 'suspect'",
        "if (-not $bad) { Remove-Item $suspect; exit 0 }",
        "$s = Age 'suspect'",
        "if ($s -eq $null -or $s -gt 900000) { Set-Content $suspect $bad; exit 0 }",
        "$last = Age 'last-restart'; if ($last -ne $null -and $last -lt 600000) { exit 0 }",
        "Remove-Item $suspect",
        "Set-Content (Join-Path $dir 'last-restart') $bad",
        "Log ('restarting DeviceMaster (' + $bad + ')')",
        $"& $st /End /TN {Q(StartupTaskName)} | Out-Null",
        "Get-Process -Name DeviceMaster | Stop-Process -Force",
        "Start-Sleep -Seconds 3",
        $"& $st /Run /TN {Q(StartupTaskName)} | Out-Null",
        $"if ($LASTEXITCODE -ne 0) {{ & $st /Run /TN {Q(RunTaskName)} | Out-Null }}",
        "");

    /// <summary>The task's command line (schtasks /TR is limited to 261 characters, hence a script file).</summary>
    public static string TaskCommand(string powershellPath, string scriptPath) =>
        $"\"{powershellPath}\" -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"";
}
