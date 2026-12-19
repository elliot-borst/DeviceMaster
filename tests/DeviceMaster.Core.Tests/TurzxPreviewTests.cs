using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using DeviceMaster.Control;
using DeviceMaster.Hub;
using DeviceMaster.Lcd.Skia;
using SkiaSharp;

namespace DeviceMaster.Core.Tests;

/// <summary>
/// The Screens page's live preview (#213): the frame each screen was last sent, the agent's
/// <c>GET /api/v1/turzx/frame</c>, and the hub's cached <c>GET /api/fleet/machines/{name}/turzx/frame</c>.
/// </summary>
public sealed class TurzxPreviewTests : IDisposable
{
    private const string Token = "0123456789abcdef0123456789abcdef";
    private const string OpToken = "operator-token-0123456789abcdef0123456";

    private sealed class ScreenHost(bool turzx) : IAgentHost
    {
        public ControlStatus Status { get; } = new()
        {
            Running = true,
            Capabilities = new MachineCapabilities { MachineName = "screen-box", Turzx = turzx },
        };

        public TurzxPreview TurzxPreview { get; } = new();

        public FleetProfile ReadProfile() => new();

        public bool ApplyProfile(FleetProfile profile) => false;
    }

    private readonly string _dir = Directory.CreateTempSubdirectory("dm-turzx-preview-").FullName;
    private readonly List<HttpListener> _listeners = [];

    public void Dispose()
    {
        foreach (var l in _listeners)
        {
            try
            {
                l.Stop();
                l.Close();
            }
            catch
            {
            }
        }

        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch
        {
        }
    }

    // ---- the frame each screen was last sent ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANativeFrameComesBackUpright(bool flip)
    {
        // native portrait 480×1920: its top half is the landscape's left half (its right half when flipped)
        var native = new byte[TurzxPreviewImage.Width * TurzxPreviewImage.Height * 4];
        for (var row = 0; row < TurzxPreviewImage.Width; row++)
        {
            var red = row < TurzxPreviewImage.Width / 2;
            for (var col = 0; col < TurzxPreviewImage.Height; col++)
            {
                var i = (row * TurzxPreviewImage.Height + col) * 4;
                native[i] = red ? (byte)0 : (byte)255;     // B
                native[i + 1] = 0;                          // G
                native[i + 2] = red ? (byte)255 : (byte)0; // R
                native[i + 3] = 255;
            }
        }

        var preview = new TurzxPreview();
        preview.Native(native, flip);
        var (state, jpeg) = preview.Read();

        Assert.Equal(TurzxPreviewState.Frame, state);
        using var picture = SKBitmap.Decode(jpeg);
        Assert.Equal(1920, picture.Width);
        Assert.Equal(480, picture.Height);
        var left = picture.GetPixel(200, 240);
        var right = picture.GetPixel(1720, 240);
        Assert.True(flip ? right.Red > 200 && left.Blue > 200 : left.Red > 200 && right.Blue > 200, $"left {left}, right {right}");
    }

    [Fact]
    public void APortraitJpegIsTurnedToLandscapeAndALandscapeJpegPassesStraightThrough()
    {
        long now = 0;
        var preview = new TurzxPreview(() => now);
        preview.Portrait(TurzxDashboard.SolidJpeg(255, 255, 255), flip: false);
        using (var picture = SKBitmap.Decode(preview.Read().Jpeg))
        {
            Assert.Equal((1920, 480), (picture.Width, picture.Height));
        }

        var landscape = StubJpeg();
        preview.Landscape(landscape);
        Assert.Same(landscape, preview.Read().Jpeg); // already a JPEG: served at once, never an older encoding
    }

    [Fact]
    public void OffAndNothingAreStatesNotPictures()
    {
        var preview = new TurzxPreview();
        Assert.Equal((TurzxPreviewState.None, (byte[]?)null), preview.Read());

        preview.Landscape(StubJpeg());
        preview.Off();
        Assert.Equal((TurzxPreviewState.Off, (byte[]?)null), preview.Read());

        preview.Clear();
        Assert.Equal(TurzxPreviewState.None, preview.Read().State);
    }

    [Fact]
    public void AnEncodedPreviewIsReusedForAFewSeconds()
    {
        long now = 0;
        var preview = new TurzxPreview(() => now);
        preview.Portrait(TurzxDashboard.SolidJpeg(0, 0, 0), flip: false);
        var first = preview.Read().Jpeg;

        preview.Portrait(TurzxDashboard.SolidJpeg(255, 255, 255), flip: false); // the screen moves on…
        now += 1_000;
        Assert.Same(first, preview.Read().Jpeg);                               // …but no re-encode yet

        now += TurzxPreview.CacheMs;
        Assert.NotSame(first, preview.Read().Jpeg);
    }

    // ---- the agent's frame endpoint ----

