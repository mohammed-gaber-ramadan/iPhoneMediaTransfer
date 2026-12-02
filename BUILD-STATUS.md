# Build and hardware status

Updated: 2026-12-02 (Windows 11 validation machine)

## Version 1.2.0 portable release

Version 1.2.0 adds an Albums screen for several Shortcut lists, match diagnostics, a bilingual Shortcut guide, and a dedicated album export that uses the existing verified copy workflow. Lists are loaded for the current session. The media table adds automatic device thumbnails and video posters, on-demand playback, and grouped format, sort, reset, and advanced filter controls.

- The Windows Release build passed with zero warnings and zero errors on .NET SDK 10.0.401.
- All 47 managed tests passed. New cases cover matched, missing, ambiguous, duplicate, and competing imported-media records.
- The updated Windows USB worker built with the Windows SDK 26100. Native streaming tests passed (1/1) and source checks passed (10/10).
- The Windows UI smoke test passed for the toolbar, advanced filters, preview panel, Albums screen, bilingual guide entry, and transfer history. A separate Albums test exercised multiple imports, filters, counts, right-to-left Arabic, and Browse and Export routing with simulated data.
- All eight isolated preview checks passed, including photo and video poster decoding, stale selection cancellation, no full-file read on selection, on-demand Windows playback of a synthetic AVI, temporary file cleanup, and the 512 MiB playback limit.
- The updated worker completed discovery and found zero Apple mobile devices on this Windows session. Physical previews, album exports, USB recovery, multi-gigabyte transfer, and a second-machine run remain open.

The owner approved the Windows 11 x64 portable release on 2026-12-02. The release archive is `iPhoneMediaTransfer-1.2.0-portable-win-x64.zip`, with an adjacent SHA-256 checksum. Its application and runtime were verified in the extracted candidate.

## Version 1.1.5 portable release

The owner approved the Windows 11 x64 portable release on 2026-12-01. The release archive is `iPhoneMediaTransfer-1.1.5-portable-win-x64.zip`, with an adjacent SHA-256 checksum. The executable and runtime come from the tested candidate. Earlier release files were retained.

- **Album export.** Export new from album uses the imported album matches and the album folder as its backup scope. A file previously copied to another album can be copied into this one. Intentional duplicates follow the selected setting.
- **Transfer results.** The desktop shows copied, already copied, skipped by settings, and failed totals. History explains the result for each file and can locate a saved copy in File Explorer.
- **Transfer history.** New jobs persist their selection, device, destination and settings. Retry processes failed and interrupted files using the original job settings after the original iPhone has been scanned. Earlier raw reports remain available in Diagnostics.
- **Release solution build passed** with .NET SDK 10.0.401, zero warnings and zero errors. Dependency restore used the local cache.
- **Managed tests passed** (44/44). Regression coverage includes album-specific duplicate detection, an album named Videos, intentional duplicates across partial attempts, outcome reasons and saved settings across simulated interruption and retry.
- **Native streaming tests passed** (1/1, existing Release worker). Source checks passed (8/8).
- **Windows desktop smoke passed** on the self-contained x64 candidate. Verified maximized startup, date and selection controls, separate status totals, and opening and closing Transfer history. The isolated history test also exercised loading saved results, filtering, and retry routing. A WPF thread access exception found in the first isolated test was corrected and the test passed on retry.
- Physical iPhone transfers, USB disconnect and reconnect, and a separate clean-machine run were outside these candidate checks. Earlier evidence below applies to its recorded build.

## Version 1.1.4 release record

Version 1.1.4 corrected row checkbox persistence, date-value alignment, exact Browse-folder selection, and transfer-status presentation. The user approved publication on 2026-09-27. The release archive was named `iPhoneMediaTransfer-1.1.4-portable-win-x64.zip` and a SHA-256 sidecar was recorded.

### Software validation

