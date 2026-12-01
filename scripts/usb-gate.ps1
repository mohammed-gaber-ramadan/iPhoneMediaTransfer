[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$VideoName,
    [Parameter(Mandatory=$true)][string]$Destination,
    [string]$DeviceId,
    [switch]$OriginalsConfirmed,
    [string]$Cli = (Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts/Cli/Imt.Cli.exe')
)
$ErrorActionPreference = 'Stop'
if (-not $OriginalsConfirmed) { throw 'Enable Keep Originals on iPhone first, then pass -OriginalsConfirmed.' }
if (-not (Test-Path $Cli)) { throw 'Build first with scripts/build.ps1.' }
$evidence = Join-Path (Split-Path $PSScriptRoot -Parent) ('artifacts/gate-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $evidence -Force | Out-Null
$deviceArgs = @()
if ($DeviceId) { $deviceArgs = @('--device', $DeviceId) }
& $Cli devices | Set-Content (Join-Path $evidence 'devices.json') -Encoding UTF8
if ($LASTEXITCODE -ne 0) { throw 'Device discovery failed.' }
& $Cli scan @deviceArgs --out (Join-Path $evidence 'catalog.jsonl')
if ($LASTEXITCODE -ne 0) { throw 'Media scan failed. Unlock, tap Trust, and retry.' }
$timer = [Diagnostics.Stopwatch]::StartNew()
& $Cli copy @deviceArgs --name $VideoName --destination $Destination --verify Maximum --originals-confirmed --report (Join-Path $evidence 'copy-report.json') 2> (Join-Path $evidence 'progress.jsonl')
$copyExit = $LASTEXITCODE
$timer.Stop()
[pscustomobject]@{
    at = [DateTimeOffset]::Now.ToString('o')
    os = [Environment]::OSVersion.VersionString
    elapsed_seconds = $timer.Elapsed.TotalSeconds
    exit_code = $copyExit
    hardware_gate = 'INCOMPLETE: independent comparison and manual disconnect/reconnect tests still required'
} | ConvertTo-Json | Set-Content (Join-Path $evidence 'run-summary.json') -Encoding UTF8
Write-Host "Local evidence: $evidence"
Write-Host 'Contains personal device/media metadata. Review before choosing to share any report.'
if ($copyExit -ne 0) { throw 'Copy did not succeed; inspect the report and recovery guidance.' }
Write-Host 'Now follow docs/HARDWARE-GATE.md for independent file comparison and unplug/reconnect tests.'
