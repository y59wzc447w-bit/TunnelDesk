using System.Diagnostics;
using System.Text.Json;
using TunnelDesk.Core.UpdateManager;

try
{
    if (args.Length == 2 && args[0] == "--stage")
    {
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(args[1]));
        var request = doc.RootElement;
        var package = request.GetProperty("PackagePath").GetString()!;
        var hash = request.GetProperty("Sha256").GetString()!;
        var pins = request.GetProperty("PublisherPins").EnumerateArray().Select(x => x.GetString()!).ToArray();
        using var locked = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read);
        await UpdateManager.VerifySha256Async(package, hash);
        if (package.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            var stage = Path.Combine(Path.GetDirectoryName(args[1])!, "staged");
            ZipPackage.Extract(package, stage);
            await UpdateManager.VerifyPublisherAsync(Path.Combine(stage, "TunnelDesk.exe"), pins);
            return 0;
        }
        await UpdateManager.VerifyPublisherAsync(package, pins);
        var install = new ProcessStartInfo(package) { UseShellExecute = false };
        foreach (var arg in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-", "/RESTARTCLIENT=1" }) install.ArgumentList.Add(arg);
        using var installer = Process.Start(install) ?? throw new IOException();
        await installer.WaitForExitAsync();
        return installer.ExitCode;
    }
    if (args.Length != 1) return 2;
    var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
    { UseShellExecute = false, CreateNoWindow = true };
    foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(AppContext.BaseDirectory, "Apply-Update.ps1"), "-RequestPath", args[0] }) psi.ArgumentList.Add(arg);
    using var script = Process.Start(psi) ?? throw new IOException();
    await script.WaitForExitAsync();
    return script.ExitCode;
}
catch (Exception)
{
    // No secrets or command-line paths in the log.
    var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TunnelDesk");
    Directory.CreateDirectory(dir);
    await File.WriteAllTextAsync(Path.Combine(dir, "update-error.txt"), $"{DateTimeOffset.UtcNow:O}: обновление не установлено; повторите из клиента или вручную.\n");
    return 1;
}
