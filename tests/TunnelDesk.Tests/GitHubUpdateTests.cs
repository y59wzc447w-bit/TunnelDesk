using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TunnelDesk.Core;
using TunnelDesk.Core.UpdateManager;
using Xunit;

namespace TunnelDesk.Tests;

public class GitHubUpdateTests
{
    private const string Repo = "owner/TunnelDesk";
    private const string Name = "TunnelDesk-win-x64.zip";
    private static string Hash => new('a', 64);
    private static string Json(string tag = "v1.2.3", string package = Name, string checksum = "SHA256SUMS.txt", bool draft = false, bool prerelease = false, string? assetUrl = null) => JsonSerializer.Serialize(new
    {
        tag_name = tag, draft, prerelease, body = "Release notes",
        assets = new[] { new { name = package, browser_download_url = assetUrl ?? $"https://github.com/{Repo}/releases/download/{tag}/{package}" }, new { name = checksum, browser_download_url = $"https://github.com/{Repo}/releases/download/{tag}/{checksum}" } }
    });
    [Fact] public void ParseNormalizesTagAndFindsAssets()
    {
        var update = GitHubRelease.Parse(Json(), Repo);
        Assert.Equal("1.2.3", update.Version); Assert.Equal(Name, update.Package.Name);
        Assert.Equal("SHA256SUMS.txt", update.Checksums.Name); Assert.Equal("Release notes", update.Changelog);
        Assert.Equal("https://api.github.com/repos/owner/TunnelDesk/releases/latest", GitHubRelease.LatestApiUrl(Repo));
    }
    [Fact] public void AcceptExeFallbackAndPerAssetChecksum()
    {
        var update = GitHubRelease.Parse(Json(package: "TunnelDesk-1.2.3-win-x64-setup.exe", checksum: "TunnelDesk-1.2.3-win-x64-setup.exe.sha256"), Repo);
        Assert.EndsWith(".exe", update.Package.Name); Assert.EndsWith(".sha256", update.Checksums.Name);
    }
    [Theory][InlineData(true, false)][InlineData(false, true)]
    public void RejectDraftAndPrerelease(bool draft, bool prerelease) => Assert.Throws<InvalidDataException>(() => GitHubRelease.Parse(Json(draft: draft, prerelease: prerelease), Repo));
    [Theory][InlineData("http://github.com/owner/TunnelDesk/releases/download/v1.2.3/TunnelDesk-win-x64.zip")]
    [InlineData("https://evil.example/update.zip")][InlineData("https://github.com/other/TunnelDesk/releases/download/v1.2.3/TunnelDesk-win-x64.zip")]
    public void RejectWrongAssetOrigin(string url) => Assert.Throws<InvalidDataException>(() => GitHubRelease.Parse(Json(assetUrl: url), Repo));
    [Fact] public void MissingChecksumsFailClosed() => Assert.Throws<InvalidDataException>(() => GitHubRelease.Parse(Json(checksum: "wrong.txt"), Repo));
    [Theory][InlineData("https://github.com/owner/repo")][InlineData("owner/repo/extra")][InlineData("../repo")][InlineData("owner/")]
    public void RejectInvalidRepository(string repository) => Assert.Throws<InvalidDataException>(() => GitHubRelease.LatestApiUrl(repository));
    [Fact] public void ParseChecksumSelectsExactFile()
    {
        var sums = $"{new string('b', 64)}  other.zip\r\n{Hash.ToUpperInvariant()} *{Name}\r\n";
        Assert.Equal(Hash, GitHubRelease.ParseChecksum(sums, Name, false));
        Assert.Equal(Hash, GitHubRelease.ParseChecksum(Hash + "\n", Name, true));
    }
    [Fact] public void RejectMissingAmbiguousAndMalformedChecksum()
    {
        Assert.Throws<InvalidDataException>(() => GitHubRelease.ParseChecksum($"{Hash}  wrong.zip", Name, false));
        Assert.Throws<InvalidDataException>(() => GitHubRelease.ParseChecksum($"{Hash}  {Name}\n{Hash}  {Name}", Name, false));
        Assert.Throws<InvalidDataException>(() => GitHubRelease.ParseChecksum($"bad  {Name}", Name, false));
        Assert.Throws<InvalidDataException>(() => GitHubRelease.ParseChecksum(Hash, Name, false));
    }
    [Fact] public async Task StagesUnsignedDownloadOnlyAfterHashVerification()
    {
        var data = Path.Combine(Path.GetTempPath(), "TunnelDesk-update-test-" + Guid.NewGuid());
        var payload = Encoding.UTF8.GetBytes("unsigned test payload");
        var expected = Convert.ToHexString(SHA256.HashData(payload));
        var requests = new List<string>();
        Task<string> Read(string url, int limit, CancellationToken ct)
        {
            requests.Add(url);
            return Task.FromResult(url.EndsWith("/latest") ? Json() : $"{expected}  {Name}\n");
        }
        try
        {
            var manager = new UpdateManager(new ReleaseSettings { GitHubRepository = Repo }, data, Read,
                async (_, stream, _, ct) => await stream.WriteAsync(payload, ct));
            Assert.True(await manager.CheckAndStageAsync("1.0.0"));
            Assert.Equal("1.2.3", manager.Available!.Version);
            Assert.Equal(payload, await File.ReadAllBytesAsync(manager.StagedPath!));
            Assert.Contains(GitHubRelease.LatestApiUrl(Repo), requests);
            var bad = new UpdateManager(new ReleaseSettings { GitHubRepository = Repo }, data, Read,
                async (_, stream, _, ct) => await stream.WriteAsync(Encoding.UTF8.GetBytes("tampered"), ct));
            await Assert.ThrowsAsync<InvalidDataException>(() => bad.CheckAndStageAsync("1.0.0"));
            Assert.Null(bad.Available); Assert.Null(bad.StagedPath);
            Assert.Equal(payload, await File.ReadAllBytesAsync(manager.StagedPath!));
            Assert.Empty(Directory.GetFiles(data, "*.part", SearchOption.AllDirectories));
        }
        finally { if (Directory.Exists(data)) Directory.Delete(data, true); }
    }
    [Theory][InlineData("1.2.3")][InlineData("2.0.0")]
    public async Task DoesNotDownloadSameOrOlderVersion(string current)
    {
        var count = 0;
        var manager = new UpdateManager(new ReleaseSettings { GitHubRepository = Repo }, "unused", (_, _, _) => { count++; return Task.FromResult(Json()); },
            (_, _, _, _) => throw new Exception("Download must not be called"));
        Assert.False(await manager.CheckAndStageAsync(current)); Assert.Equal(1, count);
    }
    [Theory][InlineData("../escape.txt")][InlineData("core/../../escape.txt")][InlineData("C:/escape.txt")][InlineData("file:stream")]
    public void RejectZipTraversal(string path)
    {
        var dir = Path.Combine(Path.GetTempPath(), "TunnelDesk-zip-test-" + Guid.NewGuid()); Directory.CreateDirectory(dir);
        try
        {
            var archive = Path.Combine(dir, "bad.zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create)) { using var writer = new StreamWriter(zip.CreateEntry(path).Open()); writer.Write("bad"); }
            Assert.Throws<InvalidDataException>(() => ZipPackage.Extract(archive, Path.Combine(dir, "staged")));
            Assert.False(File.Exists(Path.Combine(dir, "escape.txt")));
        }
        finally { Directory.Delete(dir, true); }
    }
}
