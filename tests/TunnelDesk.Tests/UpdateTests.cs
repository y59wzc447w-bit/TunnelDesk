using System.Security.Cryptography;
using System.Text;
using TunnelDesk.Core.Security;
using TunnelDesk.Core.UpdateManager;
using Xunit;

namespace TunnelDesk.Tests;

public class UpdateTests
{
    [Theory]
    [InlineData("1.10.0", "1.9.9", 1)][InlineData("1.0.0", "1.0.0-beta", 1)]
    [InlineData("1.0.0-beta.11", "1.0.0-beta.2", 1)][InlineData("1.0.0+build.2", "v1.0.0+build.1", 0)]
    [InlineData("2.0.0-rc.1", "2.0.0", -1)][InlineData("1.0.0-alpha.1", "1.0.0-alpha.beta", -1)]
    public void SemVerOrder(string a, string b, int sign) => Assert.Equal(sign, Math.Sign(new VersionNumber(a).CompareTo(new VersionNumber(b))));
    [Theory][InlineData("1.0")][InlineData("01.0.0")][InlineData("1.0.0-beta.01")][InlineData("whatever")]
    public void RejectInvalidVersion(string version) => Assert.Throws<FormatException>(() => new VersionNumber(version));
    [Fact] public async Task HashAcceptsCorrectAndRejectsTampering()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "release");
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("release")));
            await UpdateManager.VerifySha256Async(path, hash.ToLowerInvariant());
            await File.AppendAllTextAsync(path, "tamper");
            await Assert.ThrowsAsync<InvalidDataException>(() => UpdateManager.VerifySha256Async(path, hash));
            await Assert.ThrowsAsync<InvalidDataException>(() => UpdateManager.VerifySha256Async(path, "oops"));
        }
        finally { File.Delete(path); }
    }
    [Theory][InlineData("http://example.com/a")][InlineData("https://user:password@example.com/a")][InlineData("file:///c:/a")]
    public void RejectInsecureDownloads(string url) => Assert.Throws<InvalidDataException>(() => SafeHttp.RequireHttps(url));
    [Fact] public async Task EmptyPublisherPinsAllowUnsignedPackage() => await UpdateManager.VerifyPublisherAsync("unsigned.exe", []);
    [Fact] public async Task MalformedPublisherPinFailsClosed() => await Assert.ThrowsAsync<InvalidDataException>(() => UpdateManager.VerifyPublisherAsync("unsigned.exe", ["invalid"]));
}
