using System.Net;
using System.Text;
using System.Text.Json;
using DeviceMaster.Control;
using Xunit;

namespace DeviceMaster.Core.Tests;

/// <summary>The hub's Android kiosk displays (#160): polling, following the fleet's Blackout, and requests.</summary>
public sealed class HubDisplayTests : IDisposable
{
    private const string Token = "kiosk-token";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"dm-display-{Guid.NewGuid():N}");
    private readonly FakeKiosk _kiosk = new();
    private readonly FleetStore _store;
    private readonly FleetHub _hub;

    public HubDisplayTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "token"), Token);
        _store = new FleetStore(Path.Combine(_dir, "fleet-state.json"));
        _hub = new FleetHub(new HubConfig
        {
            Displays = [new HubDisplay { Name = "Wall", Url = "http://kiosk.test:27004", TokenFile = Path.Combine(_dir, "token") }],
        }, handler: _kiosk, store: _store);
    }

    public void Dispose()
    {
        _hub.Dispose();
        Directory.Delete(_dir, true);
    }

    [Fact]
    public async Task ADisplayIsPolledWithItsToken()
    {
        await _hub.PollOnce();
        var d = Assert.Single(_hub.Displays);
        Assert.True(d.Online);
        Assert.Equal("https://page.test/", d.Status!.Url);
        Assert.Equal(72, d.Status.BatteryPercent);
        Assert.Equal(0, _kiosk.Puts);
    }

    [Fact]
    public async Task DisplaysAreLeftAloneWhileTheFleetDoesNotManageLighting()
    {
        _store.Update(s => s with { Profile = s.Profile with { Blackout = true } }, "t", "t");
        await _hub.PollOnce();
        Assert.Null(_hub.FleetBlackout);
        Assert.False(_kiosk.Blackout);
    }

    [Fact]
    public async Task DisplaysFollowTheFleetsBlackoutBothWays()
    {
        _store.Update(s => s with { Managed = [FleetSection.Lighting], Profile = s.Profile with { Blackout = true } }, "t", "t");
        await _hub.PollOnce();
        Assert.True(_kiosk.Blackout);
        Assert.True(_hub.Displays[0].Status!.Blackout);
        Assert.Equal(1, _kiosk.Puts);

        await _hub.PollOnce();
        Assert.Equal(1, _kiosk.Puts); // already dark: nothing sent

        _store.Update(s => s with { Profile = s.Profile with { Blackout = false } }, "t", "t");
        await _hub.PollOnce();
        Assert.False(_kiosk.Blackout);
        Assert.Equal(2, _kiosk.Puts);
    }

    [Fact]
    public async Task AStandbyHubNeverChangesADisplay()
    {
        _hub.IsActive = () => false;
        _store.Update(s => s with { Managed = [FleetSection.Lighting], Profile = s.Profile with { Blackout = true } }, "t", "t");
        await _hub.PollOnce();
        Assert.False(_kiosk.Blackout);
        Assert.True(_hub.Displays[0].Online);
    }

    [Fact]
    public async Task AnUnreachableDisplayGoesOffline()
    {
        _kiosk.Down = true;
        await _hub.PollOnce();
        Assert.False(_hub.Displays[0].Online);
        Assert.NotNull(_hub.Displays[0].Error);
    }

    [Fact]
    public async Task SetDisplaySendsTheBodyOn()
    {
        var (status, _) = await _hub.SetDisplayAsync("Wall", """{"brightness":30}""");
        Assert.Equal(200, status);
        Assert.Equal(30, _kiosk.Brightness);
        Assert.Equal(404, (await _hub.SetDisplayAsync("Nope", "{}")).Status);
    }

    [Theory]
    [InlineData("""{"brightness":40}""", """{"brightness":40}""")]
    [InlineData("""{"screenOn":false,"orientation":"landscape"}""", """{"screenOn":false,"orientation":"landscape"}""")]
    [InlineData("""{"url":"http://host:8420/?left"}""", """{"url":"http://host:8420/?left"}""")]
    public void ValidRequestsPassThrough(string json, string expected)
    {
        var (body, error) = DisplayRequests.Validate(json);
        Assert.Null(error);
        Assert.Equal(expected, body);
    }

    [Theory]
    [InlineData("""{"brightness":101}""")]
    [InlineData("""{"brightness":"50"}""")]
    [InlineData("""{"url":"javascript:alert(1)"}""")]
    [InlineData("""{"url":"file:///etc/passwd"}""")]
    [InlineData("""{"orientation":"sideways"}""")]
    [InlineData("""{"blackout":true}""")]
    [InlineData("""{}""")]
    [InlineData("""[1]""")]
    [InlineData("""not json""")]
    public void BadRequestsAreRefused(string json)
    {
        var (body, error) = DisplayRequests.Validate(json);
        Assert.Null(body);
        Assert.NotNull(error);
    }

    /// <summary>A kiosk API with just enough behaviour: status, partial display updates, bearer token.</summary>
    private sealed class FakeKiosk : HttpMessageHandler
    {
        public bool Blackout, Down;
        public int Brightness = 60, Puts;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Down)
            {
                throw new HttpRequestException("connection refused");
            }

            if (request.Headers.Authorization?.Parameter != Token)
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Put && path == "/api/v1/display")
            {
                Puts++;
                using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                if (doc.RootElement.TryGetProperty("blackout", out var b)) Blackout = b.GetBoolean();
                if (doc.RootElement.TryGetProperty("brightness", out var br)) Brightness = br.GetInt32();
                return Json(State());
            }

            return request.Method == HttpMethod.Get && path == "/api/v1/status"
                ? Json(State() + "") // status = display state plus battery
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private string State() =>
            $$"""{"url":"https://page.test/","brightness":{{Brightness}},"screenOn":true,"blackout":{{(Blackout ? "true" : "false")}},"lit":{{(!Blackout ? "true" : "false")}},"orientation":"portrait","batteryPercent":72,"charging":true,"interactive":true,"version":"153"}""";

        private static HttpResponseMessage Json(string body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
