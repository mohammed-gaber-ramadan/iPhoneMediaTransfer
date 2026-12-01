# QA and reliability qualification

The automated managed test runner is `tests/MediaTransfer.Tests`. It exercises
the actual Core transfer service and SQLite implementation using controllable
sources and volumes. It is authored but was not executed in this environment.

| Test area | Automated coverage | Hardware/manual gate |
|---|---|---|
| Streaming | Exact-byte copy; short/oversized source; failed worker completion | Real USB 100 MB, 1 GB, 5 GB, 10+ GB originals |
| Cancellation | Cancellation prevents finalization | Unplug at 50%, normal close, host kill, driver hang |
| Reconnect | Persistent key excludes session ID; incomplete journal recovery | Resolve new WPD object IDs and restart safely |
| Duplicates | Indexed skip, lost destination, unindexed equal bytes, same-size different bytes, skip/ask/replace safety | Import same mixed library twice; edited source between imports |
| Storage | Preflight, unknown-size rejection, FAT32 >4 GB rejection | Fill a separate test volume mid-copy; permission revocation; USB disk removal |
| Paths | Traversal, absolute patterns, reserved names, unsupported Album | Unicode/Arabic, long paths, case collisions, junction/reparse attempts |
| Metadata | Stable-key changes, unknown date fallback, bytes preserved | EXIF GPS/orientation, capture offset, DNG, HEVC/HDR, edited/Slo-Mo/Cinematic variants |
| Live Photo | Companion expansion scoped to folder; destination co-location | Actual embedded pairing, missing companion, same-name false matches |
| Verification | Full hash and sampled corruption | Independent Explorer original; interrupted finalization; bit corruption |
| Persistence | SQLite reopen, latest status, destination profiles | Crash before/after rename and before/after database commit |
| UI | Startup and required control lookup script | 50,000 assets, smooth scroll, selection, theme, Narrator, DPI, keyboard |

Use an isolated disposable destination volume for destructive disk-full tests;
do not fill the Windows system volume. Tests never ask to delete iPhone originals.

## Native executed tests

`stream_core_tests.cpp` tests the exact byte pump called by the Windows worker.
Lengths include 0, 1, 65,537, 4,294,967,297 and 10,737,418,240 bytes, using synthetic
read/write counters. Additional tests cover short EOF, excess data, invalid read
count, read exception, write exception, byte order and JSON control escaping.
Large counters do not allocate/write 10 GiB and are not performance benchmarks.

## Required release evidence

Retain exact source commit, dependency locks, compiler/SDK versions, automated
test logs, installer signature and clean-install results, hardware matrix,
benchmark raw samples and failure/retry logs. Reject production release while
any corruption, false duplicate skip, silent conversion, wrong-device selection
or uncontrolled overwrite defect remains open.