    [Fact]
    public async Task TheAgentServesTheLastFrameAsAJpeg()
    {
        var host = new ScreenHost(turzx: true);
        var url = StartAgent(host, out _);
        using var client = new HttpClient();

        var none = await Get(client, $"{url}/api/v1/turzx/frame");
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        Assert.Equal("none", State(await none.Content.ReadAsStringAsync()));

        var jpeg = StubJpeg();
        host.TurzxPreview.Landscape(jpeg);
        var frame = await Get(client, $"{url}/api/v1/turzx/frame");
        Assert.Equal(HttpStatusCode.OK, frame.StatusCode);
        Assert.Equal("image/jpeg", frame.Content.Headers.ContentType!.MediaType);
        Assert.Equal(jpeg, await frame.Content.ReadAsByteArrayAsync());

        host.TurzxPreview.Off();
        var off = await Get(client, $"{url}/api/v1/turzx/frame");
        Assert.Equal(HttpStatusCode.NotFound, off.StatusCode);
        Assert.Equal("off", State(await off.Content.ReadAsStringAsync()));

        // the agent token, as for every other agent route
        var anonymous = await client.GetAsync($"{url}/api/v1/turzx/frame");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    // ---- the hub's proxy ----

    [Theory]
    [InlineData("Box A")]
    [InlineData("<b>\"x' y é")]
    public async Task TheHubProxiesTheFrameByEscapedNameAndCachesItPerMachine(string name)
    {
        var host = new ScreenHost(turzx: true);
        var jpeg = StubJpeg();
        host.TurzxPreview.Landscape(jpeg);
        var agentUrl = StartAgent(host, out var hits);
        var (web, hub, port) = StartHub(new HubAgent { Name = name, Url = agentUrl, TokenFile = TokenFile(Token) });
        using (web)
        using (hub)
        {
            await hub.PollOnce();
            using var client = new HttpClient();
            var url = $"http://127.0.0.1:{port}/api/fleet/machines/{Uri.EscapeDataString(name)}/turzx/frame";

            for (var i = 0; i < 3; i++)
            {
                using var response = await client.GetAsync(url);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal("image/jpeg", response.Content.Headers.ContentType!.MediaType);
                Assert.Equal(jpeg, await response.Content.ReadAsByteArrayAsync());
            }

            Assert.Equal(1, hits.Count); // three viewers, one agent request

            using var unknown = await client.GetAsync($"http://127.0.0.1:{port}/api/fleet/machines/nobody/turzx/frame");
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }
    }

    [Fact]
    public async Task TheHubAsksAgainOnceItsCacheIsOld()
    {
        var host = new ScreenHost(turzx: true);
        host.TurzxPreview.Landscape(StubJpeg());
        var agentUrl = StartAgent(host, out var hits);
        using var hub = new FleetHub(new HubConfig { Agents = [new HubAgent { Name = "A", Url = agentUrl, TokenFile = TokenFile(Token) }] });
        await hub.PollOnce();

        long now = 10_000;
        Assert.Equal(200, (await hub.TurzxFrameAsync("A", () => now)).Status);
        now += 1_000;
        Assert.Equal(200, (await hub.TurzxFrameAsync("A", () => now)).Status);
        Assert.Equal(1, hits.Count);

        now += FleetHub.TurzxFrameCacheMs;
        host.TurzxPreview.Off();
        var off = await hub.TurzxFrameAsync("A", () => now);
        Assert.Equal(2, hits.Count);
        Assert.Equal(404, off.Status);
        Assert.Equal("off", State(System.Text.Encoding.UTF8.GetString(off.Body)));
    }

    [Fact]
    public async Task AFreshRequestSkipsTheCacheAtMostOnceASecond()
    {
        var host = new ScreenHost(turzx: true);
        host.TurzxPreview.Landscape(StubJpeg());
        var agentUrl = StartAgent(host, out var hits);
        using var hub = new FleetHub(new HubConfig { Agents = [new HubAgent { Name = "A", Url = agentUrl, TokenFile = TokenFile(Token) }] });
        await hub.PollOnce();

        long now = 10_000;
        await hub.TurzxFrameAsync("A", () => now);
        now += 500;
        await hub.TurzxFrameAsync("A", () => now, fresh: true); // within a second: still the shared answer
        Assert.Equal(1, hits.Count);

        now += FleetHub.TurzxFrameFreshMs;
        host.TurzxPreview.Off();
        var off = await hub.TurzxFrameAsync("A", () => now, fresh: true); // the change just made, not the cache
        Assert.Equal(2, hits.Count);
        Assert.Equal("off", State(System.Text.Encoding.UTF8.GetString(off.Body)));
    }

    [Fact]
    public async Task AHangingAgentNeverHoldsUpTheRestOfTheHub()
    {
        // the agent answers its status (so it shows online) but never answers the frame request (#177: frozen)
        var hung = new List<HttpListenerContext>();
        var agentUrl = StartAgent(new ScreenHost(turzx: true), out _, ctx =>
        {
            lock (hung)
            {
                hung.Add(ctx); // held open, never answered
            }
        });
        var (web, hub, port) = StartHub(new HubAgent { Name = "Frozen", Url = agentUrl, TokenFile = TokenFile(Token) });
        using (web)
        using (hub)
        {
            await hub.PollOnce();
            Assert.True(hub.Machine("Frozen")!.Online);
            using var client = new HttpClient();
            var frame = client.GetAsync($"http://127.0.0.1:{port}/api/fleet/machines/Frozen/turzx/frame");
            await Task.Delay(300); // the frame request is now waiting on the agent

            var watch = System.Diagnostics.Stopwatch.StartNew();
            using var machines = await client.GetAsync($"http://127.0.0.1:{port}/api/fleet/machines");
            watch.Stop();
            Assert.Equal(HttpStatusCode.OK, machines.StatusCode);
            Assert.False(frame.IsCompleted);
            Assert.True(watch.ElapsedMilliseconds < 1_000, $"the machine list took {watch.ElapsedMilliseconds} ms");

            using var answer = await frame; // the hub's 3 s agent timeout: a 502, not a hang
            Assert.Equal(HttpStatusCode.BadGateway, answer.StatusCode);
        }
    }

    [Fact]
    public async Task AMachineWithoutAScreenOrOfflineIsNeverAsked()
    {
        var agentUrl = StartAgent(new ScreenHost(turzx: false), out var hits);
        using var hub = new FleetHub(new HubConfig
        {
            Agents =
            [
                new HubAgent { Name = "NoScreen", Url = agentUrl, TokenFile = TokenFile(Token) },
                new HubAgent { Name = "Gone", Url = $"http://localhost:{FreePort()}", TokenFile = TokenFile(Token) },
            ],
        });
        await hub.PollOnce();

        Assert.Equal(404, (await hub.TurzxFrameAsync("NoScreen")).Status);
        var gone = await hub.TurzxFrameAsync("Gone");
        Assert.Equal(404, gone.Status);
        Assert.Equal("offline", State(System.Text.Encoding.UTF8.GetString(gone.Body)));
        Assert.Equal(0, hits.Count);
    }

    // ---- helpers ----

    /// <summary>A small real JPEG, standing in for a rendered dashboard.</summary>
    private static byte[] StubJpeg()
    {
        using var bitmap = new SKBitmap(64, 16);
        bitmap.Erase(new SKColor(20, 120, 220));
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 80);
        return data.ToArray();
    }

