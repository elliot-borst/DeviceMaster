namespace DeviceMaster.Core.Updating;

/// <summary>
/// Binds a downloaded setup to the release it was offered as (#161). <see cref="Signing"/> proves WHO built the
/// file, not WHICH build it is: without this, anyone able to publish a release (e.g. a stolen GitHub token) could
/// re-publish an older owner-signed setup under a new tag and silently downgrade every client. The release number
/// and product name are embedded in the setup's version info (installer.iss), which is covered by its Authenticode
/// signature, so they can't be changed without breaking it.
/// </summary>
public static class InstallerVersion
{
    public const string ProductName = "DeviceMaster";

    /// <summary>Hard floor: no setup older than release 156 embeds its version (#161), so every older owner-signed
    /// setup is refused, whatever the release metadata says.</summary>
    public const int MinimumRelease = 156;

    /// <summary>Pure check of a signed setup's embedded <paramref name="product"/> and <paramref name="fileVersion"/>
    /// ("157.0.0.0") against the release <paramref name="tag"/> it came from and the <paramref name="running"/>
    /// version. A failure is always about the file itself (definite: don't retry this release).</summary>
    public static bool Check(string? product, string? fileVersion, int[] tag, int[] running, out string reason)
    {
        reason = "";
        // Inno Setup pads the version-info strings with trailing spaces (and the resource can carry NULs);
        // the value sits inside the signed resource, so trimming them loses nothing (#191)
        if (product?.Trim().TrimEnd('\0').Trim() != ProductName)
        {
            reason = $"its version info names \"{product}\", not {ProductName}";
            return false;
        }

        var embedded = WholeVersion.Parse(fileVersion);
        if (embedded.Length == 0 || embedded[0] < MinimumRelease)
        {
            reason = $"it carries no release number (or one older than {MinimumRelease}): \"{fileVersion}\"";
            return false;
        }

        if (tag.Length == 0 || WholeVersion.Compare(embedded, tag) != 0)
        {
            reason = $"it is release {embedded[0]}, but was published as {string.Join('.', tag)}";
            return false;
        }

        if (WholeVersion.Compare(embedded, running) <= 0)
        {
            reason = $"it is release {embedded[0]}, not newer than the running {string.Join('.', running)}";
            return false;
        }

        return true;
    }
}
