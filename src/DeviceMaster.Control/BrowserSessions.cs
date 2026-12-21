using System.Collections.Specialized;
using System.Security.Cryptography;
using System.Text;

namespace DeviceMaster.Control;

/// <summary>
/// Browser sign-in for the dashboards (#244). The operator pastes the token once; the page sends it to
/// <c>POST /api/session</c>, which answers with an <c>HttpOnly</c>, <c>SameSite=Strict</c> cookie holding a random
/// session id. Page script can never read the cookie, so script running in the page can't steal a credential that
/// works anywhere else, and the token itself is never stored in the browser. A write carrying only the cookie must
/// also be same-origin (<see cref="SameOrigin"/>): <c>SameSite</c> still sends it from another port of the same host.
/// Sessions live in memory (a restart signs everyone out) for <see cref="Lifetime"/>; only a hash of each id is kept.
/// </summary>
public sealed class BrowserSessions
{
    /// <summary>How long a sign-in lasts, however busy.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);

    /// <summary>Sign-ins kept at most; the oldest goes first.</summary>
    public const int MaxSessions = 256;

    private readonly Dictionary<string, DateTime> _expiry = new(StringComparer.Ordinal);
    private readonly object _lock = new();
    private readonly Func<DateTime> _now;

    /// <param name="cookieName">The cookie's name: distinct per server, because cookies aren't kept apart by port.</param>
    /// <param name="now">The clock (tests).</param>
    public BrowserSessions(string cookieName, Func<DateTime>? now = null)
    {
        CookieName = cookieName;
        _now = now ?? (() => DateTime.UtcNow);
    }

    public string CookieName { get; }

    /// <summary>Starts a session and returns its id (the cookie value). A secret: never log it.</summary>
    public string Create()
    {
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var now = _now();
        lock (_lock)
        {
            foreach (var gone in _expiry.Where(e => e.Value <= now).Select(e => e.Key).ToList())
            {
                _expiry.Remove(gone);
            }

            while (_expiry.Count >= MaxSessions)
            {
                _expiry.Remove(_expiry.MinBy(e => e.Value).Key);
            }

            _expiry[Hash(id)] = now + Lifetime;
        }

        return id;
    }

    /// <summary>
    /// Whether the request's <c>Cookie</c> header carries a live session of this server. Every cookie of that name is
    /// tried: a page on another port of the same host can plant a junk one, which must not hide the real one.
    /// </summary>
    public bool Valid(string? cookieHeader)
    {
        var keys = CookieValues(cookieHeader, CookieName).Where(v => v.Length > 0).Select(Hash).ToList();
        if (keys.Count == 0)
        {
            return false;
        }

        var now = _now();
        lock (_lock)
        {
            foreach (var key in keys)
            {
                if (!_expiry.TryGetValue(key, out var until))
                {
                    continue;
                }

                if (until > now)
                {
                    return true;
                }

                _expiry.Remove(key);
            }

            return false;
        }
    }

    /// <summary>
    /// The <c>Set-Cookie</c> value for a new session. <c>Secure</c> when the page was loaded over https (the browser's
    /// <c>Origin</c>, or the proxy's <c>X-Forwarded-Proto</c>): a browser drops a Secure cookie set over plain http.
    /// No Max-Age: it goes when the browser closes, and the server forgets it after <see cref="Lifetime"/> anyway.
    /// </summary>
    public string SetCookie(string id, NameValueCollection headers, bool secureConnection) =>
        $"{CookieName}={id}; Path=/; HttpOnly; SameSite=Strict"
        + (secureConnection || IsHttps(headers) ? "; Secure" : "");

    private static bool IsHttps(NameValueCollection headers) =>
        (headers["Origin"]?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ?? false)
        || string.Equals(headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a browser request comes from a page of this same origin (#244, CSRF): <c>Sec-Fetch-Site: same-origin</c>
    /// when the browser sends it (all current ones do), else an <c>Origin</c> whose host:port is the request's
    /// <c>Host</c>. Neither header: refused, so a cookie alone never authorises a request of unknown origin.
    /// </summary>
    public static bool SameOrigin(NameValueCollection headers)
    {
        if (headers["Sec-Fetch-Site"] is { Length: > 0 } site)
        {
            return site == "same-origin";
        }

        return headers["Origin"] is { Length: > 0 } origin
               && Uri.TryCreate(origin, UriKind.Absolute, out var o)
               && headers["Host"] is { Length: > 0 } host
               && string.Equals(o.Authority, host, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Every value of cookie <paramref name="name"/> in a <c>Cookie</c> header.</summary>
    public static IEnumerable<string> CookieValues(string? cookieHeader, string name)
    {
        if (cookieHeader is null)
        {
            yield break;
        }

        foreach (var part in cookieHeader.Split(';'))
        {
            var eq = part.IndexOf('=');
            if (eq > 0 && part[..eq].Trim() == name)
            {
                yield return part[(eq + 1)..].Trim();
            }
        }
    }

    private static string Hash(string id) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
}
