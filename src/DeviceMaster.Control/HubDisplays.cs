using System.Text.Json;

namespace DeviceMaster.Control;

/// <summary>
/// An Android kiosk display the hub drives (#160): a tablet running the DeviceMaster kiosk app,
/// whose API (port 27004, <c>/api/v1/</c>, bearer token) shows one page full-screen.
/// </summary>
public sealed record HubDisplay
{
    /// <summary>Display name shown on the hub.</summary>
    public string Name { get; init; } = "";

    /// <summary>Base address of the kiosk API, e.g. <c>http://100.64.1.9:27004</c>.</summary>
    public string Url { get; init; } = "";

    /// <summary>File holding the display's API token (mounted read-only into the hub). Never the token itself.</summary>
    public string TokenFile { get; init; } = "";

    /// <summary>
    /// Whether the display follows the fleet's Blackout: dark while the fleet is in Blackout, lit again
    /// when it leaves. Only applies while the fleet manages lighting.
    /// </summary>
    public bool FollowBlackout { get; init; } = true;
}

/// <summary>What a kiosk display reports (<c>GET /api/v1/status</c>).</summary>
public sealed record KioskStatus
{
    public string Url { get; init; } = "";
    public int Brightness { get; init; }
    public bool ScreenOn { get; init; }
    public bool Blackout { get; init; }
    public bool Lit { get; init; }
    public string Orientation { get; init; } = "portrait";
    public int? BatteryPercent { get; init; }
    public bool Charging { get; init; }
    public bool Interactive { get; init; }
    public string? Version { get; init; }
}

/// <summary>What the hub last knew about one display.</summary>
public sealed record DisplaySnapshot
{
    public string Name { get; init; } = "";
    public bool Online { get; init; }
    public DateTime? LastSeenUtc { get; init; }
    public string? Error { get; init; }
    public KioskStatus? Status { get; init; }

    /// <summary>Whether it follows the fleet's Blackout.</summary>
    public bool FollowBlackout { get; init; }

    /// <summary>Why the last Blackout change failed, if it did.</summary>
    public string? SyncError { get; init; }
}

/// <summary>Checks a hub request to change a display before it is sent on (#160).</summary>
public static class DisplayRequests
{
    private static readonly HashSet<string> Orientations = ["portrait", "landscape", "auto"];

    /// <summary>
    /// The kiosk API body for a <c>PUT /api/fleet/displays/{name}</c>: url (http/https), brightness
    /// (0–100), screenOn, orientation. Blackout isn't set per display: it follows the fleet's.
    /// Returns null and a reason when the body isn't acceptable.
    /// </summary>
    public static (string? Body, string? Error) Validate(string json)
    {
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(json);
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return (null, "invalid JSON");
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            return (null, "expected a JSON object");
        }

        var output = new Dictionary<string, object>();
        foreach (var p in root.EnumerateObject())
        {
            switch (p.Name)
            {
                case "url" when p.Value.ValueKind == JsonValueKind.String
                                && Uri.TryCreate(p.Value.GetString(), UriKind.Absolute, out var u)
                                && u.Scheme is "http" or "https" && p.Value.GetString()!.Length <= 2048:
                    output["url"] = p.Value.GetString()!;
                    break;
                case "brightness" when p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out var b) && b is >= 0 and <= 100:
                    output["brightness"] = b;
                    break;
                case "screenOn" when p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                    output["screenOn"] = p.Value.GetBoolean();
                    break;
                case "orientation" when p.Value.ValueKind == JsonValueKind.String && Orientations.Contains(p.Value.GetString()!):
                    output["orientation"] = p.Value.GetString()!;
                    break;
                case "url" or "brightness" or "screenOn" or "orientation":
                    return (null, $"invalid {p.Name}");
                default:
                    return (null, $"unknown field: {p.Name}");
            }
        }

        return output.Count == 0 ? (null, "nothing to change") : (JsonSerializer.Serialize(output), null);
    }

    /// <summary>A short audit description of a validated body.</summary>
    public static string Describe(string body)
    {
        using var doc = JsonDocument.Parse(body);
        return string.Join(", ", doc.RootElement.EnumerateObject().Select(p => p.Name switch
        {
            "brightness" => $"brightness {p.Value.GetInt32()}%",
            "screenOn" => p.Value.GetBoolean() ? "screen on" : "screen off",
            "url" => $"page {p.Value.GetString()}",
            _ => $"{p.Name} {p.Value}",
        }));
    }
}
