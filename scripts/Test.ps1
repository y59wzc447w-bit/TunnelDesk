param([string]$Dotnet = 'dotnet')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$env:TUNNELDESK_CORE = Join-Path $root 'vendor'
if (-not (Test-Path (Join-Path $env:TUNNELDESK_CORE 'sing-box.exe'))) { throw 'Run Fetch-Dependencies.ps1 first.' }
& $Dotnet test (Join-Path $root 'TunnelDesk.sln') -c Release --logger 'trx;LogFileName=tests.trx' --results-directory (Join-Path $root 'TestResults')
if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
