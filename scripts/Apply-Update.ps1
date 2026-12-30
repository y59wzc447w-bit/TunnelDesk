param([string]$RequestPath)
$ErrorActionPreference = 'Stop'

function Assert-NoReparsePoint([string]$Path) {
    $current = [IO.Path]::GetFullPath($Path)
    while ($current) {
        if (Test-Path -LiteralPath $current) {
            if (((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Reparse points are not allowed in update paths.' }
        }
        $parent = [IO.Path]::GetDirectoryName($current.TrimEnd('\'))
        if ($parent -eq $current) { break }
        $current = $parent
    }
}

function Install-StagedFiles([string]$Stage, [string]$Target, [string]$Backup) {
    $stageRoot = [IO.Path]::GetFullPath($Stage).TrimEnd('\') + '\'
    $targetRoot = [IO.Path]::GetFullPath($Target).TrimEnd('\') + '\'
    Assert-NoReparsePoint $stageRoot
    Assert-NoReparsePoint $targetRoot
    New-Item -ItemType Directory -Path $Backup -Force | Out-Null
    $changes = [Collections.Generic.List[object]]::new()
    $files = @(Get-ChildItem -LiteralPath $stageRoot -File -Recurse -Force)
    # DPAPI data lives in LOCALAPPDATA, outside the install tree. Also preserve legacy portable data.
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($stageRoot.Length)
        if ($relative -match '(^|\\)(data|userdata|updates)(\\|$)' -or $relative -match '\.dpapi(\.bak)?$' -or $relative -eq 'owned-adapter.json' -or $relative -eq 'runtime.json') { continue }
        $destination = [IO.Path]::GetFullPath((Join-Path $targetRoot $relative))
        if (-not $destination.StartsWith($targetRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Path escapes application directory.' }
        Assert-NoReparsePoint $destination
        if ($relative -eq 'release-settings.json' -and (Test-Path -LiteralPath $destination)) { continue }
        $changes.Add([pscustomobject]@{ Source=$file.FullName; Destination=$destination; Backup=(Join-Path $Backup $relative); Existed=(Test-Path -LiteralPath $destination); Applied=$false })
    }
    # Back up every destination before changing any installed file.
    foreach ($change in $changes) {
        if ($change.Existed) {
            New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($change.Backup)) -Force | Out-Null
            Copy-Item -LiteralPath $change.Destination -Destination $change.Backup -Force
        }
    }
    try {
        foreach ($change in $changes) {
            New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($change.Destination)) -Force | Out-Null
            $change.Applied = $true
            Copy-Item -LiteralPath $change.Source -Destination $change.Destination -Force
        }
    } catch {
        $failure = $_
        $rollbackFailed = $false
        foreach ($change in $changes) {
            if (-not $change.Applied) { continue }
            try {
                if ($change.Existed) { Copy-Item -LiteralPath $change.Backup -Destination $change.Destination -Force }
                elseif (Test-Path -LiteralPath $change.Destination) { Remove-Item -LiteralPath $change.Destination -Force }
            } catch { $rollbackFailed = $true }
        }
        if ($rollbackFailed) { throw 'Update failed; restore any locked files from the preserved backup after closing the locking process.' }
        throw $failure
    }
}

function Read-UpdateRequest([string]$RequestFile) {
    # Windows PowerShell 5.1 otherwise interprets UTF-8 without BOM using the ANSI code page.
    return ([IO.File]::ReadAllText($RequestFile, [Text.Encoding]::UTF8) | ConvertFrom-Json)
}

function Invoke-TunnelDeskUpdate([string]$RequestFile) {
    $request = Read-UpdateRequest $RequestFile
    $parent = Get-Process -Id ([int]$request.ParentPid) -ErrorAction SilentlyContinue
    if ($parent) {
        if ($parent.StartTime.ToUniversalTime().Ticks -ne [long]$request.ParentStartTicks) { throw 'Parent PID was reused.' }
        if (-not $parent.WaitForExit(60000)) { throw 'Client did not exit within 60 seconds.' }
    }
    $work = Split-Path -Parent $RequestFile
    # The single-file helper rehashes and locks the package, validates ZIP paths/size,
    # extracts into TEMP and optionally verifies the publisher certificate.
    $helper = Start-Process -FilePath (Join-Path $work 'TunnelDesk.Updater.exe') -ArgumentList @('--stage', ('"' + $RequestFile + '"')) -WindowStyle Hidden -PassThru -Wait
    if ($helper.ExitCode -ne 0) { throw 'Package verification or extraction failed.' }
    if ([IO.Path]::GetExtension($request.PackagePath) -ne '.zip') { return }
    $target = [IO.Path]::GetFullPath($request.TargetDirectory)
    $stage = Join-Path $work 'staged'
    Install-StagedFiles $stage $target (Join-Path $work 'backup')
    Start-Process -FilePath (Join-Path $target 'TunnelDesk.exe') -WorkingDirectory $target -WindowStyle Normal | Out-Null
}

# Dot-sourcing exposes the installation function for integration tests without executing an update.
if ($MyInvocation.InvocationName -ne '.') {
    try { Invoke-TunnelDeskUpdate $RequestPath; exit 0 }
    catch {
        $logDirectory = Join-Path $env:LOCALAPPDATA 'TunnelDesk'
        New-Item -ItemType Directory -Path $logDirectory -Force | Out-Null
        [IO.File]::WriteAllText((Join-Path $logDirectory 'update-error.txt'), ((Get-Date).ToUniversalTime().ToString('o') + ': update failed; files/rollback backup preserved in ' + (Split-Path -Parent $RequestPath)))
        exit 1
    }
}
