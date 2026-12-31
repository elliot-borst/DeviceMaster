using System.Globalization;
using DeviceMaster.Devices.Elgato;
using Serilog;

namespace DeviceMaster.App.Commands;

/// <summary>
/// CLI for the Elgato Wave Neo's light (#76), through Wave Link's driver.
/// <list type="bullet">
/// <item><c>neo status</c> — the light's level now</item>
/// <item><c>neo set PERCENT</c> — set the light, 0 (off) to 100; mute and gain stay as they are</item>
/// </list>
/// </summary>
internal static class NeoCommands
{
    public static int Run(string[] args)
    {
        using var neo = WaveNeoController.TryOpen();
        if (neo is null)
        {
            Log.Error("No Wave Neo found (it needs Wave Link's driver and the mic plugged in).");
            return 1;
        }

        Log.Information("{Name}: light {Percent} %", neo.Name, Percent(neo.ReadLevel()));
        var sub = args.Length > 1 ? args[1].ToLowerInvariant() : "status";
        if (sub == "status")
        {
            return 0;
        }

        if (sub != "set" || args.Length < 3
            || !int.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var percent)
            || percent is < 0 or > 100)
        {
            Log.Error("Usage: neo status | neo set PERCENT (0-100)");
            return 1;
        }

        var wrote = neo.SetLevel((byte)(percent * 255 / 100));
        Log.Information(wrote ? "Light set to {Percent} %" : "Light already at {Percent} %", Percent(neo.ReadLevel()));
        return 0;
    }

    private static int Percent(byte level) => (int)Math.Round(level * 100 / 255.0);
}
