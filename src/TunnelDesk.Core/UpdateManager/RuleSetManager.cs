using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using TunnelDesk.Core.Security;

namespace TunnelDesk.Core.UpdateManager;

public sealed class RuleSetManager(string directory, string coreDirectory)
{
    public IEnumerable<(string Tag, string Path)> Installed(IEnumerable<RouteSetSource> sources) => sources
        .Where(s => ValidTag(s.Tag) && File.Exists(Path.Combine(directory, s.Tag + ".srs")))
        .Select(s => (s.Tag, Path.Combine(directory, s.Tag + ".srs")));
    private static bool ValidTag(string tag) => Regex.IsMatch(tag, "^[a-z0-9-]{1,64}$", RegexOptions.CultureInvariant);
    public async Task RefreshAsync(IEnumerable<RouteSetSource> sources, CancellationToken ct = default)
    {
        Directory.CreateDirectory(directory);
        foreach (var source in sources)
        {
            if (!ValidTag(source.Tag)) throw new InvalidDataException("Некорректный тег rule-set.");
            using var json = JsonDocument.Parse(await SafeHttp.TextAsync(source.ManifestUrl, 65536, ct));
            var url = json.RootElement.GetProperty("download_url").GetString()!;
            var hash = json.RootElement.GetProperty("sha256").GetString()!;
            var target = Path.Combine(directory, source.Tag + ".srs");
            if (File.Exists(target))
            {
                try { await UpdateManager.VerifySha256Async(target, hash, ct); continue; }
                catch (InvalidDataException) { }
            }
            var partial = target + ".part";
            try
            {
                await using (var output = File.Create(partial)) await SafeHttp.DownloadAsync(url, output, 32 * 1024 * 1024, ct);
                await UpdateManager.VerifySha256Async(partial, hash, ct);
                var psi = new ProcessStartInfo(Path.Combine(coreDirectory, "sing-box.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                foreach (var a in new[] { "rule-set", "decompile", "--output", partial + ".json", partial }) psi.ArgumentList.Add(a);
                using var child = Process.Start(psi) ?? throw new IOException();
                var stdout = child.StandardOutput.ReadToEndAsync(ct); var stderr = child.StandardError.ReadToEndAsync(ct);
                try { await child.WaitForExitAsync(ct); } catch { child.Kill(true); throw; }
                await stdout; await stderr;
                if (child.ExitCode != 0) throw new InvalidDataException("Некорректный SRS rule-set.");
                File.Move(partial, target, true); // Active core reloads rules on the next connection.
            }
            finally
            {
                if (File.Exists(partial)) File.Delete(partial);
                if (File.Exists(partial + ".json")) File.Delete(partial + ".json");
            }
        }
    }
}
