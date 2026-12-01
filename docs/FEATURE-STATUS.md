# Delivery status and remaining implementation

**Implemented** below means source exists. It does not mean Windows execution
was validated. The only executed native tests cover the portable streaming
component; see benchmarks/RESULTS.md.

| Requested capability | This delivery | Remaining work |
|---|---|---|
| Research and ADR | Complete documents; architecture provisional | Qualify actual Windows/iPhone combination |
| Automatic detection / reconnect / multiple devices | Polling discovery, explicit selection, fresh scan | Hardware event notifications and immediate status changes |
| Locked / trust / driver diagnostics | Honest combined guidance | SetupAPI evidence for driver-specific diagnosis |
| Device storage information | Not implemented | Query and validate optional storage objects |
| Actual media enumeration | Native WPD source implemented | Run on iPhone and compare Explorer |
| Large-video copy | Engine + worker implemented | USB and real disk reliability qualification |
| Photo/video/original-file support | Opaque resource copying; no encoding | Verify every requested format/device export variant |
| Albums / favorites | Probed on the connected iPhone: public WPD exposes no true album metadata, membership references, keywords, Hidden, Recents or favorites | All Media, Photos, Videos, date-derived Recent Media and explicitly-labelled Source Folders; future provider remains conditional on public supported metadata |
| Browsing and selection | Virtualized table, date/type/size/name filtering, collection fallbacks, Source Folders, column sorting, Ctrl/Shift, select matching | True-album browsing only if a compliant provider supplies verified collection membership; thumbnail gallery, separate year/month/day groups, visible-viewport selection |
| Source metadata | Name, size, source dates, optional duration/dimensions | EXIF/QuickTime extraction and time-zone-aware timestamps |
| Live Photos | Possible companion expansion, co-located destination folder | Confirm pairing using embedded asset identifiers; gallery indicator |
| Transfer speed/progress | Per-file/overall bytes, MB/s, average, ETA, counts | Qualification of metric accuracy and UI refinements |
| Pause/cancel | Cancel within streaming, pause between files | True in-file pause only after device support testing |
| Reconnect recovery | Rescan + manual retry incomplete, byte-zero restart | Automatic reconnect orchestration |
| Parallel transfer | Fixed serial | Only expose concurrency after benchmark benefit is proven |
| Smart duplicates | Indexed identity/metadata skip; full comparison for unindexed equal-size collisions | Separate backup integrity audit UI; stronger identity beyond WPD |
| Incremental backup | SQLite index, Import new | Large-library lookup batching and verified performance |
| Folder tokens | Year, Month, MonthName, Day, MediaType, DeviceName, SourceFolder | Album token remains unavailable until a compliant provider supplies true album membership; destination profiles UI |
| File safety | Partial files, verify, atomic move/replace, free-space preflight/reserve, FAT32 check | Crash-partial housekeeping and fault-injection qualification |
| Verification | Fast, sampled Standard, full SHA-256 Maximum | Independent iPhone/Explorer evidence |
| History | SQLite journal, CLI reports, last-transfer JSON, retry incomplete | Full browse/open/details history UI and job metrics schema |
| Logs/privacy | Local structured logs, no network client or telemetry | Release privacy audit and UI wording review |
| Settings | Destination, pattern, duplicate/verify modes saved; format confirmation per session | Full seven-category settings UI, auto import, profiles, cache settings |
| Sleep | Windows system-required power request implemented | Sleep/modern standby/phone sleep qualification |
| Windows UI polish | Diagnostic WPF UI only | Deferred by requested hardware-first gate |
| NAS | Explicitly rejected | Network atomicity, quotas and reconnect testing |
| Tests | 12 portable tests run; managed and UI suites authored | Run all Windows and hardware scenarios |
| Benchmarks | Plan, CSV matrix, collection scripts | All four transfer-method measurements |
| Installer | Inno Setup definition/build integration | Compile, run, sign, clean-machine/upgrade qualification |
| Release EXE | Not produced | Windows build environment required |

## Requested phases

Phases 1–2 have documents. Phases 3–5 have source and a reproducible gate procedure
but **no hardware pass**. Reusable foundations for phases 6, 8 and 10, and a
diagnostic UI, are implemented to make the gate concrete. Production architecture
commitment, full gallery/polish, complete metadata handling, benchmark conclusions
and release packaging remain pending the gate. No completed-phase claim is made
for Windows execution, physical device integration or production quality.

## Highest-priority follow-up after gate

1. Resolve observed driver/cable/iOS defects and lock a supported test matrix.
2. Benchmark worker-pipe overhead; compare serial versus measured parallel reads.
3. Add a genuinely virtualized thumbnail gallery with bounded lazy cache and
   decoder fallbacks; test 50,000 assets, keyboard access, Narrator, high DPI.
4. Parse local EXIF/QuickTime without rewriting bytes; preserve timezone offsets,
   identify Live Photo photo/video pairs where available.
5. Build history/settings/profile UX and automatic import as explicit opt-in.
6. Complete crash/fault/space tests, reproducible dependency locks, installer
   qualification and trusted signing before removing the validation-build label.
