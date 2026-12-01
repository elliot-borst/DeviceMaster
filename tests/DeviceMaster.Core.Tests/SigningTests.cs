using DeviceMaster.Core.Updating;

namespace DeviceMaster.Core.Tests;

public class SigningTests
{
    [Theory]
    [InlineData("Open Source Developer Elliot Borst", "Certum Code Signing 2021 CA", true)]
    [InlineData("Open Source Developer Elliot Borst", "Certum Code Signing 2027 CA", true)] // renewal, new CA name
    [InlineData("Open Source Developer Elliot Borst ", "Certum Code Signing 2021 CA", false)] // near-miss CN
    [InlineData("open source developer elliot borst", "Certum Code Signing 2021 CA", false)] // case-sensitive
    [InlineData("Open Source Developer Elliot Borst", "Evil CA", false)] // owner's name from another CA
    [InlineData("Someone Else", "Certum Code Signing 2021 CA", false)] // another Certum customer
    [InlineData(null, null, false)]
    public void OwnerCertPin(string? subject, string? issuer, bool expected) =>
        Assert.Equal(expected, Signing.IsOwnerCert(subject, issuer));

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
