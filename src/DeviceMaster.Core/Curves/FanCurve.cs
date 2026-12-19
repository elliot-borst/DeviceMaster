using DeviceMaster.Core.Safety;

namespace DeviceMaster.Core.Curves;

public sealed record CurvePoint(double TemperatureC, int DutyPercent);

/// <summary>
/// A temperature→duty fan curve: linear interpolation between sorted points, flat beyond the
/// ends. Duties are clamped to [0, 100] at construction. Curve evaluation never sees invalid
/// temperatures — callers must gate readings through <see cref="SensorValidity"/> first and
/// apply the failsafe (100%) when a reading is missing or implausible.
/// </summary>
public sealed class FanCurve
{
    public IReadOnlyList<CurvePoint> Points { get; }

    public FanCurve(IEnumerable<CurvePoint> points)
    {
        Points = points
            .Select(p => p with { DutyPercent = SafetyGuard.ClampFanDuty(p.DutyPercent) })
            .OrderBy(p => p.TemperatureC)
            .ToList();

        if (Points.Count == 0)
        {
            throw new ArgumentException("A fan curve needs at least one point.");
        }
    }

    public int EvaluateDuty(double temperatureC)
    {
        if (temperatureC <= Points[0].TemperatureC)
        {
            return Points[0].DutyPercent;
        }

        for (var i = 1; i < Points.Count; i++)
        {
            var (right, left) = (Points[i], Points[i - 1]);
            if (temperatureC > right.TemperatureC)
            {
                continue;
            }

            var span = right.TemperatureC - left.TemperatureC;
            if (span <= 0)
            {
                return right.DutyPercent;
            }

            var fraction = (temperatureC - left.TemperatureC) / span;
            return SafetyGuard.ClampFanDuty(
                (int)Math.Round(left.DutyPercent + fraction * (right.DutyPercent - left.DutyPercent)));
        }

        return Points[^1].DutyPercent;
    }

    /// <summary>Factory curve for the CPU/GPU temperature sources (defined once, in <see cref="CurveRules"/>).</summary>
    public static FanCurve DefaultCpuGpu { get; } = new(CurveRules.Default);
}

/// <summary>Plausibility gate for temperature readings (failed sensors often read 0 or garbage).</summary>
public static class SensorValidity
{
    public static bool IsPlausibleTemperature(double? temperatureC) =>
        temperatureC is { } t && t > 0 && t <= 115;

    /// <summary>
    /// The GPU memory total at or below which the "VRAM" is an integrated GPU's carve-out from system RAM (#230,
    /// #235): typically 128 MB to 1 GB, and 2 GB is a common BIOS default for Ryzen 7000/9000 graphics. Shown as
    /// the GPU's own memory it would read as a misleading figure.
    /// </summary>
    public const double MinDedicatedVramGb = 2.0;

    /// <summary>
    /// GPU memory used/total in GB, cleaned for display (#230): both null when the total is at or under
    /// <see cref="MinDedicatedVramGb"/> or unreadable; the used figure null when it is negative or above the total.
    /// A missing total leaves the used figure as it is.
    /// </summary>
    public static (double? UsedGb, double? TotalGb) DedicatedVram(double? usedGb, double? totalGb)
    {
        if (totalGb is { } total && (!double.IsFinite(total) || total <= MinDedicatedVramGb))
        {
            return (null, null);
        }

        var used = usedGb is { } u && double.IsFinite(u) && u >= 0 && (totalGb is null || u <= totalGb.Value) ? usedGb : null;
        return (used, totalGb);
    }
}
