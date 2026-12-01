# Physical iPhone qualification — required before full product commitment

Status: NOT RUN. Owner: to be assigned on the user's Windows laptop.

## Prepare

Record Windows build, iOS version, iPhone model, installed Apple Devices version,
cable, port/hub, destination filesystem and SSD/HDD type. Install Apple Devices,
unlock iPhone, approve Trust, enable Keep Originals, and confirm originals are
locally downloaded. Close other importers. Use a direct data-capable cable.
Retain original files on the iPhone throughout testing.

## Discovery and catalog

```powershell
.\artifacts\Cli\Imt.Cli.exe devices
.\artifacts\Cli\Imt.Cli.exe watch
```

Verify connection/disconnection events, two connected devices, ambiguous device
selection, no phone, locked phone and untrusted computer. `watch` polls every
two seconds; the desktop polls every three seconds while idle. It is not a
claim of immediate hardware-event detection. WPD cannot reliably distinguish
all locked/trust/driver conditions; messages must acknowledge ambiguity.

```powershell
.\artifacts\Cli\Imt.Cli.exe scan --out catalog.jsonl
```

For more than one Apple device, provide the exact `--device` ID from discovery.
Confirm accessible image/video objects against Explorer. Confirm 64-bit size,
source dates when provided, filename, kind and optional duration/dimensions.
Null metadata must stay unknown. An empty scan is not proof of an empty library.
Inspect originals and edited photo/video variants if present. Check whether
any actual album relationships exist; never infer albums from DCIM structure.

On the validated 2026-09-09 iPhone connection, `Imt.WpdWorker.exe probe`
enumerated 8,569 objects and found no exposed album membership, references,
keywords, Hidden, Recents, or favorites. That result is device/driver specific;
the UI uses only All Media, Photos, Videos, date-derived Recent Media, and
clearly-labelled Source Folders for this provider.

## One large original video

Use a known multi-GB video name from the scan:

```powershell
.\scripts\usb-gate.ps1 -VideoName IMG_1234.MOV -Destination D:\iPhoneProbe -OriginalsConfirmed
```

The script gathers metadata and a full-checksum copy report. It deliberately
does not mark the hardware gate passed. Inspect the result and copy the same
resource separately with Explorer to a different test folder. Compare hashes:

```powershell
Get-FileHash 'D:\iPhoneProbe\Videos\2026\09 September\IMG_1234.MOV' -Algorithm SHA256
Get-FileHash 'D:\ExplorerReference\IMG_1234.MOV' -Algorithm SHA256
```

Use actual generated paths. Exact matching bytes establish agreement with the
independent importer, not access to an iPhone filesystem checksum. Verify codec,
duration, resolution, frame rate and HDR with a trusted local inspector or known
reference player. Different results may be iOS conversion or edited-resource
differences and must be investigated; never waive a mismatch.

## Interrupt / reconnect / crash

1. Start a large copy into a fresh destination. At roughly 50%, unplug the cable.
2. Confirm no incomplete file has the final media filename; errors are actionable.
3. Reconnect, unlock, scan again, choose **Retry incomplete** or CLI `retry`.
4. Confirm only pending/failed resources are retried, source object IDs are
   resolved afresh, and the large file restarts from zero.
5. Verify its final hash against the reference. Completed files stay intact.
6. Repeat with Cancel, normal app close, force termination of the host process,
   Windows sleep, phone locking, cable replacement and an inaccessible source.
7. After forced termination, inspect orphan `.imt-*.partial` files. They are never
   treated as complete and may be manually removed after all import processes
   are closed. The current build does not automatically scavenge crash leftovers.

## Gate pass criteria

All required checks must have observed evidence, exact OS/driver/device context,
reviewer name and date. Required: discovery; usable scan; correct 64-bit size and
source metadata; original multi-GB copy with independent comparison; reasonable
throughput; clean cancellation; unplug/reconnect and app-crash recovery; no
source deletion; no false duplicate skips. Set the numeric throughput criterion
against measured Explorer results on this laptop before accepting the gate.

If WPD fails to expose or read the phone reliably, stop the consumer UI phase.
Inspect the documented Windows imaging-driver route and Apple Devices setup.
Do not fall back to private Apple protocols or unlocked photo-database access.
Revise ADR-001 based on the measured failure, not an assumed workaround.

Gate reports contain private metadata. Nothing is uploaded automatically.
