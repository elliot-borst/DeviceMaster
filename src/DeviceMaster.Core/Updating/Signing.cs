using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace DeviceMaster.Core.Updating;

/// <summary>
/// Authenticode check for downloaded installers: only ever run a setup the owner signed (#133, SecurityStack #41).
/// Releases are signed with the owner's Certum open-source certificate (#123). The auto-updater runs the
/// downloaded setup silently, elevated when DeviceMaster runs via its admin task, so a release published with
/// a stolen GitHub token would otherwise reach every user. A file passes only if Windows accepts its signature
/// (valid, chains to a trusted root, revocation checked when reachable) AND the signer is the owner's certificate:
/// full identity (CN, O, L, S, C, each exactly once) pinned, issued by a Certum CA. Pinned by identity, not
/// thumbprint, so the Nov 2027 renewal keeps working while the details stay the same; if they change, ship the new
/// values in a release signed with the old certificate first.
/// Accepted risk: if Certum's revocation server is unreachable the file is re-checked WITHOUT revocation (otherwise
/// any proxy would stall updates forever); that only matters if the owner's cloud-held key were stolen AND revoked
/// AND the attacker controlled the network. The skipped check is reported in <c>reason</c> on success too.
/// </summary>
public static class Signing
{
    public const string OwnerCN = "Open Source Developer Elliot Borst";
    public const string OwnerO = "Open Source Developer";
    public const string OwnerL = "Wollongong";
    public const string OwnerS = "New South Wales";
    public const string OwnerC = "AU";
    public const string IssuerPrefix = "Certum ";

    private const int CryptENoRevocationCheck = unchecked((int)0x80092012);
    private const int CryptERevocationOffline = unchecked((int)0x80092013);
    private const int CertERevocationFailure = unchecked((int)0x800B010E);

    /// <summary>WinVerifyTrust results that are a property of the file, not the network: retrying won't help.</summary>
    private static readonly int[] DefiniteFailures =
    [
        unchecked((int)0x800B0100), // TRUST_E_NOSIGNATURE
        unchecked((int)0x80096010), // TRUST_E_BAD_DIGEST (modified after signing)
        unchecked((int)0x800B010C), // CERT_E_REVOKED
        unchecked((int)0x800B0111), // TRUST_E_EXPLICIT_DISTRUST
    ];

    /// <summary>The signer pin on its own (pure, for tests).</summary>
    public static bool IsOwnerCert(string? cn, string? o, string? l, string? st, string? c, string? issuerCN) =>
        cn == OwnerCN && o == OwnerO && l == OwnerL && st == OwnerS && c == OwnerC
        && issuerCN is not null && issuerCN.StartsWith(IssuerPrefix, StringComparison.Ordinal);

    /// <summary>The value of an attribute (by OID) that appears exactly once in the name; null if missing or
    /// repeated, so a second L= or O= can't smuggle in a different value.</summary>
    public static string? UniqueRdn(X500DistinguishedName name, string oid)
    {
        string? found = null;
        var count = 0;
        foreach (var rdn in name.EnumerateRelativeDistinguishedNames())
        {
            if (rdn.HasMultipleElements) return null; // multi-valued RDNs aren't used by Certum; refuse ambiguity
            if (rdn.GetSingleElementType().Value == oid)
            {
                found = rdn.GetSingleElementValue();
                count++;
            }
        }

        return count == 1 ? found : null;
    }

    /// <summary>True only if <paramref name="path"/> is validly signed by the owner. On failure, <paramref name="definite"/>
    /// says the file itself is bad (wrong signer, tampered, unsigned, revoked: don't retry this release) rather than a
    /// network or chain problem worth retrying. May block on the network: never call it on the UI thread.</summary>
    public static bool VerifyOwnerSigned(string path, out string reason, out bool definite)
    {
        reason = "";
        definite = false;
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
        if (rc is CryptERevocationOffline or CryptENoRevocationCheck or CertERevocationFailure)
        {
            rc = VerifyTrust(path, revocation: false); // see "Accepted risk" above
            if (rc == 0) reason = "revocation check skipped (server unreachable)";
        }

        if (rc != 0)
        {
            reason = $"Windows rejected its signature (0x{rc:X8})";
            definite = Array.IndexOf(DefiniteFailures, rc) >= 0;
            return false;
        }

        try
        {
#pragma warning disable SYSLIB0057 // reading the Authenticode signer of a PE file has no non-obsolete equivalent
            using var signer = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            var n = signer.SubjectName;
            if (IsOwnerCert(UniqueRdn(n, "2.5.4.3"), UniqueRdn(n, "2.5.4.10"), UniqueRdn(n, "2.5.4.7"),
                    UniqueRdn(n, "2.5.4.8"), UniqueRdn(n, "2.5.4.6"), signer.GetNameInfo(X509NameType.SimpleName, forIssuer: true)))
            {
                return true;
            }

            reason = $"it is signed by \"{signer.GetNameInfo(X509NameType.SimpleName, forIssuer: false)}\", not DeviceMaster's publisher";
            definite = true;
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
