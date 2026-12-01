[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateRange(1, [int]::MaxValue)][int]$ProcessId,
    [Parameter(Mandatory)][string]$Scenario,
    [Parameter(Mandatory)][string]$OutputPath,
    [ValidateRange(0, 600)][int]$WarmupSeconds = 30,
    [ValidateRange(10, 3600)][int]$DurationSeconds = 120,
    [ValidateRange(1, 30)][int]$IntervalSeconds = 5
)

$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $OutputPath) { throw 'Output already exists; measurements are never overwritten.' }
$null = New-Item -ItemType Directory -Path (Split-Path -Parent ([IO.Path]::GetFullPath($OutputPath))) -Force
if (-not ('ProcBeaconPerformance.SystemClock' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
namespace ProcBeaconPerformance {
    public static class SystemClock {
        [StructLayout(LayoutKind.Sequential)] private struct FileTime { public uint Low, High; public ulong Value => ((ulong)High << 32) | Low; }
        [DllImport("kernel32.dll", ExactSpelling=true, SetLastError=true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);
        public static ulong[] Read() {
            if (!GetSystemTimes(out var idle, out var kernel, out var user)) throw new Win32Exception(Marshal.GetLastWin32Error());
            return new[] {idle.Value, kernel.Value, user.Value};
        }
    }
}
'@
}
$initialProcess = Get-Process -Id $ProcessId
try { $identity = $initialProcess.StartTime; $processName = $initialProcess.ProcessName }
finally { $initialProcess.Dispose() }
$logicalProcessors = [Environment]::ProcessorCount
$clock = [Diagnostics.Stopwatch]::StartNew()
$lastElapsed = 0.0
$lastCpu = $null
$lastMachine = $null
$lastProgress = -1
$totalDuration = $WarmupSeconds + $DurationSeconds

# No window inspection, SendInput, UI Automation, process state changes, or forced GC.
# GetSystemTimes measures actual machine busy time, separately from process CPU/N.
while ($true) {
    $target = Get-Process -Id $ProcessId
    try {
        if ($target.StartTime -ne $identity) { throw 'Target process identity changed.' }
        $elapsed = $clock.Elapsed.TotalSeconds
        $cpu = $target.CPU
        $machine = [ProcBeaconPerformance.SystemClock]::Read()
        $interval = $elapsed - $lastElapsed
        $processCpu = if ($null -ne $lastCpu) { 100 * ($cpu - $lastCpu) / $interval } else { $null }
        $machineCpu = $null
        if ($null -ne $lastMachine) {
            $machineTotal = [double]($machine[1] - $lastMachine[1]) + [double]($machine[2] - $lastMachine[2])
            if ($machineTotal -gt 0) { $machineCpu = 100 * (1 - [double]($machine[0] - $lastMachine[0]) / $machineTotal) }
        }
        [ordered]@{
            Scenario=$Scenario; Utc=[DateTimeOffset]::UtcNow.ToString('o'); ElapsedSeconds=$elapsed
            Measured=($elapsed -ge $WarmupSeconds); CpuSeconds=$cpu
            ProcessCpuOneCorePercent=$processCpu
            ProcessCpuMachineEquivalentPercent=if ($null -ne $processCpu) { $processCpu / $logicalProcessors } else { $null }
            MachineBusyPercent=$machineCpu; LogicalProcessors=$logicalProcessors
            WorkingSetBytes=$target.WorkingSet64; PrivateBytes=$target.PrivateMemorySize64
            Handles=$target.HandleCount; Threads=$target.Threads.Count
        } | ConvertTo-Json -Compress | Add-Content -LiteralPath $OutputPath -Encoding utf8
        $lastElapsed = $elapsed
        $lastCpu = $cpu
        $lastMachine = $machine
        $minute = [int][Math]::Floor($elapsed / 60)
        if ($minute -gt $lastProgress) {
            Write-Output ('{0}: elapsed {1:F0}s, process {2:F3}% machine-equivalent, machine busy {3:F2}%' -f $Scenario, $elapsed, ($processCpu / $logicalProcessors), $machineCpu)
            $lastProgress = $minute
        }
        if ($elapsed -ge $totalDuration) { break }
        $wait = [Math]::Max(1, [Math]::Min($IntervalSeconds * 1000, [Math]::Ceiling(($totalDuration - $elapsed) * 1000)))
    }
    finally { $target.Dispose() }
    Start-Sleep -Milliseconds $wait
}
[pscustomobject]@{Scenario=$Scenario; ProcessName=$processName; Completed=$true; WarmupSeconds=$WarmupSeconds; MeasuredSeconds=$elapsed-$WarmupSeconds; OutputPath=$OutputPath} | ConvertTo-Json
