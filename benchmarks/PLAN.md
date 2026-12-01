# Reproducible transfer comparison

No USB performance claim is made until these measurements exist.

Compare LocalSend/Wi-Fi, Explorer/DCIM, Windows Photos import, and this USB app.
Use the **same source assets**, same destination SSD/volume, laptop power mode,
and iPhone settings. Record OS/iOS, all app versions, Apple device driver version,
cable/port/hub and Wi-Fi signal/band. Make originals locally available before
starting. Keep other transfers and scanners idle. Use unique empty destination
folders per run so duplicate behavior does not distort throughput.

Dataset: 100 MB video; 1 GB video; 5 GB video; 10+ GB video; 1,000 photos;
mixed 10 GB library. Exact source sizes, not nominal labels, determine rate.
Use an independently verified original resource; ensure that automatic conversion
does not make one method transfer a different representation.

Run each method three times, alternate order, and report median plus range.
Report discovery/scan time separately from copying. For the application run
Fast/Standard/Maximum separately: full local checksum rereading costs time.
Report **copy-only throughput** and **end-to-end elapsed including verification**.
MB/s = actual successful bytes / elapsed seconds / 1,000,000. GiB = 2^30 bytes.

Capture elapsed time, bytes, mean MB/s, host + worker CPU seconds and working set,
failure count, retry count, time spent interacting, and recovery behavior. Include
all relevant processes for Explorer/Photos/LocalSend; state what was monitored.
`scripts/measure-process.ps1` samples supplied PIDs every 500 ms. It does not
automatically attribute driver CPU or discover newly restarted worker PIDs.
Task Manager/WPR are useful independent checks when the worker lifetime is short.

Do not equate wire bytes including retries with successful unique bytes. App
progress reports distinguish wire bytes and completed work; per-job log totals
and the output files let the reviewer calculate the final result.

The desktop is intentionally serial. Do not expose a concurrency slider before
measuring one versus two independent WPD streams and checking corruption/error
rates. The current process-per-file design can add overhead for many small photos;
measure it before replacing it with persistent sessions.

Usability tasks: detect/trust, select one large video, select a month, select all
new media, recover after unplugging, find destination. Record time, clicks, confusing
messages and errors. No satisfaction score is prefilled.

Use `matrix.csv` to record actual results. Blank numeric cells mean **not run**.
