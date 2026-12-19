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
}
