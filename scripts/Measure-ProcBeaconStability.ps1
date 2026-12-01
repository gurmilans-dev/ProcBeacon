[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateRange(1, [int]::MaxValue)][int]$ProcessId,
    [ValidateRange(1, 86400)][int]$DurationSeconds = 1200,
    [ValidateRange(1, 60)][int]$IntervalSeconds = 5,
    [string]$OutputPath = (Join-Path $PSScriptRoot '../.tools/stability/process-samples.jsonl')
)

$ErrorActionPreference = 'Stop'
$target = Get-Process -Id $ProcessId
if ($target.ProcessName -ne 'ProcBeacon.App') { throw 'The selected process is not ProcBeacon.App.' }
if (Test-Path -LiteralPath $OutputPath) { throw 'Choose a new output path; existing measurements are preserved.' }
$parent = Split-Path -Parent ([IO.Path]::GetFullPath($OutputPath))
New-Item -ItemType Directory -Path $parent -Force | Out-Null
$logicalProcessors = [Environment]::ProcessorCount
$initialStartTime = $target.StartTime
$lastCpu = $target.CPU
$target.Dispose()
$lastElapsed = 0.0
$clock = [Diagnostics.Stopwatch]::StartNew()
$nextProgress = 60
$samples = 0

# Read-only process counters. This script does not manipulate windows, start/stop
# ProcBeacon, force GC, or change polling. Keep raw samples outside source control.
while ($true) {
    $target = Get-Process -Id $ProcessId
    try {
        if ($target.StartTime -ne $initialStartTime) { throw 'Process identity changed during measurement.' }
        $elapsed = $clock.Elapsed.TotalSeconds
        $cpu = $target.CPU
        $delta = $elapsed - $lastElapsed
        $oneCorePercent = if ($samples -gt 0 -and $delta -gt 0) { 100 * ($cpu - $lastCpu) / $delta } else { $null }
        [ordered]@{
            Utc = [DateTimeOffset]::UtcNow.ToString('o')
            ElapsedSeconds = [Math]::Round($elapsed, 3)
            CpuSeconds = $cpu
            CpuPercentOneCore = $oneCorePercent
            CpuPercentMachine = if ($null -ne $oneCorePercent) { $oneCorePercent / $logicalProcessors } else { $null }
            LogicalProcessors = $logicalProcessors
            WorkingSetBytes = $target.WorkingSet64
            PrivateBytes = $target.PrivateMemorySize64
            Handles = $target.HandleCount
            Threads = $target.Threads.Count
            Responding = $target.Responding
        } | ConvertTo-Json -Compress | Add-Content -LiteralPath $OutputPath -Encoding utf8
        $samples++
        $lastCpu = $cpu
        $lastElapsed = $elapsed
        if ($elapsed -ge $nextProgress) {
            Write-Output ('Elapsed {0:F0}s; private {1:F1} MiB; CPU {2:F2}% of one core' -f $elapsed, ($target.PrivateMemorySize64 / 1MB), $oneCorePercent)
            $nextProgress += 60
        }
        if ($elapsed -ge $DurationSeconds) { break }
        $waitMilliseconds = [Math]::Max(1, [Math]::Min($IntervalSeconds * 1000, [Math]::Ceiling(($DurationSeconds - $elapsed) * 1000)))
        Start-Sleep -Milliseconds $waitMilliseconds
    }
    finally { $target.Dispose() }
}
[pscustomobject]@{Completed=$true; ElapsedSeconds=$elapsed; Samples=$samples; OutputPath=$OutputPath} | ConvertTo-Json
