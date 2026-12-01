# Developer setup and release build

## Requirements

- Windows 11 x64; standard user for application use.
- Stable .NET 10 SDK, selected by `global.json` (10.0.100 minimum, latest feature
  band allowed). Use an IDE version that supports .NET 10 and `.slnx`, or CLI.
- Visual Studio Build Tools 2022: **Desktop development with C++**, MSVC v143,
  Windows 10/11 SDK, and C++ CMake tools. This toolset is used for native C++;
  the managed application builds with the independently installed .NET SDK.
- `cmake`, `ctest`, `dotnet` available in the shell PATH. Use a Developer
  PowerShell if necessary.
- NuGet access for Microsoft.Data.Sqlite 10.0.12 and its transitive dependencies;
  version observed on the [official package page](https://www.nuget.org/packages/Microsoft.Data.Sqlite/).
- Optional installer compilation: Inno Setup 6, whose `ISCC.exe` is discoverable
  through PATH or its default installation directory.

No command changes PowerShell execution policy, disables Windows security,
installs Apple drivers, or downloads unofficial DLLs. Install prerequisites using
their official distributions and your normal workstation policy.

## Build

```powershell
.\scripts\build.ps1
```

The script configures/builds the C++ worker, runs its tests, restores/builds the
managed solution, runs the managed executable tests, publishes Desktop and CLI
with the .NET runtime, copies the worker, and launches a UI smoke check. A failed
step terminates the script. Run from an interactive desktop for the UI check.

Using a different installed CMake Visual Studio generator:

```powershell
.\scripts\build.ps1 -CMakeGenerator 'Visual Studio 18 2026'
```

Use a generator actually listed by `cmake --help`; this example is not a request
to install or assume that specific IDE.

The first restore emits `packages.lock.json` files. Review and commit them after
the first successful Windows restore. CI can then use `--locked-mode`. They are
not fabricated in this source delivery. Builds are not bit-for-bit reproducible
until SDK and transitive dependency lock files are established.

## Test commands

```powershell
dotnet run --project tests/MediaTransfer.Tests -c Release
# Optional actual 10 GiB local write + verification; requires disk space in TEMP:
dotnet run --project tests/MediaTransfer.Tests -c Release -- --large
.\scripts\ui-smoke.ps1 -Executable .\artifacts\Desktop\Imt.Desktop.exe
```

These are console tests with a nonzero exit on failure, rather than xUnit/MSTest.
`dotnet test` is not the test entrypoint for this repository.

The portable part of the exact native byte pump also runs on Linux:

```bash
c++ -std=c++20 -Wall -Wextra -Werror -O2 native/stream_core_tests.cpp -o /tmp/imt-stream-tests
/tmp/imt-stream-tests
python3 scripts/validate-source.py
```

## Packaging

```powershell
.\scripts\build.ps1 -Installer
```

Output: `artifacts/installer/iPhoneMediaTransfer-USB-Probe-0.1.0-win-x64.exe`.
The path is a build recipe output; no installer binary is included here.

Inno Setup installs per user, explains Apple Devices prerequisites before setup,
offers a Start-menu shortcut and uninstaller, and preserves user backup/index
data on uninstall. No Apple drivers are redistributed. Separate self-contained
Desktop and CLI folders trade installer size for simple dependency isolation.

Before a production release: review current dependency advisories; qualify all
hardware tests; sign binaries/installer with the distributor's trusted code-signing
certificate; verify signatures; test clean install, upgrade and uninstall on
Windows 11 x64 without developer tools. Do not self-sign or install a root CA
just to claim production signing. ARM64 and NAS are separate future targets.

## Git / CI

The archive is a source project with a CI template, not a remotely published
repository. Create a repository under your ownership if desired and commit the
files. Never commit device catalogs, media, backup databases, signing keys or
private gate reports. The included GitHub workflow only builds/tests software;
hosted runners cannot validate the physical iPhone.
