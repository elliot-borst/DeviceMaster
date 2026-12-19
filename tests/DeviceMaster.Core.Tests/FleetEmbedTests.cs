using DeviceMaster.Control;

namespace DeviceMaster.Core.Tests;

/// <summary>#201: the Windows app's Fleet page embeds the hub's dashboard — where it points and what it may open.</summary>
public sealed class FleetEmbedTests
{
    private static readonly Uri Hub = FleetEmbed.StartUri("https://devicemaster.example-tailnet.ts.net")!;

    [Theory]
    [InlineData("example-tailnet.ts.net", "https://devicemaster.example-tailnet.ts.net")]
    [InlineData("example-tailnet.ts.net.", "https://devicemaster.example-tailnet.ts.net")]
    [InlineData(" example-tailnet.ts.net ", "https://devicemaster.example-tailnet.ts.net")]
    public void ConventionalHubUrl_IsDevicemasterOnTheTailnet(string suffix, string expected) =>
        Assert.Equal(expected, FleetEmbed.ConventionalHubUrl(suffix));

    [Theory]
    [InlineData("https://devicemaster.example-tailnet.ts.net", "https://devicemaster.example-tailnet.ts.net/")]
    [InlineData("https://devicemaster.example-tailnet.ts.net/", "https://devicemaster.example-tailnet.ts.net/")]
    [InlineData("  https://hub.example:8443/fleet  ", "https://hub.example:8443/fleet/")]
    [InlineData("http://100.64.0.1:5080/?x=1#top", "http://100.64.0.1:5080/")]
    public void StartUri_NormalisesTheHubAddress(string configured, string expected) =>
        Assert.Equal(expected, FleetEmbed.StartUri(configured)!.AbsoluteUri);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("devicemaster.example-tailnet.ts.net")]
    [InlineData("file:///C:/Windows/System32")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://hub.example/")]
    [InlineData("https://user:pass@hub.example/")]
    public void StartUri_RejectsAddressesThatArentAWebHub(string? configured) =>
        Assert.Null(FleetEmbed.StartUri(configured));

    [Fact]
    public void ProbeUri_IsTheFleetApiUnderTheStartPage()
    {
        Assert.Equal("https://devicemaster.example-tailnet.ts.net/api/fleet/machines", FleetEmbed.ProbeUri(Hub).AbsoluteUri);
        Assert.Equal("https://hub.example:8443/fleet/api/fleet/machines",
            FleetEmbed.ProbeUri(FleetEmbed.StartUri("https://hub.example:8443/fleet")!).AbsoluteUri);
    }

    [Theory]
    [InlineData("https://devicemaster.example-tailnet.ts.net/")]
    [InlineData("https://devicemaster.example-tailnet.ts.net/cooling")]
    [InlineData("https://DeviceMaster.Example-Tailnet.ts.net/machines/a?b=c#d")]
    [InlineData("https://devicemaster.example-tailnet.ts.net:443/lighting")]
    [InlineData("about:blank")]
    [InlineData("about:srcdoc")]
    public void Classify_KeepsTheHubsOwnPagesInTheView(string target) =>
        Assert.Equal(EmbedNavigation.Allow, FleetEmbed.Classify(Hub, target));

    [Theory]
    [InlineData("https://github.com/elliot-borst/DeviceMaster")]
    [InlineData("http://devicemaster.example-tailnet.ts.net/")]          // same host, other scheme
    [InlineData("https://devicemaster.example-tailnet.ts.net:8443/")]    // same host, other port
    [InlineData("https://devicemaster.example-tailnet.ts.net.evil.example/")]
    [InlineData("https://evil.example/?u=https://devicemaster.example-tailnet.ts.net/")]
    [InlineData("mailto:someone@example.com")]
    public void Classify_SendsEverythingElseOnTheWebToTheSystemBrowser(string target) =>
        Assert.Equal(EmbedNavigation.OpenExternally, FleetEmbed.Classify(Hub, target));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/relative/path")]
    [InlineData("javascript:alert(document.cookie)")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("about:settings")]
    [InlineData("ms-settings:windowsupdate")]
    [InlineData("edge://settings")]
    public void Classify_DropsEverythingThatIsntTheWeb(string? target) =>
        Assert.Equal(EmbedNavigation.Block, FleetEmbed.Classify(Hub, target));

    [Fact]
    public void Classify_UsesThePortOfAHubOnANonStandardPort()
    {
        var hub = FleetEmbed.StartUri("http://100.64.0.1:5080")!;
        Assert.Equal(EmbedNavigation.Allow, FleetEmbed.Classify(hub, "http://100.64.0.1:5080/api/fleet/machines"));
        Assert.Equal(EmbedNavigation.OpenExternally, FleetEmbed.Classify(hub, "http://100.64.0.1/"));
    }

    [Fact]
    public void UserDataFolder_IsUnderLocalAppData()
    {
        var local = Path.Combine("C:", "Users", "someone", "AppData", "Local");
        Assert.Equal(Path.Combine(local, "DeviceMaster", "webview2"), FleetEmbed.UserDataFolder(local));
    }

    [Fact]
    public void RetryInterval_IsFifteenSeconds() => Assert.Equal(TimeSpan.FromSeconds(15), FleetEmbed.RetryInterval);
    // ---------- #238: fall back to this PC's own hub while the shared address is down ----------

    private static readonly Uri Local = FleetEmbed.LocalHubUri(27080);

    [Fact]
    public void LocalHubUri_IsLoopbackHttpOnThePort()
    {
        Assert.Equal("http://127.0.0.1:27080/", Local.AbsoluteUri);
        Assert.True(FleetEmbed.IsLoopbackHub(Local));
        Assert.Equal("http://127.0.0.1:27080/api/fleet/machines", FleetEmbed.ProbeUri(Local).AbsoluteUri);
    }

    [Theory]
    [InlineData(true, true, FleetSource.Shared)]
    [InlineData(true, false, FleetSource.Shared)]   // the shared address always wins
    [InlineData(false, true, FleetSource.Local)]    // shared down: this PC's hub
    [InlineData(false, false, FleetSource.None)]    // nothing answers: the offline panel
    public void Pick_PrefersTheSharedAddressThenThisPcsHub(bool shared, bool local, FleetSource expected) =>
        Assert.Equal(expected, FleetEmbed.Pick(shared, local));

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(5, true)]
    public void SwitchBack_WaitsForTheSharedAddressToAnswerTwiceInARow(int streak, bool expected) =>
        Assert.Equal(expected, FleetEmbed.SwitchBack(streak));

    [Theory]
    [InlineData("http://127.0.0.1:27080/", true)]
    [InlineData("http://localhost:27080/", true)]
    [InlineData("http://[::1]:27080/", true)]
    [InlineData("https://127.0.0.1:27080/", false)]                       // not how the local hub listens
    [InlineData("http://100.64.0.1:27080/", false)]                       // another machine
    [InlineData("https://devicemaster.example-tailnet.ts.net/", false)]
    public void IsLoopbackHub_OnlyPlainHttpOnThisPc(string hub, bool expected) =>
        Assert.Equal(expected, FleetEmbed.IsLoopbackHub(new Uri(hub)));

    [Fact]
    public void RequestFilter_CoversTheLocalHubsOriginOnly() =>
        Assert.Equal("http://127.0.0.1:27080/*", FleetEmbed.RequestFilter(Local));

    [Theory]
    [InlineData("http://127.0.0.1:27080/", null)]                                  // the page itself
    [InlineData("http://127.0.0.1:27080/api/fleet/settings/lighting", "")]
    [InlineData("http://127.0.0.1:27080/api/fleet/machines/a/power", "http://127.0.0.1:27080")] // the page's own write
    public void AttachOperatorToken_ToTheLocalHubsOwnRequests(string request, string? origin) =>
        Assert.True(FleetEmbed.AttachOperatorToken(Local, showingLocal: true, request, origin));

    [Theory]
    [InlineData("https://devicemaster.example-tailnet.ts.net/api/fleet/settings/lighting", null)] // the shared hub
    [InlineData("http://127.0.0.1:27081/api/hub/v1/state", null)]                              // other port (peer API)
    [InlineData("https://127.0.0.1:27080/", null)]                                             // other scheme
    [InlineData("http://localhost:27080/", null)]                                              // other host name
    [InlineData("http://127.0.0.1:27080.evil.example/", null)]
    [InlineData("http://user:pass@127.0.0.1:27080/", null)]
    [InlineData("http://127.0.0.1:27080/api/fleet/settings/lighting", "https://evil.example")]  // cross-origin write
    [InlineData("http://127.0.0.1:27080/api/fleet/settings/lighting", "https://devicemaster.example-tailnet.ts.net")]
    [InlineData("http://127.0.0.1:27080/api/fleet/settings/lighting", "null")]                 // sandboxed / opaque
    [InlineData("not a url", null)]
    [InlineData(null, null)]
    public void AttachOperatorToken_NeverToAnythingElse(string? request, string? origin) =>
        Assert.False(FleetEmbed.AttachOperatorToken(Local, showingLocal: true, request, origin));

    [Fact]
    public void AttachOperatorToken_OnlyWhileTheLocalHubIsShown()
    {
        Assert.False(FleetEmbed.AttachOperatorToken(Local, showingLocal: false, "http://127.0.0.1:27080/", null));
        Assert.False(FleetEmbed.AttachOperatorToken(null, showingLocal: true, "http://127.0.0.1:27080/", null));
        // a "local" hub that isn't on loopback never gets it, even for its own origin
        var remote = new Uri("http://100.64.0.1:27080/");
        Assert.False(FleetEmbed.AttachOperatorToken(remote, showingLocal: true, "http://100.64.0.1:27080/", null));
    }

    [Fact]
    public void FallbackNote_SaysWhichHubAndWhereChangesGo()
    {
        var standby = FleetEmbed.FallbackNote("this-pc", selfActive: false, activeHub: "server-b");
        Assert.Contains("this-pc", standby);
        Assert.Contains("Changes go to the active hub, server-b", standby);
        Assert.Contains("this-pc", FleetEmbed.FallbackNote("this-pc", selfActive: true, activeHub: null));
        Assert.Contains("the active hub now", FleetEmbed.FallbackNote("this-pc", selfActive: true, activeHub: null));
        Assert.Contains("No hub is active yet", FleetEmbed.FallbackNote("this-pc", selfActive: false, activeHub: null));
    }
}
