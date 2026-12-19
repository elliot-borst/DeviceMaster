using DeviceMaster.Core.Lighting;

namespace DeviceMaster.Control;

/// <summary>
/// Which DeviceMaster release first understands each lighting effect, and what an older machine
/// runs instead (#214). An agent older than an effect's release can't read its name (its JSON
/// reader throws on it), so a fleet push naming it would fail whole: the hub sends that machine the
/// fallback instead, with everything else unchanged, and the machine shows as "differs".
/// </summary>
public static class RgbEffectSupport
{
    /// <summary>Effect → (first release that knows it, what older machines get). Effects not listed are known everywhere.</summary>
    public static readonly IReadOnlyDictionary<RgbEffect, (int MinVersion, RgbEffect Fallback)> Table =
        new Dictionary<RgbEffect, (int, RgbEffect)>
        {
            // v165 shipped without it; the release that carries #214 is the first one after
            [RgbEffect.Christmas] = (166, RgbEffect.Rainbow),
        };

    /// <summary>The release number of a reported version ("165.0.0+abc" → 165); null when it can't be read.</summary>
    public static int? Major(string? version)
    {
        var head = (version ?? "").Split('+')[0].Split('.')[0].Trim();
        return int.TryParse(head, out var major) ? major : null;
    }

    /// <summary>
    /// The effect a machine on <paramref name="version"/> can run in place of <paramref name="effect"/>
    /// (the effect itself when it knows it). An unreadable version counts as too old.
    /// </summary>
    public static RgbEffect For(RgbEffect effect, string? version)
    {
        var major = Major(version);
        for (var hops = 0; hops < 8 && Table.TryGetValue(effect, out var support) && (major is null || major < support.MinVersion); hops++)
        {
            effect = support.Fallback;
        }

        return effect;
    }

    /// <summary><paramref name="profile"/> with its effect swapped for one <paramref name="version"/> knows; the same profile when nothing changes.</summary>
    public static FleetProfile ForVersion(FleetProfile profile, string? version)
    {
        var effect = For(profile.RgbEffect, version);
        return effect == profile.RgbEffect ? profile : profile with { RgbEffect = effect };
    }
}
