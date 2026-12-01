using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace DeviceMaster.Core.Updating;

/// <summary>
/// Authenticode check for downloaded installers: only ever run a setup the owner signed (SecurityStack #41).
/// Releases are signed with the owner's Certum open-source certificate (#123). The auto-updater runs the
/// downloaded setup silently, elevated when DeviceMaster runs via its admin task, so a release published with
/// a stolen GitHub token would otherwise reach every user. A file passes only if Windows accepts its signature
/// (valid, chains to a trusted root, whole-chain revocation check) AND the signer is the owner's certificate:
/// exact CN, issued by a Certum CA. Pinned by name, not thumbprint, so the Nov 2027 renewal keeps working.
/// </summary>
public static class Signing
{
    public const string OwnerCN = "Open Source Developer Elliot Borst";
    public const string IssuerPrefix = "Certum ";

    /// <summary>The signer pin on its own (pure, for tests).</summary>
    public static bool IsOwnerCert(string? subjectCN, string? issuerCN) =>
        string.Equals(subjectCN, OwnerCN, StringComparison.Ordinal)
        && issuerCN is not null
        && issuerCN.StartsWith(IssuerPrefix, StringComparison.Ordinal);

    /// <summary>True only if <paramref name="path"/> is validly signed by the owner; otherwise a reason.</summary>
    public static bool VerifyOwnerSigned(string path, out string reason)
    {
        reason = "";
        if (!File.Exists(path))
        {
            reason = "the file is missing";
            return false;
        }

        if (!OperatingSystem.IsWindows())
        {
            reason = "signature checks need Windows";
            return false;
        }

        var rc = VerifyTrust(path);
        if (rc != 0)
        {
            reason = $"Windows rejected its signature (0x{rc:X8})";
            return false;
        }

        try
        {
#pragma warning disable SYSLIB0057 // reading the Authenticode signer of a PE file has no non-obsolete equivalent
            using var signer = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            var subject = signer.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
            var issuer = signer.GetNameInfo(X509NameType.SimpleName, forIssuer: true);
            if (IsOwnerCert(subject, issuer))
            {
                return true;
            }

            reason = $"it is signed by \"{subject}\", not DeviceMaster's publisher";
            return false;
        }
        catch (Exception ex)
        {
            reason = $"couldn't read its signer ({ex.Message})";
            return false;
        }
    }

    private static readonly Guid WintrustActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
    private const uint WtdUiNone = 2, WtdRevokeWholeChain = 1, WtdChoiceFile = 1, WtdRevocationCheckChainExcludeRoot = 0x80;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private sealed class WinTrustFileInfo
    {
        public uint CbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>();
        public string? FilePath;
        public IntPtr File = IntPtr.Zero;
        public IntPtr KnownSubject = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private sealed class WinTrustData
    {
        public uint CbStruct = (uint)Marshal.SizeOf<WinTrustData>();
        public IntPtr PolicyCallbackData = IntPtr.Zero;
        public IntPtr SipClientData = IntPtr.Zero;
        public uint UiChoice = WtdUiNone;
        public uint RevocationChecks = WtdRevokeWholeChain;
        public uint UnionChoice = WtdChoiceFile;
        public IntPtr FileInfo;
        public uint StateAction;
        public IntPtr StateData = IntPtr.Zero;
        public string? UrlReference;
        public uint ProvFlags = WtdRevocationCheckChainExcludeRoot;
        public uint UiContext;
        public IntPtr SignatureSettings = IntPtr.Zero;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid actionId, WinTrustData data);

    private static int VerifyTrust(string path)
    {
        var info = new WinTrustFileInfo { FilePath = path };
        var pInfo = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(info, pInfo, false);
            return WinVerifyTrust(IntPtr.Zero, WintrustActionGenericVerifyV2, new WinTrustData { FileInfo = pInfo });
        }
        catch (Exception)
        {
            return -1;
        }
        finally
        {
            Marshal.DestroyStructure<WinTrustFileInfo>(pInfo);
            Marshal.FreeHGlobal(pInfo);
        }
    }
}