    private static string? State(string json) =>
        JsonDocument.Parse(json).RootElement.TryGetProperty("state", out var s) ? s.GetString() : null;

    private static Task<HttpResponseMessage> Get(HttpClient client, string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new("Bearer", Token);
        return client.SendAsync(request);
    }

    private sealed class Counter
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Add() => Interlocked.Increment(ref _count);
    }

    /// <summary>An agent API on a free port; <paramref name="hits"/> counts its frame requests.</summary>
    private string StartAgent(IAgentHost host, out Counter hits, Action<HttpListenerContext>? onFrame = null)
    {
        var counter = hits = new Counter();
        var url = $"http://localhost:{FreePort()}";
        var listener = new HttpListener();
        listener.Prefixes.Add(url + "/");
        listener.Start();
        _listeners.Add(listener);
        var api = new AgentApi(host, Token);
        new Thread(() =>
        {
            while (listener.IsListening)
            {
                try
                {
                    var ctx = listener.GetContext();
                    if (ctx.Request.Url!.AbsolutePath.EndsWith("/turzx/frame", StringComparison.Ordinal))
                    {
                        counter.Add();
                        if (onFrame is not null)
                        {
                            onFrame(ctx);
                            continue;
                        }
                    }

                    if (!api.TryHandle(ctx))
                    {
                        ctx.Response.StatusCode = 404;
                        ctx.Response.Close();
                    }
                }
                catch
                {
                    break;
                }
            }
        }) { IsBackground = true }.Start();
        return url;
    }

    private (HubWebServer Web, FleetHub Hub, int Port) StartHub(HubAgent agent)
    {
        var hub = new FleetHub(new HubConfig { Agents = [agent] }, _ => { });
        var opFile = Path.Combine(_dir, $"op-{Guid.NewGuid():N}");
        File.WriteAllText(opFile, OpToken);
        var port = FreePort();
        var web = new HubWebServer(hub, port, _ => { }, ["127.0.0.1"], operatorToken: HubOperatorToken.LoadOrCreate(opFile));
        web.Start();
        return (web, hub, port);
    }

    private string TokenFile(string token)
    {
        var path = Path.Combine(_dir, $"token-{Guid.NewGuid():N}");
        File.WriteAllText(path, token + "\n");
        return path;
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}
