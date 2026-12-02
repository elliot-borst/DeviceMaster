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
