using System.Security.Cryptography.X509Certificates;
using DeviceMaster.Core.Updating;

namespace DeviceMaster.Core.Tests;

public class SigningTests
{
    private const string Cn = "Open Source Developer Elliot Borst", O = "Open Source Developer", L = "Wollongong",
        St = "New South Wales", C = "AU", Iss = "Certum Code Signing 2021 CA";

    [Fact]
    public void OwnerCertFromCertumIsAccepted() => Assert.True(Signing.IsOwnerCert(Cn, O, L, St, C, Iss));

    [Fact]
    public void RenewedCertumCaStillAccepted() =>
        Assert.True(Signing.IsOwnerCert(Cn, O, L, St, C, "Certum Code Signing 2027 CA"));

    [Theory]
    [InlineData(Cn + " ", O, L, St, C, Iss)] // near-miss CN
    [InlineData("open source developer elliot borst", O, L, St, C, Iss)] // case-sensitive
    [InlineData(Cn, O, "Sydney", St, C, Iss)] // a namesake elsewhere
    [InlineData(Cn, "Some Company", L, St, C, Iss)] // other organisation
    [InlineData(Cn, O, L, St, C, "Evil CA")] // owner identity from another CA
    [InlineData("Someone Else", O, L, St, C, Iss)]
    [InlineData(null, null, null, null, null, null)]
    public void EverythingElseIsRejected(string? cn, string? o, string? l, string? st, string? c, string? iss) =>
        Assert.False(Signing.IsOwnerCert(cn, o, l, st, c, iss));

    [Fact]
    public void UniqueRdnReadsEachPinnedAttributeOnce()
    {
        var n = new X500DistinguishedName("CN=Open Source Developer Elliot Borst, O=Open Source Developer, L=Wollongong, S=New South Wales, C=AU");
        Assert.Equal("Wollongong", Signing.UniqueRdn(n, "2.5.4.7"));
        Assert.Equal("AU", Signing.UniqueRdn(n, "2.5.4.6"));
        Assert.Null(Signing.UniqueRdn(new X500DistinguishedName("CN=x, O=y"), "2.5.4.7")); // missing
    }

    [Fact]
    public void RepeatedAttributeIsRejected() =>
        Assert.Null(Signing.UniqueRdn(new X500DistinguishedName("CN=x, L=Wollongong, L=Sydney"), "2.5.4.7"));

    [Fact]
    public void CommaInsideAValueIsKept() =>
        Assert.Equal("Acme, Inc", Signing.UniqueRdn(new X500DistinguishedName("CN=x, O=\"Acme, Inc\""), "2.5.4.10"));

    [Fact]
    public void UnsignedFileIsRejectedWithAReason()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dm-test-{Guid.NewGuid():N}.exe");
        File.WriteAllBytes(path, [0x4D, 0x5A, 0, 0]);
        try
        {
            Assert.False(Signing.VerifyOwnerSigned(path, out var reason, out _));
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
        Assert.False(Signing.VerifyOwnerSigned(path, out var reason, out var definite));
        Assert.Equal("the file is missing", reason);
        Assert.False(definite); // retryable
    }
}
