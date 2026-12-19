using DeviceMaster.Core.Lighting;
using DeviceMaster.Devices.CorsairLink;

namespace DeviceMaster.Control;

/// <summary>
/// Streams effect frames (Rainbow or GTA 6) to Corsair iCUE LINK hubs. The hubs have no built-in effects in
/// software mode, so frames go out from this background thread at ~15 fps while the control
/// loop keeps its 1 Hz duty/telemetry cadence. Each frame is one atomic hub operation
/// (<see cref="LinkHub.ApplyLedColors"/> holds the hub's I/O lock), so frames slot in between
/// the loop's own hub operations without interleaving their commands.
/// Used by the desktop <see cref="ControlLoop"/> and the headless loop alike.
/// </summary>
public sealed class HubRainbowAnimator : IDisposable
{
    private const int FrameMs = 66;
    private const int FailureBackoffMs = 3_000;
    private const int QuietLogEvery = 20; // log a failing hub's retries once a minute (20 × 3 s)

    private readonly Func<IReadOnlyList<LinkHub>> _hubs;
    private readonly Action<string>? _log;
    private readonly HubColorRecovery? _recovery;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, long> _retryAt = [];
    private readonly Dictionary<string, int> _failStreak = [];
    private readonly Thread _thread;
    private volatile Settings? _settings;

    private sealed record Settings(RgbEffect Effect, int Speed, int Brightness);

    /// <param name="hubs">The hubs open right now (read every frame; the loop owns the list).</param>
    /// <param name="recovery">Told about every frame's outcome, so a hub stuck refusing frames gets
    /// its session reopened or its USB port power-cycled by the loop (#184).</param>
    public HubRainbowAnimator(Func<IReadOnlyList<LinkHub>> hubs, Action<string>? log, HubColorRecovery? recovery = null)
    {
        _hubs = hubs;
        _log = log;
        _recovery = recovery;
        _thread = new Thread(Run) { IsBackground = true, Name = "DeviceMaster rainbow", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>True while frames are being streamed (the loop then leaves hub colours alone).</summary>
    public bool Active => _settings is not null;

    /// <summary>Start, retune or stop the rainbow from the current settings (called every loop tick).</summary>
    public void Update(ControlSettings settings) =>
        _settings = settings.AnimatedActive ? new Settings(settings.RgbEffect, settings.RgbSpeed, Math.Clamp(settings.RgbBrightness, 0, 100)) : null;

    private void Run()
    {
        var token = _cts.Token;
        while (!token.IsCancellationRequested)
        {
            var started = Environment.TickCount64;
            if (_settings is { } settings)
            {
                var phase = RainbowEffect.PhaseAt(started, settings.Speed);
                foreach (var hub in _hubs())
                {
                    if (started < _retryAt.GetValueOrDefault(hub.SerialNumber)
                        || _recovery?.IsClosing(hub) == true) // the loop is about to close it (#184)
                    {
                        continue;
                    }

                    try
                    {
                        // TotalLeds is 0 until the hub's colour path is built (the first colour
                        // write sizes it). Starting in Rainbow means no static colour ever went out,
                        // so the hub was skipped forever and stayed dark — an empty write builds
                        // the path (one black frame) and the next frame is the real one.
                        hub.ApplyLedColors(hub.TotalLeds == 0
                            ? ReadOnlySpan<byte>.Empty
                            : RainbowEffect.FanFrame(hub.LedCountsInOrder, phase, settings.Brightness, settings.Effect, RainbowEffect.SeedOf(hub.SerialNumber)));
                        if (_failStreak.Remove(hub.SerialNumber))
                        {
                            _log?.Invoke($"rainbow: hub {Short(hub.SerialNumber)}… frames flowing again");
                        }

                        _recovery?.NoteSuccess(hub);
                    }
                    catch (Exception ex)
                    {
                        // back this hub off for a moment; a hub stuck failing is escalated by the
                        // recovery (session reopen, then a USB power cycle), which the loop carries out
                        _retryAt[hub.SerialNumber] = started + FailureBackoffMs;
                        var streak = _failStreak[hub.SerialNumber] = _failStreak.GetValueOrDefault(hub.SerialNumber) + 1;
                        _recovery?.NoteFailure(hub, ex, "rainbow");

                        // the first failure of a run, then once a minute: a stuck hub must not flood the log
                        if (streak == 1 || streak % QuietLogEvery == 0)
                        {
                            _log?.Invoke($"rainbow: hub {Short(hub.SerialNumber)}… frame failed ({ex.Message}) — retrying in 3 s"
                                + (streak > 1 ? $" ({streak} failures in a row)" : ""));
                        }
                    }
                }
            }

            // idle: check for a newly enabled rainbow four times a second
            var wait = FrameMs - (int)(Environment.TickCount64 - started);
            token.WaitHandle.WaitOne(_settings is null ? 250 : Math.Max(wait, 5));
        }
    }

    private static string Short(string serial) => serial[..Math.Min(8, serial.Length)];

    public void Dispose()
    {
        _settings = null;
        _cts.Cancel();
        _thread.Join(1_000);
        _cts.Dispose();
    }
}
