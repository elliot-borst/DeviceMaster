using System.Net.Sockets;
using System.Text;
using DeviceMaster.Control;

namespace DeviceMaster.App.Headless;

/// <summary>
/// systemd's notify protocol (#177), without libsystemd: one datagram to <c>$NOTIFY_SOCKET</c>. A no-op when the
/// variable is unset (Docker, a terminal). Units with <c>Type=notify</c> + <c>WatchdogSec=</c> get READY=1 once
/// the service runs and WATCHDOG=1 while its loop makes progress; systemd restarts the service when they stop.
/// </summary>
public static class SdNotify
{
    /// <summary>The socket path for a NOTIFY_SOCKET value: "@name" is the abstract namespace ("\0name"); null = none.</summary>
    public static string? EndpointPath(string? notifySocket) =>
        notifySocket is not { Length: > 0 } s ? null : s[0] == '@' ? "\0" + s[1..] : s;

    public static bool Send(string state)
    {
        if (EndpointPath(Environment.GetEnvironmentVariable("NOTIFY_SOCKET")) is not { } path)
        {
            return false;
        }

        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Dgram, ProtocolType.Unspecified);
            socket.SendTo(Encoding.UTF8.GetBytes(state), new UnixDomainSocketEndPoint(path));
            return true;
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}

/// <summary>
/// The headless process's watchdogs (#177): an in-process <see cref="ProgressWatchdog"/> that exits the process
/// when its loop makes no progress for 2 minutes (systemd's Restart=always or Docker's restart policy starts it
/// again), the systemd watchdog ping, and a heartbeat file for container health checks (docs/LINUX.md).
/// </summary>
public static class Supervision
{
    /// <summary>
    /// The heartbeat file of one role ("agent" or "hub"), in the temp folder (each container has its own), rewritten
    /// every 10 s while the loop makes progress: a container health check tests that it is under 2 minutes old.
    /// </summary>
    public static string HeartbeatPath(string role) => Path.Combine(Path.GetTempPath(), $"devicemaster-{role}.heartbeat");

    /// <summary>
    /// Starts the watchdog for one role. <paramref name="progress"/> is the main loop's last progress
    /// (<see cref="Environment.TickCount64"/>); <paramref name="extraBeats"/> are other loops judged the same way;
    /// <paramref name="release"/> hands the hardware back before a restart (bounded: it may be stuck itself).
    /// </summary>
    public static ProgressWatchdog Start(string role, Func<long> progress, IReadOnlyList<(string Name, Func<long?> Beat)> extraBeats,
        Action? release, Action<string> log, long staleMs = WatchdogPolicy.StaleMs)
    {
        long pingedProgress = -1, pingedAt = long.MinValue / 4;
        var heartbeat = HeartbeatPath(role);
        var beats = new List<(string Name, Func<long?> Beat)> { ($"the {role} loop", () => progress()) };
        beats.AddRange(extraBeats);
        var watchdog = new ProgressWatchdog(beats,
            suppressed: () => SignalWatcher.StopRequested ? "stopping" : null,
            onStale: reason =>
            {
                SdNotify.Send($"STATUS=frozen: {reason}");
                if (release is not null && !ProgressWatchdog.TryBounded(release, TimeSpan.FromSeconds(20)))
                {
                    log("watchdog: handing the hardware back timed out — exiting anyway (the hubs fall back to their own curves)");
                }

                ProgressWatchdog.ExitNow(1); // systemd (Restart=always) or Docker's restart policy starts us again
            },
            onHealthy: () =>
            {
                var now = Environment.TickCount64;
                var p = progress();
                if (WatchdogPolicy.ShouldPing(p, pingedProgress, now, pingedAt, 5_000) && SdNotify.Send("WATCHDOG=1"))
                {
                    pingedProgress = p;
                    pingedAt = now;
                }

                try
                {
                    File.WriteAllText(heartbeat, DateTime.UtcNow.ToString("O"));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // no writable temp folder: only the health check misses it
                }
            },
            log: log,
            checkMs: 10_000,
            staleMs: staleMs);
        watchdog.Start();
        SdNotify.Send("READY=1");
        return watchdog;
    }
}
