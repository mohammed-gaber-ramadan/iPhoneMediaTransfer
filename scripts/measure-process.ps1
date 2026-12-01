[CmdletBinding()]
param([Parameter(Mandatory=$true)][int[]]$ProcessIds, [int]$Seconds = 600, [string]$OutFile = 'process-samples.csv')
$ErrorActionPreference = 'Stop'
$rows = [Collections.Generic.List[object]]::new()
$timer = [Diagnostics.Stopwatch]::StartNew()
while ($timer.Elapsed.TotalSeconds -lt $Seconds) {
    $live = @(Get-Process -Id $ProcessIds -ErrorAction SilentlyContinue)
    if ($live.Count -eq 0) { break }
    foreach ($p in $live) {
        $rows.Add([pscustomobject]@{ elapsed_seconds = $timer.Elapsed.TotalSeconds; process_id = $p.Id; process_name = $p.ProcessName; cpu_seconds = $p.TotalProcessorTime.TotalSeconds; working_set_bytes = $p.WorkingSet64; private_bytes = $p.PrivateMemorySize64 })
    }
    Start-Sleep -Milliseconds 500
}
$rows | Export-Csv -Path $OutFile -NoTypeInformation -Encoding UTF8
Write-Host 'CPU values are cumulative CPU seconds; calculate deltas across samples. Include both host and worker PIDs.'
