[CmdletBinding()]
param(
    [string]$PublishDirectory = (Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts\Desktop'),
    [string]$OutputPath
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$projectRoot = Split-Path $PSScriptRoot -Parent
$publishRoot = [IO.Path]::GetFullPath($PublishDirectory)
foreach ($required in @('Imt.Desktop.exe', 'Imt.WpdWorker.exe', 'DEPENDENCIES.txt')) {
    if (-not (Test-Path -LiteralPath (Join-Path $publishRoot $required))) { throw "Missing published file: $required. Run scripts\build.ps1 first." }
}
$version = ([version](Get-Item -LiteralPath (Join-Path $publishRoot 'Imt.Desktop.exe')).VersionInfo.FileVersion).ToString(3)
if (-not $OutputPath) { $OutputPath = Join-Path $projectRoot "artifacts\iPhoneMediaTransfer-$version-portable-win-x64.zip" }
$archivePath = [IO.Path]::GetFullPath($OutputPath)
$readme = Join-Path $projectRoot 'installer\PORTABLE-README.txt'
foreach ($document in @($readme, (Join-Path $projectRoot 'BUILD-STATUS.md'), (Join-Path $projectRoot 'LICENSE'), (Join-Path $projectRoot 'THIRD-PARTY-NOTICES.md'))) {
    if (-not (Test-Path -LiteralPath $document)) { throw "Missing package document: $document" }
}
New-Item -ItemType Directory -Force -Path (Split-Path $archivePath -Parent) | Out-Null
if (Test-Path -LiteralPath $archivePath) { throw "Archive already exists. Choose a new output path: $archivePath" }
Add-Type -AssemblyName System.IO.Compression
$archive = [IO.Compression.ZipFile]::Open($archivePath, [IO.Compression.ZipArchiveMode]::Create)
try {
    $rootName = "iPhoneMediaTransfer-$version"
    foreach ($file in Get-ChildItem -LiteralPath $publishRoot -Recurse -File) {
        $relative = [IO.Path]::GetRelativePath($publishRoot, $file.FullName).Replace('\', '/')
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, "$rootName/$relative", [IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
    foreach ($document in @($readme, (Join-Path $projectRoot 'BUILD-STATUS.md'), (Join-Path $projectRoot 'LICENSE'), (Join-Path $projectRoot 'THIRD-PARTY-NOTICES.md'))) {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $document, "$rootName/$([IO.Path]::GetFileName($document))", [IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
}
finally { $archive.Dispose() }
$size = (Get-Item -LiteralPath $archivePath).Length
$checksumPath = "$archivePath.sha256"
$checksum = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
"$checksum *$([IO.Path]::GetFileName($archivePath))" | Set-Content -LiteralPath $checksumPath -NoNewline -Encoding ascii
Write-Host "Portable package created: $archivePath ($([math]::Round($size / 1MB, 1)) MiB)"
Write-Host "SHA-256 checksum: $checksumPath"
