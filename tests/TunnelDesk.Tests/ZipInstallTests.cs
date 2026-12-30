using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using TunnelDesk.Core.UpdateManager;
using Xunit;

namespace TunnelDesk.Tests;

public class ZipInstallTests
{
    [Fact] public void ExtractCompletePackageAndRejectDuplicateEntries()
    {
        var dir = Path.Combine(Path.GetTempPath(), "TunnelDesk-archive-" + Guid.NewGuid()); Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "update.zip");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
                foreach (var name in new[] { "TunnelDesk.exe", "TunnelDesk.dll", "TunnelDesk.Updater.exe", "Apply-Update.ps1", "core/sing-box.exe", "core/wintun.dll" })
                { using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write("package"); }
            ZipPackage.Extract(path, Path.Combine(dir, "good"));
            Assert.Equal("package", File.ReadAllText(Path.Combine(dir, "good", "core", "wintun.dll")));
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update)) zip.CreateEntry("TUNNELDESK.EXE");
            Assert.Throws<InvalidDataException>(() => ZipPackage.Extract(path, Path.Combine(dir, "bad")));
        }
        finally { Directory.Delete(dir, true); }
    }
    [Theory][InlineData(false)][InlineData(true)]
    public async Task PowerShellInstallerPreservesSettingsAndRollsBackOnFailure(bool simulateFailure)
    {
        var dir = Path.Combine(Path.GetTempPath(), "TunnelDesk install тест ' " + Guid.NewGuid()); Directory.CreateDirectory(dir);
        try
        {
            var harness = Path.Combine(dir, "harness.ps1");
            await File.WriteAllTextAsync(harness, """
                param($Installer, $Root, $Fail)
                $ErrorActionPreference='Stop'
                . $Installer
                $requestFile=Join-Path $Root 'request.json'
                [IO.File]::WriteAllText($requestFile, (@{ TargetDirectory=$Root } | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
                if((Read-UpdateRequest $requestFile).TargetDirectory -ne $Root){throw 'UTF-8 request path changed'}
                $stage=Join-Path $Root 'stage'
                $target=Join-Path $Root 'target'
                $backup=Join-Path $Root 'backup'
                New-Item -ItemType Directory -Path $stage,$target | Out-Null
                [IO.File]::WriteAllText((Join-Path $stage 'a.dll'),'new-a')
                [IO.File]::WriteAllText((Join-Path $stage 'z.dll'),'new-z')
                [IO.File]::WriteAllText((Join-Path $stage 'release-settings.json'),'new-config')
                [IO.File]::WriteAllText((Join-Path $stage 'settings.dpapi'),'do-not-import')
                [IO.File]::WriteAllText((Join-Path $target 'a.dll'),'old-a')
                [IO.File]::WriteAllText((Join-Path $target 'z.dll'),'old-z')
                [IO.File]::WriteAllText((Join-Path $target 'release-settings.json'),'owner-config')
                [IO.File]::WriteAllText((Join-Path $target 'settings.dpapi'),'encrypted-user-data')
                if($Fail -eq 'yes') {
                    $lock=[IO.File]::Open((Join-Path $target 'z.dll'),[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
                    try {
                        $rejected=$false
                        try { Install-StagedFiles $stage $target $backup } catch { $rejected=$true }
                        if(-not $rejected){throw 'Expected a locked-file error'}
                    } finally { $lock.Dispose() }
                    if([IO.File]::ReadAllText((Join-Path $target 'a.dll')) -ne 'old-a'){throw 'Rollback failed'}
                } else {
                    Install-StagedFiles $stage $target $backup
                    if([IO.File]::ReadAllText((Join-Path $target 'a.dll')) -ne 'new-a'){throw 'Not updated'}
                    if([IO.File]::ReadAllText((Join-Path $target 'z.dll')) -ne 'new-z'){throw 'Not updated'}
                }
                if([IO.File]::ReadAllText((Join-Path $target 'release-settings.json')) -ne 'owner-config'){throw 'Local updater config changed'}
                if([IO.File]::ReadAllText((Join-Path $target 'settings.dpapi')) -ne 'encrypted-user-data'){throw 'DPAPI data changed'}
                """, new UTF8Encoding(true));
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", harness, "-Installer", Path.Combine(AppContext.BaseDirectory, "Apply-Update.ps1"), "-Root", dir, "-Fail", simulateFailure ? "yes" : "no" }) psi.ArgumentList.Add(a);
            using var child = Process.Start(psi)!;
            var errors = child.StandardError.ReadToEndAsync(); var output = child.StandardOutput.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { await child.WaitForExitAsync(timeout.Token); } catch { child.Kill(true); throw; }
            Assert.True(child.ExitCode == 0, await errors + await output);
        }
        finally { Directory.Delete(dir, true); }
    }
}
