using DeviceMaster.Core.Updating;

namespace DeviceMaster.Core.Tests;

public class SigningTests
{
    private const string Cn = "Open Source Developer Elliot Borst", O = "Open Source Developer", L = "Wollongong",
        St = "New South Wales", C = "AU", Iss = "Certum Code Signing 2021 CA", Root = "Certum Trusted Network CA 2";

    [Fact]
    public void OwnerCertFromCertumIsAccepted() => Assert.True(Signing.IsOwnerCert(Cn, O, L, St, C, Iss, Root));

    [Fact]
    public void RenewedCertumCaAndRootStillAccepted() =>
        Assert.True(Signing.IsOwnerCert(Cn, O, L, St, C, "Certum Code Signing 2027 CA", "Certum Trusted Network CA 3"));

    [Theory]
    [InlineData(Cn + " ", O, L, St, C, Iss, Root)] // near-miss CN
    [InlineData("open source developer elliot borst", O, L, St, C, Iss, Root)] // case-sensitive
    [InlineData(Cn, O, "Sydney", St, C, Iss, Root)] // a namesake elsewhere
    [InlineData(Cn, "Some Company", L, St, C, Iss, Root)] // other organisation
    [InlineData(Cn, O, L, St, C, "Evil CA", Root)] // owner identity from another CA
    [InlineData(Cn, O, L, St, C, Iss, "Evil Root")] // chain to a non-Certum root
    [InlineData("Someone Else", O, L, St, C, Iss, Root)]
    [InlineData(null, null, null, null, null, null, null)]
    public void EverythingElseIsRejected(string? cn, string? o, string? l, string? st, string? c, string? iss, string? root) =>
        Assert.False(Signing.IsOwnerCert(cn, o, l, st, c, iss, root));

    [Fact]
    public void RdnReadsAttributes()
    {
        const string dn = "CN=Open Source Developer Elliot Borst, O=Open Source Developer, L=Wollongong, S=New South Wales, C=AU";
        Assert.Equal("Wollongong", Signing.Rdn(dn, "L"));
        Assert.Equal("AU", Signing.Rdn(dn, "C"));
        Assert.Null(Signing.Rdn("CN=x, O=y", "L"));
    }

    [Fact]
    public void UnsignedFileIsRejectedWithAReason()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dm-test-{Guid.NewGuid():N}.exe");
        File.WriteAllBytes(path, [0x4D, 0x5A, 0, 0]);
        try
        {
            Assert.False(Signing.VerifyOwnerSigned(path, out var reason));
            Assert.NotEmpty(reason);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MissingFileIsRejected()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dm-test-{Guid.NewGuid():N}.exe");
        Assert.False(Signing.VerifyOwnerSigned(path, out var reason));
        Assert.Equal("the file is missing", reason);
    }
}
