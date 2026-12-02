# iPhone Media Transfer for Windows

**Version 1.2.0 — portable Windows 11 desktop release.**

The project contains a Windows WPD adapter, C# transfer engine, SQLite backup
index, command-line diagnostics, and a WPF desktop application. The published
portable package is self-contained and runs without an application installer.
Each target computer still needs Apple's Windows USB device support.

See `BUILD-STATUS.md` for completed software and connected-device checks and the
remaining physical hardware tests.

## Start on your Windows 11 laptop

1. Follow [Apple's USB setup](https://support.apple.com/en-us/120267): install
   Apple Devices, connect a data-capable cable, unlock iPhone and tap Trust.
2. Enable **Keep Originals** in Settings → Apps → Photos on iPhone. Download
   iCloud-optimized originals to the phone first. See [format guidance](https://support.apple.com/en-us/116944).
3. Install the developer tools in [docs/BUILD.md](docs/BUILD.md).
4. Open PowerShell in this extracted project and run:

   ```powershell
   .\scripts\build.ps1
   .\artifacts\Desktop\Imt.Desktop.exe
   ```

5. Refresh devices → choose your iPhone → Scan media → select a test video →
   choose a destination → confirm Keep Originals → Transfer selected.
6. Complete [docs/HARDWARE-GATE.md](docs/HARDWARE-GATE.md). Keep copies on the
   iPhone throughout validation. This application never deletes source media.

The build script must succeed before the artifact paths in step 4 exist. It
does not silently install tools, Apple drivers or change execution policy.

For an installer **after a successful Windows build**, install Inno Setup 6 and run:

```powershell
.\scripts\build.ps1 -Installer
```

This produces an unsigned **USB Probe** installer, not a qualified production
release. Signing and clean-machine install/uninstall tests are still required.

## Portable desktop package

To distribute the app without an application installer, build a self-contained
portable package:

```powershell
.\scripts\build.ps1 -Portable
```

This creates a versioned archive such as `artifacts\iPhoneMediaTransfer-1.2.0-portable-win-x64.zip`.
Extract the entire folder on a Windows 11 x64 PC and run `Imt.Desktop.exe`.
The app includes its .NET runtime; do not copy only the EXE because the WPD
worker and runtime files beside it are required. Each target PC still needs
Apple Devices to provide the iPhone USB driver, and each iPhone must be
unlocked and trusted. See `PORTABLE-README.txt` inside the package.

## Implemented source

- Public WPD device discovery, media enumeration and read-only resource streams.
- Per-session PUID resolution, or conservative fresh source-path resolution.
- Process isolation, hung-read timeout, cancellation, worker cleanup on host exit.
- Serial buffered transfer with asynchronous pipe reads and disk writes.
- 64-bit lengths; `.partial` files; source metadata recheck; durable flush;
  verification before atomic move/replace; no automatic source deletion.
- Fast size/source checks, Standard sampled byte comparisons, Maximum SHA-256.
- Smart/skip/rename/replace/ask collision modes; indexed incremental imports.
- Transfer history shows per-file outcomes, locates existing copies, and retries unfinished files with the original destination and settings.
- **Export new from album** checks the selected album’s matches and copies new items into its named folder.
- **Albums** loads several Shortcut lists for the current session and shows matched, missing, and ambiguous records before export. The screen includes instructions in English and Arabic.
- Selecting a row shows a photo thumbnail or video poster when the iPhone supplies one over USB. **Play video** prepares an eligible file locally only when clicked. The toolbar includes format, sort, and reset controls, with date and size under **Advanced filters**.
- Storage preflight, reserve checks during large writes, FAT32 large-file rejection.
- Folder tokens and path confinement; possible same-stem companions co-located.
- Diagnostic WPF media table with recycling virtualization, filters, selection,
  sort, import-new, retry-incomplete, pause between files, cancellation and progress.
- Structured local logs without filenames or device identifiers; no network client.
- Windows build/publish scripts, UI smoke script, installer definition, CI template,
  portable native tests and managed reliability tests.

## Important limitations

- USB behavior varies with the iPhone, iOS version, Windows driver, and cable. See the release and hardware checks in `BUILD-STATUS.md`.
- True iOS albums/favorites, edit graphs and authoritative Live Photo relationships
  are not established. Source folders are not relabeled as iOS albums.
- The app copies exactly what iOS exposes; it cannot remotely confirm or change
  Keep Originals. Filename extensions are not proof of HEVC/H.264 or HDR.
- Pause takes effect **between files**. Interrupted files restart at byte zero.
- Concurrent device reads are intentionally fixed at one until benchmarked.
- Timestamp extraction returns reported source dates with unknown timezone.
  Windows capture/modified timestamps are **not rewritten** using a guessed zone.
- In-app video playback depends on Windows codec support. The temporary playback copy is limited to 512 MiB. Export larger or unsupported videos to play them in another Windows player.
- Media uses a searchable table with a preview pane. The album browser shows membership from imported Shortcut lists and the current USB scan.
- Smart metadata skip assumes files with unchanged size/write time and matching
  indexed identity have not been externally corrupted. Use full hash audits for
  stronger assurance. Unindexed collisions are compared or kept separately.
- A second-machine portable run and physical USB qualification remain open.

See the explicit [feature status](docs/FEATURE-STATUS.md),
[feasibility assessment](docs/FEASIBILITY.md),
[provisional ADR](docs/ADR-001.md), [QA plan](docs/QA.md), and
[test/benchmark results](benchmarks/RESULTS.md).

## Repository layout

| Path | Purpose |
|---|---|
| `iPhoneMediaTransfer.slnx` | Managed Visual Studio solution |
| `native/` | Windows SDK WPD worker and shared portable streaming tests |
| `src/MediaTransfer.Core/` | Domain, safe paths, verification and transfer orchestration |
| `src/MediaTransfer.Infrastructure/` | Worker process, SQLite, logging, storage and sleep request |
| `src/MediaTransfer.Cli/` | Device and hardware-gate CLI |
| `src/MediaTransfer.Desktop/` | Diagnostic WPF UI |
| `tests/MediaTransfer.Tests/` | Managed executable reliability/integration test suite |
| `scripts/` | Build, gate, smoke, metric capture and source validation |
| `installer/` | Inno Setup source and dependency guidance |
| `docs/`, `benchmarks/` | Evidence, qualification gates and outstanding work |

Runtime metadata lives in `%LOCALAPPDATA%\iPhoneMediaTransfer`. This includes
private names and source paths needed for backup. Technical logs omit these;
the backup database and explicit gate reports do not. No automatic uploads.
Other software syncing a user-selected destination operates independently.

## License

Project source is MIT-licensed. Apple/Windows components and bundled open-source
dependencies retain their respective licenses; see THIRD-PARTY-NOTICES.md.
