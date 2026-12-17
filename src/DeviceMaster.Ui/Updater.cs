using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using DeviceMaster.Core.Updating;

namespace DeviceMaster.Ui;

public sealed record UpdateInfo(int[] Version, string Tag, string? SetupUrl, string PageUrl);

/// <summary>
/// GitHub-releases auto-update: query releases/latest, compare whole-number versions,
/// download the -Setup.exe asset to temp and hand off to the installer.
/// </summary>
public static class Updater
{
    private const string Owner = "elliot-borst";
    private const string Repo = "DeviceMaster";
    private const string ApiUrl = $"https://api.github.com/repos/{Owner}/{Repo}/releases/latest";
    public const string ReleasesPage = $"https://github.com/{Owner}/{Repo}/releases/latest";

    private static readonly HttpClient Http = CreateClient(TimeSpan.FromSeconds(8));
    private static readonly HttpClient DownloadHttp = CreateClient(TimeSpan.FromMinutes(10));

    public static string LastError { get; private set; } = "";

    public static async Task<UpdateInfo?> CheckLatestAsync()
    {
        LastError = "";
        try
        {
            using var response = await Http.GetAsync(ApiUrl);
            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                LastError = "Rate-limited — try again later";
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                LastError = "Check failed";
                return null;
            }

            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = json.RootElement;
            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            if (tag.Length == 0)
            {
                LastError = "Check failed";
                return null;
            }

            var page = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? ReleasesPage : ReleasesPage;

            string? setupUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    if (url is not null
                        && url.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        && url.Contains("setup", StringComparison.OrdinalIgnoreCase))
                    {
                        setupUrl = url;
                        break;
                    }
                }
            }

            return new UpdateInfo(WholeVersion.Parse(tag), tag, setupUrl, page);
        }
        catch (TaskCanceledException)
        {
            LastError = "No connection";
            return null;
        }
        catch (HttpRequestException)
        {
            LastError = "No connection";
            return null;
        }
        catch
        {
            LastError = "Check failed";
            return null;
        }
    }

    /// <summary>Why the last <see cref="DownloadInstallerAsync"/> returned null after a successful download
    /// (the file wasn't signed by the owner); empty for network failures.</summary>
    public static string LastDownloadError { get; private set; } = "";

    /// <summary>The last failure was about the file itself (wrong signer, tampered...): don't retry this release.</summary>
    public static bool LastDownloadDefinite { get; private set; }

    /// <summary>A note from the last successful signature check (empty when nothing was skipped).</summary>
    public static string LastVerifyNote { get; private set; } = "";

    /// <summary>A release whose setup failed the signature check this session: not auto-downloaded again.</summary>
    public static string? BlockedTag { get; set; }

    /// <summary>Where installers are downloaded. Elevated, the setup runs as admin, so it goes to an admin-only
    /// folder that no user-level process can swap it in; otherwise %TEMP%.</summary>
    public static string UpdateDir => ElevationBroker.IsElevated
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DeviceMaster", "updates")
        : Path.GetTempPath();

    /// <summary>
    /// The script that runs the installer after this app has exited (#140). Setup started while
    /// the app was still shutting down hit "could not be shut down" and aborted silently, leaving
    /// the PC with no fan control. The waiter waits for <paramref name="pid"/> to exit (up to a
    /// minute), runs setup and waits for it, then makes sure DeviceMaster is running again: the
    /// startup task, or the exe if the task is missing. Pure, for tests.
    /// </summary>
    public static string InstallWaiterScript(int pid, string installerPath, string appExe)
    {
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        return string.Join("; ",
            $"$p = Get-Process -Id {pid} -ErrorAction SilentlyContinue",
            "if ($p) { if (-not $p.WaitForExit(60000)) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue; Start-Sleep -Seconds 2 } }",
            "Start-Sleep -Seconds 1",
            $"Start-Process -FilePath {Q(installerPath)} -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /FORCECLOSEAPPLICATIONS' -Wait",
            "Start-Sleep -Seconds 8",
            "if (-not (Get-Process -Name DeviceMaster -ErrorAction SilentlyContinue)) { "
                + "try { Start-ScheduledTask -TaskName 'DeviceMaster Startup' -ErrorAction Stop } "
                + $"catch {{ Start-Process -FilePath {Q(appExe)} -ArgumentList '--minimized' }} }}");
    }

    /// <summary>The full check of a downloaded setup: signed by the owner (<see cref="Signing"/>) AND its signed
    /// version info says it is DeviceMaster release <paramref name="tag"/>, newer than <paramref name="running"/>
    /// (<see cref="InstallerVersion"/>, #161). May block on the network: never call it on the UI thread.</summary>
    public static bool VerifyInstaller(string path, int[] tag, int[] running, out string reason, out bool definite)
    {
        if (!Signing.VerifyOwnerSigned(path, out reason, out definite)) return false;
        var note = reason; // e.g. "revocation check skipped"
        string? product, version;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            product = info.ProductName;
            version = $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}";
        }
        catch (Exception ex)
        {
            reason = $"couldn't read its version info ({ex.Message})";
            definite = false;
            return false;
        }

        if (!InstallerVersion.Check(product, version, tag, running, out reason))
        {
            definite = true;
            return false;
        }

        reason = note;
        return true;
    }

    /// <summary>Downloads the setup exe of <paramref name="update"/> and checks it (<see cref="VerifyInstaller"/>);
    /// returns its path, or null on failure.</summary>
    public static async Task<string?> DownloadInstallerAsync(UpdateInfo update, int[] running)
    {
        if (update.SetupUrl is not { } url) return null;
        LastDownloadError = "";
        LastDownloadDefinite = false;
        LastVerifyNote = "";
        string? path = null;
        try
        {
            var dir = UpdateDir;
            Directory.CreateDirectory(dir);
            // older builds left one setup per update in %TEMP% too (#140)
            foreach (var folder in new[] { dir, Path.GetTempPath() })
            {
                foreach (var old in Directory.GetFiles(folder, "DeviceMaster-Setup-*.exe"))
                {
                    try { File.Delete(old); } catch { /* still running or locked: next time */ }
                }
            }

            path = Path.Combine(dir, $"DeviceMaster-Setup-{Guid.NewGuid().ToString("N")[..8]}.exe");
            using var response = await DownloadHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            await using (var file = File.Create(path))
            {
                await response.Content.CopyToAsync(file);
            }
        }
        catch
        {
            TryDelete(path);
            return null;
        }

        // WinVerifyTrust can block on the network (revocation lookups): keep it off the UI thread
        var (ok, reason, definite) = await Task.Run(() => (VerifyInstaller(path, update.Version, running, out var why, out var def), why, def));
        if (ok)
        {
            LastVerifyNote = reason; // e.g. "revocation check skipped" - logged by the caller
            return path;
        }

        LastDownloadError = reason;
        LastDownloadDefinite = definite;
        TryDelete(path);
        return null;
    }

    private static void TryDelete(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); } catch { /* best effort */ }
    }

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DeviceMaster-Updater");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }
}
