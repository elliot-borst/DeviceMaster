using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace DeviceMaster.Core.Updating;

/// <summary>
/// Authenticode check for downloaded installers: only ever run a setup the owner signed (SecurityStack #41).
/// Releases are signed with the owner's Certum open-source certificate (#123). The auto-updater runs the
/// downloaded setup silently, elevated when DeviceMaster runs via its admin task, so a release published with
/// a stolen GitHub token would otherwise reach every user. A file passes only if Windows accepts its signature
/// (valid, chains to a trusted root, revocation checked when reachable) AND the signer is the owner's certificate:
/// full identity (CN, O, L, S, C) pinned, issued by a Certum CA, chaining to Certum's own root. Pinned by identity,
/// not thumbprint, so the Nov 2027 renewal keeps working while the details stay the same; if they change, ship the
/// new values in a release signed with the old certificate first.
/// </summary>
public static class Signing
{
    public const string OwnerCN = "Open Source Developer Elliot Borst";
    public const string OwnerO = "Open Source Developer";
    public const string OwnerL = "Wollongong";
    public const string OwnerS = "New South Wales";
    public const string OwnerC = "AU";
    public const string IssuerPrefix = "Certum ";
    public const string RootPrefix = "Certum Trusted Network CA";

    private const int CryptENoRevocationCheck = unchecked((int)0x80092012);
    private const int CryptERevocationOffline = unchecked((int)0x80092013);

    /// <summary>The signer pin on its own (pure, for tests).</summary>
    public static bool IsOwnerCert(string? cn, string? o, string? l, string? st, string? c, string? issuerCN, string? rootCN) =>
        cn == OwnerCN && o == OwnerO && l == OwnerL && st == OwnerS && c == OwnerC
        && issuerCN is not null && issuerCN.StartsWith(IssuerPrefix, StringComparison.Ordinal)
        && rootCN is not null && rootCN.StartsWith(RootPrefix, StringComparison.Ordinal);

    /// <summary>One attribute of an X.500 name ("CN=a, O=b, L=c"); our values never contain commas or quotes.</summary>
    public static string? Rdn(string? dn, string key)
    {
        if (dn is null) return null;
        foreach (var part in dn.Split(','))
        {
            var t = part.Trim();
            if (t.StartsWith(key + "=", StringComparison.Ordinal)) return t[(key.Length + 1)..];
        }

        return null;
    }

    /// <summary>True only if <paramref name="path"/> is validly signed by the owner; otherwise a reason.
    /// May block on the network (revocation lookups): never call it on the UI thread.</summary>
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

        var rc = VerifyTrust(path, revocation: true);
        if (rc is CryptERevocationOffline or CryptENoRevocationCheck)
        {
            // Certum's revocation server unreachable (proxy, captive portal): signature + signer pin still decide;
            // only "has the certificate been revoked" is skipped - otherwise updates would stall forever
            rc = VerifyTrust(path, revocation: false);
            if (rc == 0) reason = "revocation check skipped (server unreachable)";
        }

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
            string? root = null;
            using (var chain = new X509Chain())
            {
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck; // WinVerifyTrust made the trust decision
                chain.Build(signer);
                if (chain.ChainElements.Count > 0)
                {
                    root = chain.ChainElements[^1].Certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
                }
            }

            var cn = signer.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
            var subject = signer.Subject;
            if (IsOwnerCert(cn, Rdn(subject, "O"), Rdn(subject, "L"), Rdn(subject, "S"), Rdn(subject, "C"),
                    signer.GetNameInfo(X509NameType.SimpleName, forIssuer: true), root))
            {
                return true;
            }

            reason = $"it is signed by \"{cn}\", not DeviceMaster's publisher";
            return false;
        }
        catch (Exception ex)
        {
            reason = $"couldn't read its signer ({ex.Message})";
            return false;
        }
    }

    private static readonly Guid WintrustActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
    private const uint WtdUiNone = 2, WtdRevokeNone = 0, WtdRevokeWholeChain = 1, WtdChoiceFile = 1, WtdRevocationCheckChainExcludeRoot = 0x80;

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

    private static int VerifyTrust(string path, bool revocation)
    {
        var info = new WinTrustFileInfo { FilePath = path };
        var pInfo = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        var marshalled = false;
        try
        {
            Marshal.StructureToPtr(info, pInfo, false);
            marshalled = true;
            var data = new WinTrustData { FileInfo = pInfo };
            if (!revocation)
            {
                data.RevocationChecks = WtdRevokeNone;
                data.ProvFlags = 0;
            }

            return WinVerifyTrust(IntPtr.Zero, WintrustActionGenericVerifyV2, data);
        }
        catch (Exception)
        {
            return -1;
        }
        finally
        {
            if (marshalled) Marshal.DestroyStructure<WinTrustFileInfo>(pInfo);
            Marshal.FreeHGlobal(pInfo);
        }
    }
}
