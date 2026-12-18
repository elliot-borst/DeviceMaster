using System.Runtime.Versioning;
using Microsoft.Win32;

namespace DeviceMaster.Control;

/// <summary>
/// Windows Update state for the fleet's OS-update report (#129), through the Windows Update Agent COM API.
/// Read-only: it searches the results of Windows' own last scan (Online = false, so no new scan and no
/// download), and never installs anything. Slow-ish (a few seconds): call it off the control loop's thread.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsUpdateProbe
{
    public static OsUpdateStatus Check()
    {
        var now = DateTimeOffset.UtcNow;
        try
        {
            dynamic session = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session", throwOnError: true)!)!;
            dynamic searcher = session.CreateUpdateSearcher();
            searcher.Online = false;
            dynamic result = searcher.Search("IsInstalled=0 and IsHidden=0 and Type='Software'");
            int pending = result.Updates.Count;
            var security = 0;
            for (var i = 0; i < pending; i++)
            {
                // security updates carry an MSRC severity (Critical, Important, …)
                string? severity = result.Updates.Item(i).MsrcSeverity;
                if (!string.IsNullOrEmpty(severity))
                {
                    security++;
                }
            }

            // the API's flag can come back empty: fall back to the key Windows Update sets while a restart is due
            var reboot = false;
            try
            {
                dynamic systemInfo = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.SystemInfo", throwOnError: true)!)!;
                object flag = systemInfo.RebootRequired;
                reboot = flag is true;
            }
            catch
            {
                // read the registry below
            }

            using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"))
            {
                reboot |= key is not null;
            }

            DateTimeOffset? lastInstalled = null;
            try
            {
                dynamic autoUpdate = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.AutoUpdate", throwOnError: true)!)!;
                object last = autoUpdate.Results.LastInstallationSuccessDate;
                if (last is DateTime d && d.Year > 2000)
                {
                    lastInstalled = new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc));
                }
            }
            catch
            {
                // no install history yet: leave it unknown
            }

            return new OsUpdateStatus
            {
                Os = ProductName(),
                Version = Build(),
                Pending = pending,
                Security = security,
                RebootRequired = reboot,
                LastUpdated = lastInstalled,
                CheckedAt = now,
            };
        }
        catch (Exception ex)
        {
            return new OsUpdateStatus { Os = ProductName(), Version = Build(), CheckedAt = now, Error = ex.Message };
        }
    }

    private static string? ProductName()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var name = key?.GetValue("ProductName") as string;
        // Windows 11 still reports "Windows 10" in ProductName; the build number tells them apart
        return name is not null && Environment.OSVersion.Version.Build >= 22000 ? name.Replace("Windows 10", "Windows 11") : name;
    }

    private static string? Build()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        return key?.GetValue("DisplayVersion") is string display ? $"{display} ({Environment.OSVersion.Version.Build}.{key.GetValue("UBR")})" : null;
    }
}

/// <summary>
/// Installs the Windows updates that are waiting (#193), through the Windows Update Agent API: a fresh search,
/// download, install. Needs the app to run elevated. Never restarts Windows: a restart stays pending for the
/// owner. Slow (minutes): call it off the control loop's thread. Returns ("done" or "failed", one-line message).
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsUpdateInstaller
{
    public static (string State, string Message) Install()
    {
        try
        {
            dynamic session = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session", throwOnError: true)!)!;
            session.ClientApplicationID = "DeviceMaster";
            dynamic searcher = session.CreateUpdateSearcher();
            dynamic found = searcher.Search("IsInstalled=0 and IsHidden=0 and Type='Software'");
            dynamic toInstall = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.UpdateColl", throwOnError: true)!)!;
            int count = found.Updates.Count;
            for (var i = 0; i < count; i++)
            {
                dynamic update = found.Updates.Item(i);
                if (!(bool)update.EulaAccepted)
                {
                    update.AcceptEula(); // as Windows Update's own automatic install does for these
                }

                toInstall.Add(update);
            }

            if ((int)toInstall.Count == 0)
            {
                return ("done", "no updates waiting");
            }

            dynamic downloader = session.CreateUpdateDownloader();
            downloader.Updates = toInstall;
            downloader.Download();

            dynamic installer = session.CreateUpdateInstaller();
            installer.Updates = toInstall;
            dynamic result = installer.Install();
            int code = result.ResultCode; // 2 succeeded, 3 succeeded with errors, 4 failed, 5 aborted
            bool reboot = result.RebootRequired;
            var message = $"{toInstall.Count} update{((int)toInstall.Count == 1 ? "" : "s")}" + (reboot ? ", restart needed" : "");
            return code switch
            {
                2 => ("done", message),
                3 => ("done", message + " (some failed)"),
                _ => ("failed", $"Windows Update result code {code}"),
            };
        }
        catch (Exception ex)
        {
            return ("failed", ex is UnauthorizedAccessException || ex.HResult == unchecked((int)0x80070005)
                ? "DeviceMaster isn't running elevated, so it can't install Windows updates"
                : ex.Message);
        }
    }
}
