using System.Security.Cryptography;
using System.Text;

namespace DeviceMaster.Control;

/// <summary>
/// One automation allowed to change fleet settings without a signed-in tailnet user (#83): an agent
/// or a scheduled job ("blackout at night"). Its token lives in a file; the hub never logs it.
/// </summary>
public sealed record HubAutomation
{
    /// <summary>Shown in the audit log as "&lt;Name&gt; (automation)".</summary>
    public string Name { get; init; } = "";

    /// <summary>File holding the bearer token (mounted read-only into the hub). Never the token itself.</summary>
    public string TokenFile { get; init; } = "";
}

/// <summary>
/// The automation tokens a hub accepts (#83). A request carrying <c>Authorization: Bearer &lt;token&gt;</c>
/// for one of them counts as that automation's user, with the same reach as a signed-in tailnet user
/// on the hub's own page: fleet settings and power, every change audited under its name. Peer
/// (hub-to-hub) endpoints stay peer-token only. Revoke one by deleting its token file and restarting.
/// </summary>
public sealed class HubAutomations
{
    /// <summary>Tokens shorter than this are refused at load: a guessable token is worse than none.</summary>
    public const int MinimumTokenLength = 32;

    private readonly List<(string User, byte[] Token)> _entries = [];

    /// <summary>Names of the automations whose token loaded (for the startup log).</summary>
    public IReadOnlyList<string> Names => _entries.Select(e => e.User).ToList();

    public int Count => _entries.Count;

    /// <summary>
    /// Loads each automation's token file; entries without a name or a readable, long enough token are
    /// skipped and reported through <paramref name="problem"/>.
    /// </summary>
    public static HubAutomations Load(IEnumerable<HubAutomation> automations, Action<string>? problem = null)
    {
        var result = new HubAutomations();
        foreach (var a in automations)
        {
            string? token = null;
            try
            {
                token = a.TokenFile.Length > 0 && File.Exists(a.TokenFile) ? File.ReadAllText(a.TokenFile).Trim() : null;
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            if (a.Name.Trim().Length == 0 || token is null || token.Length < MinimumTokenLength)
            {
                problem?.Invoke($"hub: automation '{a.Name}' skipped (needs a name and a readable token of {MinimumTokenLength}+ characters)");
                continue;
            }

            result.Add(a.Name, token);
        }

        return result;
    }

    /// <summary>Adds an automation directly (tests, and callers that hold the token already).</summary>
    public void Add(string name, string token) => _entries.Add(($"{name.Trim()} (automation)", Encoding.UTF8.GetBytes(token)));

    /// <summary>
    /// The automation's user name for an <c>Authorization</c> header value, or null when it isn't a
    /// bearer token one of them holds. Compared in constant time.
    /// </summary>
    public string? Resolve(string? authorization)
    {
        if (_entries.Count == 0 || authorization is null || !authorization.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            return null;
        }

        var presented = Encoding.UTF8.GetBytes(authorization["Bearer ".Length..].Trim());
        string? match = null;
        foreach (var (user, token) in _entries)
        {
            // check every entry (no early exit) so timing doesn't hint which one exists
            if (CryptographicOperations.FixedTimeEquals(presented, token))
            {
                match ??= user;
            }
        }

        return match;
    }
}

/// <summary>
/// The hub's operator token (#145, SecurityStack audit 2026-12-12). A human operator's writes from the
/// dashboard carry this bearer token; the <c>Tailscale-User-Login</c> header still names them for the
/// audit log but no longer grants authority, because any process that can reach the hub's loopback port
/// can forge that header (most sharply on a native hub where every local process shares loopback). The
/// token is loaded from a file, or generated and persisted there (0600) if none exists, so writes are
/// always gated and the hub can never silently fall back to trusting the header alone. Compared in
/// constant time; never logged.
/// </summary>
public sealed class HubOperatorToken
{
    /// <summary>Tokens shorter than this in a configured file are rejected and a fresh one generated.</summary>
    public const int MinimumTokenLength = 32;

    private readonly byte[] _token;

    /// <summary>The file the token lives in (the operator reads it to paste into the dashboard).</summary>
    public string FilePath { get; }

    private HubOperatorToken(byte[] token, string filePath)
    {
        _token = token;
        FilePath = filePath;
    }

    /// <summary>True only for <c>Authorization: Bearer &lt;the operator token&gt;</c>. Constant-time.</summary>
    public bool Matches(string? authorization)
    {
        if (authorization is null || !authorization.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(authorization["Bearer ".Length..].Trim()), _token);
    }

    /// <summary>
    /// The <c>Authorization</c> header value that carries this token (#238: the Windows app's Fleet page adds it to its
    /// requests to this PC's own hub while the shared hub address is down). A secret: never log it or put it in a URL.
    /// </summary>
    public string AuthorizationHeader() => "Bearer " + Encoding.UTF8.GetString(_token);

    /// <summary>
    /// Loads the token from <paramref name="file"/> when it holds a long-enough one; otherwise generates
    /// a random token, writes it to <paramref name="file"/> (created atomically, owner-only on Unix) and
    /// returns that. A too-short or unreadable file is replaced. Never logs the token itself.
    /// </summary>
    public static HubOperatorToken LoadOrCreate(string file, Action<string>? log = null)
    {
        try
        {
            if (File.Exists(file))
            {
                var existing = File.ReadAllText(file).Trim();
                if (existing.Length >= MinimumTokenLength)
                {
                    return new HubOperatorToken(Encoding.UTF8.GetBytes(existing), file);
                }

                log?.Invoke($"hub: operator token file {file} is too short — generating a new one ({MinimumTokenLength}+ chars)");
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)); // 48 hex chars
        WriteTokenFile(file, token);
        log?.Invoke($"hub: operator token written to {file} — paste it into the dashboard to make changes");
        return new HubOperatorToken(Encoding.UTF8.GetBytes(token), file);
    }

    private static void WriteTokenFile(string path, string token)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (dir is { Length: > 0 })
        {
            Directory.CreateDirectory(dir);
        }

        // atomic create, owner-only on Unix (mirrors AgentToken, SecurityStack #41 token-file-race fix)
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var fs = new FileStream(path, options);
        fs.Write(Encoding.UTF8.GetBytes(token + "\n"));
    }
}
