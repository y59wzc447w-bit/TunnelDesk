param([string]$DownloadDirectory = (Join-Path $env:TEMP 'TunnelDesk-dependencies'))
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path $PSScriptRoot -Parent
$vendor = Join-Path $root 'vendor'
New-Item -ItemType Directory -Force $vendor,$DownloadDirectory | Out-Null
function Fetch-Verified($Url, $Name, $Hash) {
    $path = Join-Path $DownloadDirectory $Name
    Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $path
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $Hash) { throw "Checksum mismatch: $Name" }
    return $path
}
$sing = Fetch-Verified 'https://github.com/SagerNet/sing-box/releases/download/v1.12.14/sing-box-1.12.14-windows-amd64.zip' 'sing-box.zip' 'aa57fe949c34bcb8f48cc9335e9af0f0f78c94e5bbe542ee00a26c7e3a3d7cd1'
$wintun = Fetch-Verified 'https://www.wintun.net/builds/wintun-0.14.1.zip' 'wintun.zip' '07c256185d6ee3652e09fa55c0b673e2624b565e02c4b9091c79ca7d2f24ef51'
Expand-Archive -LiteralPath $sing -DestinationPath (Join-Path $DownloadDirectory 'sing') -Force
Expand-Archive -LiteralPath $wintun -DestinationPath (Join-Path $DownloadDirectory 'wintun') -Force
Copy-Item -LiteralPath (Join-Path $DownloadDirectory 'sing/sing-box-1.12.14-windows-amd64/sing-box.exe') -Destination $vendor
Copy-Item -LiteralPath (Join-Path $DownloadDirectory 'sing/sing-box-1.12.14-windows-amd64/LICENSE') -Destination (Join-Path $vendor 'LICENSE.sing-box.txt')
Copy-Item -LiteralPath (Join-Path $DownloadDirectory 'wintun/wintun/bin/amd64/wintun.dll') -Destination $vendor
Copy-Item -LiteralPath (Join-Path $DownloadDirectory 'wintun/wintun/LICENSE.txt') -Destination (Join-Path $vendor 'LICENSE.wintun.txt')
if ((Get-AuthenticodeSignature -LiteralPath (Join-Path $vendor 'wintun.dll')).Status -ne 'Valid') { throw 'Wintun Authenticode validation failed' }
Write-Host 'Pinned x64 dependencies downloaded and verified.'
