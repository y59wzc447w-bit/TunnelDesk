param([string]$Dotnet = 'dotnet', [string]$Destination = '', [switch]$FrameworkDependent, [string]$Version = '', [string]$GitHubRepository = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $Destination) { $Destination = Join-Path $root 'dist/TunnelDesk' }
$Destination = [IO.Path]::GetFullPath($Destination)
if (-not (Test-Path (Join-Path $root 'vendor/wintun.dll'))) { throw 'Run Fetch-Dependencies.ps1 first.' }
$contained = if ($FrameworkDependent) { 'false' } else { 'true' }
$versionArgs = @()
if ($Version) {
    if ($Version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') { throw 'Stable version must be MAJOR.MINOR.PATCH' }
    $versionArgs = @('-p:Version=' + $Version)
}
& $Dotnet publish (Join-Path $root 'src/TunnelDesk.UI/TunnelDesk.UI.csproj') -c Release -r win-x64 --self-contained $contained -o $Destination @versionArgs
if ($LASTEXITCODE -ne 0) { throw 'UI publish failed' }
# The helper is single-file, copied out before running, so the installer can replace every installed file.
$helperBuild = Join-Path $root '.build/updater'
& $Dotnet publish (Join-Path $root 'src/TunnelDesk.Updater/TunnelDesk.Updater.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $helperBuild @versionArgs
if ($LASTEXITCODE -ne 0) { throw 'Updater publish failed' }
Copy-Item -LiteralPath (Join-Path $helperBuild 'TunnelDesk.Updater.exe') -Destination $Destination -Force
if ($GitHubRepository) {
    if ($GitHubRepository -notmatch '^[A-Za-z0-9-]+/[A-Za-z0-9_.-]+$') { throw 'Invalid GitHub owner/repo' }
    $settingsPath = Join-Path $Destination 'release-settings.json'
    $settings = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
    $settings.gitHubRepository = $GitHubRepository
    [IO.File]::WriteAllText($settingsPath, ($settings | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))
}
Copy-Item -LiteralPath (Join-Path $root 'README.md'),(Join-Path $root 'THIRD-PARTY-NOTICES.md'),(Join-Path $root 'LICENSE'),(Join-Path $root 'COPYING') -Destination $Destination -Force
Write-Host "Published to $Destination"
