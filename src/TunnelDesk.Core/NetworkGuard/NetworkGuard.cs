using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace TunnelDesk.Core.NetworkGuard;

public sealed record AdapterIdentity(Guid InterfaceGuid, int ifIndex, string PnPDeviceID);
public sealed class NetworkGuard(string dataDirectory)
{
    private readonly string journal = Path.Combine(dataDirectory, "owned-adapter.json");
    public static bool IsAdministrator => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    public static void CheckPrerequisites(string coreDirectory)
    {
        if (!Environment.Is64BitProcess || !IsAdministrator) throw new InvalidOperationException("Требуется запуск Windows x64 от администратора.");
        foreach (var file in new[] { "sing-box.exe", "wintun.dll" })
            if (!File.Exists(Path.Combine(coreDirectory, file))) throw new FileNotFoundException($"Отсутствует {file}. Выполните scripts/Fetch-Dependencies.ps1.");
    }
    private static async Task<string> PowerShellAsync(string script)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("-NoProfile"); psi.ArgumentList.Add("-NonInteractive"); psi.ArgumentList.Add("-EncodedCommand");
        psi.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes("$ErrorActionPreference='Stop'; " + script)));
        using var process = Process.Start(psi) ?? throw new IOException("Не удалось запустить PowerShell.");
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { process.Kill(true); throw new IOException("Истекло время операции с сетевым адаптером."); }
        await stderr;
        if (process.ExitCode != 0) throw new IOException("Не удалось проверить или очистить tun0. См. README: восстановление сети.");
        return (await stdout).Trim();
    }
    public async Task<AdapterIdentity?> FindAsync()
    {
        var json = await PowerShellAsync("$a=Get-NetAdapter -IncludeHidden | Where-Object Name -eq 'tun0'; if($a){ [pscustomobject]@{ InterfaceGuid=([guid]$a.InterfaceGuid).ToString('D'); ifIndex=[int]$a.ifIndex; PnPDeviceID=[string]$a.PnPDeviceID } | ConvertTo-Json -Compress }");
        return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<AdapterIdentity>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    }
    public async Task EnsureAvailableAsync()
    {
        await RecoverAsync();
        if (await FindAsync() is not null) throw new InvalidOperationException("Интерфейс tun0 уже занят другим процессом. Закройте другой VPN.");
    }
    public async Task<AdapterIdentity?> CaptureAsync()
    {
        if (await FindAsync() is { } adapter)
        {
            await File.WriteAllTextAsync(journal + ".tmp", JsonSerializer.Serialize(adapter));
            File.Move(journal + ".tmp", journal, true);
            return adapter;
        }
        return null;
    }
    public async Task RecoverAsync()
    {
        if (!File.Exists(journal)) return;
        var owned = JsonSerializer.Deserialize<AdapterIdentity>(await File.ReadAllTextAsync(journal)) ?? throw new IOException("Повреждён журнал адаптера.");
        // Only this GUID is ever touched. Interface indices may be reused by Windows.
        var guid = owned.InterfaceGuid.ToString("D");
        var pnpId = await PowerShellAsync("$a=Get-NetAdapter -IncludeHidden | Where-Object { [guid]$_.InterfaceGuid -eq [guid]'" + guid + "' }; " +
            "if($a){ if($a.Name -ne 'tun0'){ throw 'Adapter renamed; manual review required' }; " +
            "Get-NetRoute -InterfaceIndex $a.ifIndex -ErrorAction SilentlyContinue | Remove-NetRoute -Confirm:$false; " +
            "$id=$a.PnPDeviceID; if(-not $id){ throw 'Missing device identity' }; $id }");
        if (!string.IsNullOrWhiteSpace(pnpId))
        {
            NativeDevice.Remove(pnpId);
            await PowerShellAsync("if(Get-NetAdapter -IncludeHidden | Where-Object { [guid]$_.InterfaceGuid -eq [guid]'" + guid + "' }){throw 'Adapter still present'}");
        }
        File.Delete(journal);
    }
}
