[CmdletBinding()]
param([switch]$Installer, [switch]$Portable, [switch]$LargeFileTest, [string]$CMakeGenerator = 'Visual Studio 17 2022')
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$projectRoot = Split-Path $PSScriptRoot -Parent
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'Build the USB application on Windows 11 x64.' }
foreach ($tool in @('dotnet', 'cmake')) {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
        throw "$tool is missing. Install .NET 10 SDK and Visual Studio C++ build tools with Windows SDK and CMake. See docs/BUILD.md."
    }
}
function Check-Exit([string]$Step) { if ($LASTEXITCODE -ne 0) { throw "$Step failed (exit $LASTEXITCODE)." } }
Push-Location $projectRoot
try {
    New-Item -ItemType Directory -Force -Path 'artifacts' | Out-Null
    & cmake -S native -B artifacts/native -G $CMakeGenerator -A x64
    Check-Exit 'Native configure'
    & cmake --build artifacts/native --config Release
    Check-Exit 'Native build'
    & ctest --test-dir artifacts/native -C Release --output-on-failure
    Check-Exit 'Native tests'
    & dotnet restore iPhoneMediaTransfer.slnx --use-lock-file
    Check-Exit 'NuGet restore'
    & dotnet build iPhoneMediaTransfer.slnx -c Release --no-restore
    Check-Exit 'Managed build'
    & dotnet run --project tests/MediaTransfer.Tests -c Release --no-build
    Check-Exit 'Managed tests'
    if ($LargeFileTest) {
        Write-Host 'Running actual local 10 GiB write/read test. Ensure at least 12 GiB free in TEMP.'
        & dotnet run --project tests/MediaTransfer.Tests -c Release --no-build -- --large
        Check-Exit 'Large local file test'
    }
    foreach ($project in @('Desktop', 'Cli')) {
        & dotnet publish "src/MediaTransfer.$project/MediaTransfer.$project.csproj" -c Release -r win-x64 --self-contained true -o "artifacts/$project" -p:PublishSingleFile=false -p:PublishTrimmed=false
        Check-Exit "Publish $project"
        Copy-Item 'artifacts/native/Release/Imt.WpdWorker.exe' "artifacts/$project/Imt.WpdWorker.exe" -Force
        Copy-Item 'installer/DEPENDENCIES.txt' "artifacts/$project/DEPENDENCIES.txt" -Force
    }
    & "$PSScriptRoot/ui-smoke.ps1" -Executable "$projectRoot/artifacts/Desktop/Imt.Desktop.exe"
    if ($Portable) {
        & "$PSScriptRoot/package-portable.ps1"
        Check-Exit 'Portable package'
    }
    Get-ChildItem 'artifacts/Desktop', 'artifacts/Cli' -File -Recurse | Get-FileHash -Algorithm SHA256 |
        Select-Object Path, Hash | ConvertTo-Json -Depth 4 | Set-Content 'artifacts/build-hashes.json' -Encoding UTF8
    if ($Installer) {
        $iscc = Get-Command ISCC.exe -ErrorAction SilentlyContinue
        $compiler = if ($iscc) { $iscc.Source } else { Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe' }
        if (-not (Test-Path $compiler)) { throw 'Install Inno Setup 6 to compile installer/MediaTransfer.iss. Published application folders are ready for validation.' }
        & $compiler 'installer/MediaTransfer.iss'
        Check-Exit 'Installer compilation'
    }
    Write-Host 'Build and automated software checks succeeded. Physical iPhone validation is still required.'
    Write-Host 'Diagnostic desktop: artifacts/Desktop/Imt.Desktop.exe'
    Write-Host 'CLI: artifacts/Cli/Imt.Cli.exe'
}
finally { Pop-Location }
