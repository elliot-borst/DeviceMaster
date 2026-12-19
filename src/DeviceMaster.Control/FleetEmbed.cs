namespace DeviceMaster.Control;

/// <summary>What the embedded fleet page may do with a navigation (#201).</summary>
public enum EmbedNavigation
{
    /// <summary>Stays in the embedded view: the hub's own pages.</summary>
    Allow,

    /// <summary>Not the hub: cancelled in the view and handed to the system browser.</summary>
    OpenExternally,

    /// <summary>Cancelled and dropped (file:, javascript:, data:, custom schemes …).</summary>
    Block,
}

/// <summary>
/// The decisions behind the Windows app's Fleet page (#201), which embeds the hub's single-page
/// fleet dashboard (the same page the phone and wall display show) in a WebView2. Pure, so tested:
/// where the hub is, what the view may navigate to, and where WebView2 keeps its profile.
/// </summary>
public static class FleetEmbed
{
    /// <summary>The fleet hub's conventional name on a tailnet: devicemaster.&lt;tailnet&gt;.ts.net.</summary>
    public const string HubHostName = "devicemaster";

    /// <summary>While the hub can't be reached, the Fleet page tries again this often.</summary>
    public static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(15);

    /// <summary>Where the WebView2 runtime can be installed from when Windows lacks it.</summary>
    public const string RuntimeDownloadUrl = "https://developer.microsoft.com/microsoft-edge/webview2/";

    /// <summary>
    /// The hub's address on a tailnet, e.g. <c>https://devicemaster.example-tailnet.ts.net</c>. It goes through
    /// <c>tailscale serve</c>, so the hub sees the signed-in tailnet user and accepts their changes (#170).
    /// </summary>
    public static string ConventionalHubUrl(string tailnetSuffix) =>
        $"https://{HubHostName}.{tailnetSuffix.Trim().Trim('.')}";

    /// <summary>
    /// The page to open for a configured hub address: an absolute http(s) URL with no query or fragment,
    /// ending in "/" so relative API paths resolve under it. Null when the address isn't usable.
    /// </summary>
    public static Uri? StartUri(string? hubUrl)
    {
        if (string.IsNullOrWhiteSpace(hubUrl)
            || !Uri.TryCreate(hubUrl.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || uri.Host.Length == 0
            || uri.UserInfo.Length > 0)
        {
            return null;
        }

        var path = uri.AbsolutePath.EndsWith('/') ? uri.AbsolutePath : uri.AbsolutePath + "/";
        return new UriBuilder(uri.Scheme, uri.Host, uri.Port, path).Uri;
    }

    /// <summary>The hub's fleet API under the start page: answering it means the hub is up (#33).</summary>
    public static Uri ProbeUri(Uri start) => new(start, "api/fleet/machines");

    /// <summary>
    /// Whether the embedded view may go to <paramref name="target"/>. Only the hub's own origin (scheme,
    /// host and port) stays in the view; other web and mail links go to the system browser; anything
    /// else is dropped. <c>about:blank</c>/<c>about:srcdoc</c> are inert and allowed (empty frames).
    /// </summary>
    public static EmbedNavigation Classify(Uri start, string? target)
    {
        if (string.IsNullOrWhiteSpace(target) || !Uri.TryCreate(target, UriKind.Absolute, out var uri))
        {
            return EmbedNavigation.Block;
        }

        if (uri.Scheme == "about")
        {
            return uri.AbsolutePath is "blank" or "srcdoc" ? EmbedNavigation.Allow : EmbedNavigation.Block;
        }

        if (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
        {
            return SameOrigin(start, uri) ? EmbedNavigation.Allow : EmbedNavigation.OpenExternally;
        }

        return uri.Scheme == Uri.UriSchemeMailto ? EmbedNavigation.OpenExternally : EmbedNavigation.Block;
    }

    /// <summary>Same scheme, host and (effective) port.</summary>
    public static bool SameOrigin(Uri a, Uri b) =>
        string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.IdnHost, b.IdnHost, StringComparison.OrdinalIgnoreCase)
        && a.Port == b.Port;

    /// <summary>
    /// WebView2's profile folder: %LOCALAPPDATA%\DeviceMaster\webview2. WebView2's default is a folder beside
    /// the exe, which is Program Files (#156): read-only to a non-elevated run, and no place for a browser profile.
    /// </summary>
    public static string UserDataFolder(string localAppData) =>
        Path.Combine(localAppData, "DeviceMaster", "webview2");
}
