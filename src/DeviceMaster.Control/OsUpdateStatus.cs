using System.Text.Json;

namespace DeviceMaster.Control;

/// <summary>
/// Operating-system updates waiting on a machine (#129), as its agent reports them. DeviceMaster only
/// reports: it never installs OS updates. Linux hosts write it as <c>os-updates.json</c> into the agent's
/// shared folder (<c>scripts/update-helper/os-updates-status.sh</c>); the Windows app asks Windows Update.
/// </summary>
public sealed record OsUpdateStatus
{
    /// <summary>A machine counts as behind when updates have waited this long since its last update.</summary>
    public const int BehindAfterDays = 14;

    /// <summary>A report older than this is shown as stale (the checker stopped running).</summary>
    public const int StaleAfterDays = 2;

    /// <summary>Operating system, e.g. "Ubuntu 26.04.1 LTS", "CachyOS", "Unraid".</summary>
    public string? Os { get; init; }

    /// <summary>Running OS version where it matters (Unraid, Windows build).</summary>
    public string? Version { get; init; }

    /// <summary>Packages / updates waiting (null = not known).</summary>
    public int? Pending { get; init; }

    /// <summary>How many of those are security updates (null = the OS doesn't say).</summary>
    public int? Security { get; init; }

    /// <summary>A newer OS release than the running one (Unraid's own update check), else null.</summary>
    public string? Available { get; init; }

    /// <summary>Updates are installed but need a restart to take effect.</summary>
    public bool RebootRequired { get; init; }

    /// <summary>When the machine last installed updates (null = not known).</summary>
    public DateTimeOffset? LastUpdated { get; init; }

    /// <summary>When this report was made.</summary>
    public DateTimeOffset? CheckedAt { get; init; }

    /// <summary>Why the check failed, if it did (the other fields may then be empty).</summary>
    public string? Error { get; init; }

    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Reads a host's os-updates.json; null when it is missing or unreadable.</summary>
    public static OsUpdateStatus? ReadFile(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<OsUpdateStatus>(File.ReadAllText(path), ReadOptions) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>The report is too old to trust (the host's checker has stopped).</summary>
    public bool IsStale(DateTimeOffset now) => CheckedAt is not { } c || (now - c).TotalDays > StaleAfterDays;

    /// <summary>
    /// Whether the fleet page should warn: security updates waiting, a restart pending, a newer OS release,
    /// or updates that have waited more than <see cref="BehindAfterDays"/> days since the last update.
    /// A stale report doesn't warn on its own (it says so in <see cref="Summary"/>).
    /// </summary>
    public bool IsBehind(DateTimeOffset now) =>
        !IsStale(now) && (Security > 0 || RebootRequired || Available is not null
                          || (Pending > 0 && (LastUpdated is not { } last || (now - last).TotalDays > BehindAfterDays)));

    /// <summary>One line for the fleet page, e.g. "23 updates (2 security) · updated 3 d ago · restart pending".</summary>
    public string Summary(DateTimeOffset now)
    {
        if (Error is { Length: > 0 } && Pending is null && Available is null)
        {
            return $"update check failed: {Error}";
        }

        var parts = new List<string>();
        if (Available is { } newer)
        {
            parts.Add($"{Os ?? "OS"} {newer} available" + (Version is { } v ? $" (running {v})" : ""));
        }

        if (Pending is { } n)
        {
            parts.Add(n == 0 ? "up to date"
                : $"{n} update{(n == 1 ? "" : "s")}" + (Security > 0 ? $" ({Security} security)" : ""));
        }

        if (LastUpdated is { } last)
        {
            parts.Add($"updated {Ago(now - last)}");
        }

        if (RebootRequired)
        {
            parts.Add("restart pending");
        }

        if (IsStale(now))
        {
            parts.Add(CheckedAt is { } c ? $"last checked {Ago(now - c)}" : "never checked");
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : "no update information";
    }

    private static string Ago(TimeSpan span) =>
        span.TotalDays >= 1 ? $"{(int)span.TotalDays} d ago"
        : span.TotalHours >= 1 ? $"{(int)span.TotalHours} h ago"
        : "just now";
}
