using System.Text.Json;
using System.Text.RegularExpressions;
using TunnelDesk.Core.Security;

namespace TunnelDesk.Core.UpdateManager;

public sealed record ReleaseAsset(string Name, string Url);
public sealed record GitHubUpdate(string Version, string Changelog, ReleaseAsset Package, ReleaseAsset Checksums);

public static partial class GitHubRelease
{
    public static string LatestApiUrl(string repository)
    {
        if (!RepositoryPattern().IsMatch(repository)) throw new InvalidDataException("Укажите GitHub-репозиторий в формате owner/repo.");
        return $"https://api.github.com/repos/{repository}/releases/latest";
    }
    public static GitHubUpdate Parse(string json, string repository)
    {
        LatestApiUrl(repository);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())
            throw new InvalidDataException("Обновления устанавливаются только из стабильных релизов.");
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        var version = tag.StartsWith('v') ? tag[1..] : tag;
        _ = new VersionNumber(version);
        if (version.Contains('-')) throw new InvalidDataException("Prerelease-тег в стабильном канале.");
        var assets = root.GetProperty("assets").EnumerateArray().Select(a => new ReleaseAsset(
            a.GetProperty("name").GetString() ?? "", a.GetProperty("browser_download_url").GetString() ?? "")).ToArray();
        var zip = assets.Where(a => a.Name == "TunnelDesk-win-x64.zip").ToArray();
        if (zip.Length > 1) throw new InvalidDataException("Неоднозначный ZIP релиза.");
        var package = zip.SingleOrDefault();
        if (package is null)
        {
            var installers = assets.Where(a => InstallerPattern().IsMatch(a.Name)).ToArray();
            if (installers.Length != 1) throw new InvalidDataException("Релиз должен содержать TunnelDesk-win-x64.zip или один x64 setup.exe.");
            package = installers[0];
        }
        var specific = assets.Where(a => a.Name == package.Name + ".sha256").ToArray();
        var sums = specific.Length > 0 ? specific : assets.Where(a => a.Name == "SHA256SUMS.txt").ToArray();
        if (sums.Length != 1) throw new InvalidDataException("В релизе нет однозначного файла SHA-256.");
        foreach (var asset in new[] { package, sums[0] })
        {
            var url = SafeHttp.RequireHttps(asset.Url);
            var expectedPath = $"/{repository}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(asset.Name)}";
            if (!url.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || url.Port != 443 ||
                !url.AbsolutePath.Equals(expectedPath, StringComparison.Ordinal) || url.Query.Length != 0 || url.Fragment.Length != 0)
                throw new InvalidDataException("Asset должен принадлежать тому же GitHub-репозиторию и тегу.");
        }
        return new(version, root.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "", package, sums[0]);
    }
    public static string ParseChecksum(string text, string assetName, bool singleAssetFile)
    {
        var matches = new List<string>();
        foreach (var raw in text.TrimStart('\uFEFF').Split('\n'))
        {
            var line = raw.TrimEnd('\r').Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (singleAssetFile && HashPattern().IsMatch(line)) { matches.Add(line); continue; }
            var match = ChecksumPattern().Match(line);
            if (match.Success && match.Groups[2].Value == assetName) matches.Add(match.Groups[1].Value);
        }
        if (matches.Count != 1) throw new InvalidDataException("Отсутствует или дублируется SHA-256 выбранного asset.");
        return matches[0].ToLowerInvariant();
    }
    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9_][A-Za-z0-9_.-]{0,99}$")]
    private static partial Regex RepositoryPattern();
    [GeneratedRegex(@"^TunnelDesk-(?:[0-9]+\.[0-9]+\.[0-9]+-)?win-x64(?:-setup)?\.exe$")]
    private static partial Regex InstallerPattern();
    [GeneratedRegex(@"^[a-fA-F0-9]{64}$")]
    private static partial Regex HashPattern();
    [GeneratedRegex(@"^([a-fA-F0-9]{64})[ \t]+\*?(.+)$")]
    private static partial Regex ChecksumPattern();
}
