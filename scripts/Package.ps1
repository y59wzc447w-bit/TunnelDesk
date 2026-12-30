param([string]$PublishDirectory = '', [string]$OutputDirectory = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $PublishDirectory) { $PublishDirectory = Join-Path $root 'dist/TunnelDesk' }
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $root 'dist' }
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Write-Zip([string]$Source, [string]$Target, [bool]$IsSource) {
    $base = (Resolve-Path -LiteralPath $Source).Path.TrimEnd('\')
    $stream = [IO.File]::Open([IO.Path]::GetFullPath($Target), [IO.FileMode]::Create)
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $files = Get-ChildItem -LiteralPath $base -Recurse -File -Force
        foreach ($file in $files) {
            $relative = $file.FullName.Substring($base.Length + 1).Replace('\','/')
            if ($IsSource -and $relative -match '(^|/)(bin|obj|\.build|TestResults|dist|\.vs|\.git)/') { continue }
            if ($IsSource -and ($relative -match '(^|/)(\.env[^/]*|secrets\.json|runtime\.json|owned-adapter\.json)$' -or $relative -match '\.(pfx|p12|key|pem|dpapi|zip|7z|log)(\.[^/]*)?$')) { continue }
            if (-not $IsSource -and ($relative -match '^updater/' -or $relative.EndsWith('.pdb'))) { continue }
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $relative, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    } finally { $zip.Dispose(); $stream.Dispose() }
}
Write-Zip $root (Join-Path $OutputDirectory 'TunnelDesk-source.zip') $true
Write-Zip $PublishDirectory (Join-Path $OutputDirectory 'TunnelDesk-win-x64.zip') $false
$sums = @('TunnelDesk-win-x64.zip', 'TunnelDesk-source.zip') | ForEach-Object {
    $hash = (Get-FileHash -LiteralPath (Join-Path $OutputDirectory $_) -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $_"
}
[IO.File]::WriteAllLines((Join-Path $OutputDirectory 'SHA256SUMS.txt'), [string[]]$sums, [Text.UTF8Encoding]::new($false))
Write-Host "Archives written to $OutputDirectory"
