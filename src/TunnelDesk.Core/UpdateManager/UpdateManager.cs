using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TunnelDesk.Core.Security;

namespace TunnelDesk.Core.UpdateManager;

public sealed class UpdateManager(ReleaseSettings release, string dataDirectory,
    Func<string, int, CancellationToken, Task<string>>? readText = null,
    Func<string, Stream, long, CancellationToken, Task>? download = null)
{
    public UpdateManifest? Available { get; private set; }
    public string? StagedPath { get; private set; }
    public static async Task VerifySha256Async(string path, string expected, CancellationToken ct = default)
    {
        if (expected.Length != 64 || !expected.All(Uri.IsHexDigit)) throw new InvalidDataException("Некорректный SHA-256.");
        await using var input = File.OpenRead(path);
        var actual = await SHA256.HashDataAsync(input, ct);
        if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(expected))) throw new InvalidDataException("SHA-256 не совпадает.");
    }
    public static async Task VerifyPublisherAsync(string path, IReadOnlyList<string> pins, CancellationToken ct = default)
    {
        if (pins.Count == 0) return;
        if (pins.Any(x => x.Length is not (40 or 64) || !x.All(Uri.IsHexDigit))) throw new InvalidDataException("Некорректный thumbprint издателя: ожидается 40 (SHA-1) или 64 (SHA-256) hex-символа.");
        var literal = path.Replace("'", "''");
        var script = "$s=Get-AuthenticodeSignature -LiteralPath '" + literal + "'; if($s.Status -ne 'Valid'){exit 2}; " +
            "$s.SignerCertificate.Thumbprint; $s.SignerCertificate.GetCertHashString([System.Security.Cryptography.HashAlgorithmName]::SHA256)";
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) }) psi.ArgumentList.Add(arg);
        using var child = Process.Start(psi) ?? throw new IOException();
        var stdout = child.StandardOutput.ReadToEndAsync(ct); var stderr = child.StandardError.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try { await child.WaitForExitAsync(timeout.Token); } catch { child.Kill(true); throw; }
        var hashes = (await stdout).Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries); await stderr;
        if (child.ExitCode != 0 || !hashes.Any(h => pins.Contains(h, StringComparer.OrdinalIgnoreCase))) throw new InvalidDataException("Подпись или сертификат издателя не прошли проверку.");
    }
    public async Task<bool> CheckAndStageAsync(string currentVersion, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(release.GitHubRepository)) return false;
        var get = readText ?? SafeHttp.TextAsync;
        var text = await get(GitHubRelease.LatestApiUrl(release.GitHubRepository), 2 * 1024 * 1024, ct);
        var github = GitHubRelease.Parse(text, release.GitHubRepository);
        if (new VersionNumber(github.Version).CompareTo(new VersionNumber(currentVersion)) <= 0) return false;
        var checksumText = await get(github.Checksums.Url, 1024 * 1024, ct);
        var hash = GitHubRelease.ParseChecksum(checksumText, github.Package.Name, github.Checksums.Name.EndsWith(".sha256", StringComparison.Ordinal));
        var manifest = new UpdateManifest(github.Version, github.Package.Url, hash, github.Changelog, false);
        Directory.CreateDirectory(Path.Combine(dataDirectory, "updates"));
        var target = Path.Combine(dataDirectory, "updates", "update-" + github.Version + Path.GetExtension(github.Package.Name));
        var partial = target + ".part";
        try
        {
            await using (var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
                await (download ?? SafeHttp.DownloadAsync)(manifest.DownloadUrl, output, 512L * 1024 * 1024, ct);
            await VerifySha256Async(partial, manifest.Sha256, ct);
            var pins = release.PublisherThumbprints.Concat(release.PublisherCertificateSha256).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (pins.Length > 0)
            {
                if (target.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    var staging = Path.Combine(dataDirectory, "updates", "verify-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        ZipPackage.Extract(partial, staging);
                        await VerifyPublisherAsync(Path.Combine(staging, "TunnelDesk.exe"), pins, ct);
                    }
                    finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
                }
                else await VerifyPublisherAsync(partial, pins, ct);
            }
            File.Move(partial, target, true);
            StagedPath = target; Available = manifest;
            return true;
        }
        finally { if (File.Exists(partial)) File.Delete(partial); }
    }
    public Process StartUpdater()
    {
        if (Available is null || StagedPath is null) throw new InvalidOperationException("Обновление не загружено.");
        var temp = Path.Combine(Path.GetTempPath(), "TunnelDesk-update-" + Guid.NewGuid().ToString("N"));
        ProtectedStore.SecureDirectory(temp);
        var runner = Path.Combine(temp, "TunnelDesk.Updater.exe");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TunnelDesk.Updater.exe"), runner);
        var script = Path.Combine(temp, "Apply-Update.ps1");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Apply-Update.ps1"), script);
        File.WriteAllText(Path.Combine(temp, "release-settings.json"), JsonSerializer.Serialize(release));
        var request = Path.Combine(temp, "request.json");
        File.WriteAllText(request, JsonSerializer.Serialize(new
        {
            ParentPid = Environment.ProcessId, ParentStartTicks = Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks,
            PackagePath = StagedPath, Sha256 = Available.Sha256, TargetDirectory = AppContext.BaseDirectory,
            Version = Available.Version, PublisherPins = release.PublisherThumbprints.Concat(release.PublisherCertificateSha256).ToArray()
        }));
        var psi = new ProcessStartInfo(runner) { UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add(request);
        return Process.Start(psi) ?? throw new IOException("Не удалось запустить обновление.");
    }
}