- Release solution build: **PASS**, zero warnings and zero errors with .NET SDK 10.0.401.
- Managed reliability suite: **PASS**, 40 executed tests. Coverage includes verified copies, automatic transient-device retry, album-folder creation, drive-root destination safety, interruption safety, collision handling, intentional duplicate copies in both copy and skip modes, album-manifest parsing and matching, repeated manifest records, duplicate WPD objects, imported-media fallbacks, destination selection, and photo/video-only enforcement.
- Native worker: **PASS**, MSVC Release build and CTest portable stream suite (1/1).
- Source validation: **PASS**, all seven XML/XAML/SQLite/safety checks.
- Desktop UI smoke test: **PASS**. The self-contained app opened maximized, exposed the reorganized filters, verified the inner text of both date controls is vertically centered, used the standard Photos/Videos folder pattern, enabled intentional duplicate copying by default, and retained manifest and collection controls. This is a startup and control-state test, not a connected-device usability test.
- Portable publication: **PASS**. Self-contained Desktop and CLI folders were rebuilt with the native USB worker, the release executable reports version 1.1.4, and the portable archive was created after explicit approval.

### Product behavior in that update

- Clicking a row checkbox now changes that row selection exactly once, so the check remains visible and selections stay independent.
- Date values and placeholders are centered horizontally and vertically inside both date controls.
- Browse starts at the current destination and preserves the exact folder returned by the Windows folder picker, including a drive root.
- Transfer status uses a dedicated card with a clear heading, multiline file/progress details, and separate `Copied`, `Skipped`, and `Failed` lines during transfer, recovery, cancellation, and completion.
- Importing a manifest from the default `D:\` destination now accepts the drive root correctly and creates its album-named folder beneath it.
- Manifest parsing, match display, and selection are completed before destination-folder preparation. A folder preparation problem is reported separately and no longer disables an otherwise valid album list.
- Transfer failures caused by temporary iPhone stream refusal are automatically kept separate from completed files, followed by a wait, fresh USB rescan, and up to two recovery passes. The final report merges every pass, so the user does not need to press Retry repeatedly for transient failures.
- Date labels are centered, the placeholder/value inside each DatePicker is vertically centered, and date, search, minimum-size, dropdown, and filter-action controls use aligned 40-pixel input heights.
- The connected-device dropdown displays the iPhone name instead of the internal `DeviceInfo` representation.
- The application uses a vertically scrollable layout. Expanding Step 3 increases the page height and cannot cover Step 2.
- Date, size, media-type, and action filters have complete labeled rows and remain visible at the supported minimum window size.
- The startup destination is always `D:\`. A previously saved folder does not replace that startup default.
- Standard Photos/Videos date folders are the only transfer organization. The layout-switch buttons and editable folder-pattern control were removed.
- Importing a valid album list automatically selects every currently matched result. Row and header checkboxes remain interactive, and `Select all shown` remains available.
- Intentional duplicate iPhone media can be copied as separate files. Each distinct USB object is retained and receives a collision-safe destination name when necessary.
- A transfer option lets the user skip duplicate media copies. In skip mode, the app selects one deterministic copy for objects with matching filename and metadata.
- Repeated album-manifest lines are accepted and reported. They can produce separate matched files when the phone exposes distinct duplicate objects and the copy-duplicates option is enabled.
- The desktop window starts maximized with normal Windows minimize, restore, and close controls.
- Dropdowns use a consistent styled control with clearer focus, selection, disabled, and arrow states.
- Media filters are grouped and labeled. The size input is labeled `Minimum size (MB)`, `Videos over 1 GB` applies a 1000 MB video filter, and `Clear filters` restores the full scanned view.
- Standard Photos/Videos date folders are the default on every launch. The source-folder layout remains available as an explicit alternative, and source folders are described as Windows USB storage folders rather than iPhone albums.
- If no iPhone is detected, the app reports whether Apple device support could be detected and provides an `Apple device help` action. It opens Apple's official Windows guidance at https://support.apple.com/en-us/120267 and never installs software automatically.
- Existing All Media, Photos, Videos, Recent Media, Source Folders, album manifests, selection checkboxes, verification, retry, progress, reports, and local-only behavior remain available.

## Manifest investigation

The supplied `بطولة إسكندرية تايكواندو احمد سبتمبر٢٠٢٦ .imt-album.txt` is valid UTF-8 and uses the supported V1 structure. It has 13 record lines: 12 unique album records and one repeated `IMG_0219 |2026-09-26T18:45:42` record. The earlier parser rejected that repeated line.

The revised parser preserves and reports the repeated record. Automated tests verify that two distinct USB objects with matching logical metadata produce two collision-safe output files in copy mode and one deterministic output file in skip mode. The manifest matcher is also tested in both modes.

## Connected-device evidence

Observations on 2026-09-27 through the public Windows Portable Devices interface:

- Device discovery: **PASS**, one `Apple iPhone` from `Apple Inc.` was detected.
- Media enumeration: **PASS**, a fresh read-only scan completed with 202 USB resources. The desktop app retained 182 transferable resources: 169 photos and 13 videos. The other 20 WPD resources were sidecars and are excluded from the desktop list and transfer selection.
- Non-media exclusion: **PASS**, the desktop app filters the WPD enumeration to photos and videos only.
- Device version: **NOT AVAILABLE**. Windows WPD did not expose the iOS version, so the application does not invent or display one. The user reports that this phone runs iOS 27.
- Updated manifest match: **PASS**. The 13-line manifest resolved to 13 transfer files in copy-duplicates mode and 12 transfer files in skip-duplicates mode. All 12 unique album records matched. Both `IMG_0219.JPG` objects were observed with distinct persistent IDs and source folders.
- Verified copy: **PASS**, `TLUP7618.JPG` (75,462 bytes) copied from the connected iPhone to a temporary workspace destination using Maximum verification and completed successfully.
- Source safety: **PASS**, validation used read-only device enumeration/streaming and did not delete or modify iPhone media.

Final connected-device duplicate-copy check: **STREAM READ FAILED**. The app selected both real `IMG_0219.JPG` objects and attempted Maximum verification twice. Windows refused both object streams with `DeviceReadFailedReconnectAndRescan` before returning any bytes. No final media file was created. This verifies real-device discovery and selection of both duplicate objects, but it does not qualify their transfer. The automated duplicate transfer and manifest tests passed.

User transfer report investigation: **CONFIRMED TRANSIENT/PERSISTENT DEVICE STREAM REFUSAL**. The first 13-file album transfer copied 2 videos and reported 11 device-read failures. A later manual retry copied 6 more files and left 5 photos (`IMG_0210.JPG`, both `IMG_0219.JPG` objects, `IMG_0221.JPG`, and `IMG_0223.JPG`) unavailable. Every remaining failure occurred before byte 1 with `DeviceReadFailedReconnectAndRescan`; the destination album folder was already correct. A direct read-only worker probe returned `SourceShortRead` for a photo and a Windows `OpenStream` read fault for a video at that moment. Automatic delayed rescans and recovery passes remain enabled, but no successful hardware result is claimed for those five originals while Windows/iPhone refuses their streams.

Album import regression investigation: **FIXED AND TESTED**. The application log recorded `manifest_failed` with `DestinationEscapesRoot` after successfully scanning 182 media items. The cause was a doubled separator when validating a destination that was exactly a drive root such as `D:\`. The path check now accepts a child of a drive root, a dedicated regression test passes, and folder preparation can no longer overwrite the manifest parsing result. The supplied manifest had already passed parsing before this destination error; no connected-device transfer result is inferred from this software correction.

## Remaining hardware gate

The hardware qualification gate remains **OPEN** for a connected-device copy of both intentional duplicate objects, physical disconnect/reconnect during transfer, a selected original multi-gigabyte video with Maximum verification, and a clean-machine portable run. No result is claimed for those scenarios.
