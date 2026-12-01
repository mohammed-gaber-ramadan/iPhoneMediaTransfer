# USB feasibility assessment

Research date: 2026-09-09. **Documented feasibility is not hardware validation.**
This delivery is a preproduction, gate-stage implementation. No Windows machine,
Apple driver installation, or physical iPhone is attached to the build workspace.
The Windows binaries and USB behavior have not been compiled or executed here.

## Supported access path

Apple documents Windows Photos imports using a USB cable, Apple Devices, an
unlocked phone, and Trust/Allow. Full-resolution iCloud originals must first be
downloaded onto the phone [1]. Microsoft documents WPD device enumeration,
object properties, content enumeration, and read-only `IStream` resources [3–6].
Together these establish a reasonable **candidate** integration: consume the
phone's Windows-installed imaging/WPD driver, without issuing private Apple
commands. They do not constitute an Apple guarantee for a third-party WPD app
on every iOS/driver combination. The exact driver mapping and large-object
behavior must pass the enclosed Windows probe.

| Interface | Decision | Reason |
|---|---|---|
| Windows Portable Devices | Candidate selected | Public Microsoft COM API; discovers driver-exposed objects and streams. |
| PTP / MTP | Use through WPD only | WPD abstracts the driver/transport; do not assume iPhone exposes a general MTP filesystem. |
| Apple Devices / Apple Mobile Device Support | User-installed prerequisite path | Follow Apple's Windows setup; do not redistribute Apple drivers or call private DLL exports. |
| iTunes | Legacy dependency alternative only | Not required by the application itself; avoid mandating two Apple installation stacks. |
| Image Capture / PhotoKit | Not a Windows USB SDK | Apple-platform APIs/apps; no documented Windows remote PhotoKit library access found. |
| libimobiledevice | Excluded | Project documents reverse-engineered protocols [7]; incompatible with the requested documented-interface-only constraint. |
| Backup parsing, AFC, jailbreak, direct photo database access | Excluded | Outside the agreed access boundary. |

## Feature constraints and fallback

| Requirement | Evidence / limitation | Compliant behavior |
|---|---|---|
| True Photos albums, favorites, smart albums | No documented Windows USB Photos-library relationship API found; PhotoKit collections belong to Apple platforms [8]. Absence is a research finding, not proof that no device will expose collections. | Show accessible source folders and dates; never label DCIM folders as iOS albums. |
| HEIC / HEVC originals | iOS may convert during USB import; Apple says select Keep Originals [2]. | Setup confirmation required; copy returned bytes without codecs or recompression. App cannot read/change this iPhone setting through public WPD. |
| JPEG, PNG, MOV, MP4, DNG | Copy as opaque resources when the driver exposes them. ProRAW uses DNG; Apple documents Windows Photos import of original and edited ProRAW files [9]. | Preserve bytes and names where valid. Extensions do not prove codec. |
| Live Photos | Apple describes image and video files on Image Capture import [10]; Windows pairing is not guaranteed. | Conservative same-folder, same-stem photo/video companion selection; explicitly marked **possible companions**, not confirmed Live Photos. |
| Cinematic / Slo-Mo / edits / bursts | Apple's Cinematic edit workflows require processed clips and compatible Apple apps [11]. Full edit graphs, depth/focus resources, burst groups and timing instructions are not guaranteed over generic WPD. | Preserve all resources exposed as files; do not promise an Apple Photos library restore or editability. |
| EXIF, GPS, orientation, HDR, codec, frame rate | Embedded fields survive byte-for-byte copying; exposure as WPD properties varies. | Never rewrite embedded metadata. Absent properties display unknown. No codec purchases needed for copying. |
| File dates | WPD dates may be absent or floating dates without a timezone [5]. They are not necessarily capture timestamps. | Retain raw source dates in the local index. Do not silently invent UTC offsets or set capture dates from an import time. |
| Locked / Trust status | Access denial can have several causes; no reliable generic WPD distinction established. | Show "Access unavailable — unlock and check Trust"; do not fabricate a precise locked/trust state. |
| Missing driver vs unplugged phone | Empty WPD discovery cannot distinguish these alone. | Show both recovery possibilities, with Apple Devices setup guidance. |
| Byte-level resume | `IStream` exists, but successful seek and stable content across reconnect are device-dependent [6]. | Restart the interrupted file from byte zero; keep completed files and retry only incomplete work. |
| Persistent IDs | Session object IDs can change; WPD defines persistent IDs [4]. | Resolve PUID in each new session; if unavailable use a fresh path lookup and compare size/source dates before copying. |
| Storage / duration / dimensions | WPD defines optional properties [5,12,13]. | Report only observed values, never zero as a substitute for missing information. |
| USB throughput | Neither official source guarantees an import rate. | One stream per device; benchmark before adding parallel reads. No speedup claim over Explorer or Wi-Fi. |

## Hardware gate: OPEN

Run the supplied Windows probe and record actual results for discovery, scan,
size/date/type, original large-video copy, independent hash comparison, unplug
at 50%, reconnect/rescan/retry, and throughput against Explorer. A synthetic
10 GiB byte-counter test does not satisfy this gate. The architecture is
provisional until this evidence exists. The diagnostic WPF table is only a
gate-test UI; the full polished gallery is deliberately not presented as done.

## Sources

1. [Apple: transfer to Windows](https://support.apple.com/en-us/120267)
2. [Apple: HEIF/HEVC and Keep Originals](https://support.apple.com/en-us/116944)
3. [Microsoft: WPD overview](https://learn.microsoft.com/en-us/windows-hardware/drivers/portable/)
4. [Microsoft: persistent object identifiers](https://learn.microsoft.com/en-us/windows/win32/wpd_sdk/retrieving-an-object-identifier-from-a-persistent-unique-identifier)
5. [Microsoft: object properties](https://learn.microsoft.com/en-us/windows/win32/wpd_sdk/object-properties)
6. [Microsoft: resource streams](https://learn.microsoft.com/en-us/windows/win32/api/portabledeviceapi/nf-portabledeviceapi-iportabledeviceresources-getstream)
7. [libimobiledevice project](https://libimobiledevice.org/)
8. [Apple: PHAssetCollection](https://developer.apple.com/documentation/photos/phassetcollection)
9. [Apple: ProRAW](https://support.apple.com/en-ng/119916)
10. [Apple: Image Capture](https://support.apple.com/en-euro/guide/image-capture/welcome/mac)
11. [Apple: Cinematic import/editing](https://support.apple.com/en-gw/101995)
12. [Microsoft: media properties](https://learn.microsoft.com/en-us/previous-versions/windows/hardware/device-stage/drivers/ff597887(v=vs.85))
13. [Microsoft: device properties](https://learn.microsoft.com/en-us/windows/win32/wpd_sdk/device-properties)
14. [Microsoft: client access properties](https://learn.microsoft.com/en-us/windows/win32/wpd_sdk/client-properties)
15. [Microsoft: .NET lifecycle](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)

Sources are summarized, not reproduced. Device-specific conclusions are explicitly conditional.
