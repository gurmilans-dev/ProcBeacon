[CmdletBinding()]
param(
    [string]$RawDirectory = '.tools/phase12',
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$CounterTimeZoneId = 'W. Europe Standard Time'
)
$ErrorActionPreference = 'Stop'
$null = New-Item -ItemType Directory -Path $OutputDirectory -Force

function Get-Range($Values) {
    $ordered = @($Values | Sort-Object)
    if ($ordered.Count -eq 0) { return $null }
    [ordered]@{Count=$ordered.Count; Min=$ordered[0]; Max=$ordered[-1]; Mean=($ordered | Measure-Object -Average).Average; P95=$ordered[[Math]::Ceiling($ordered.Count * .95) - 1]}
}

function Get-ProcessWindow([string]$File, [string]$Name, [double]$Start, [double]$End) {
    $records = @(Get-Content -LiteralPath (Join-Path $RawDirectory $File) | ForEach-Object { $_ | ConvertFrom-Json })
    $points = @($records | Where-Object { $_.ElapsedSeconds -ge $Start -and $_.ElapsedSeconds -le $End })
    if ($points.Count -lt 2) { throw "Not enough samples for $Name" }
    $first = $points[0]; $last = $points[-1]
    $duration = $last.ElapsedSeconds - $first.ElapsedSeconds
    $machineIntegral = 0.0
    for ($index = 1; $index -lt $points.Count; $index++) {
        $machineIntegral += $points[$index].MachineBusyPercent * ($points[$index].ElapsedSeconds - $points[$index - 1].ElapsedSeconds)
    }
    $regularCpu = @(for ($index = 1; $index -lt $points.Count; $index++) {
        if ($points[$index].ElapsedSeconds - $points[$index - 1].ElapsedSeconds -ge 4) { $points[$index].ProcessCpuMachineEquivalentPercent }
    })
    [ordered]@{
        Scenario=$Name; RawFile=$File
        StartUtc=([DateTimeOffset]$first.Utc).ToUniversalTime().ToString('o')
        EndUtc=([DateTimeOffset]$last.Utc).ToUniversalTime().ToString('o')
        DurationSeconds=$duration; Samples=$points.Count
        ProcessCpuOneCorePercent=100*($last.CpuSeconds-$first.CpuSeconds)/$duration
        ProcessCpuMachineEquivalentPercent=100*($last.CpuSeconds-$first.CpuSeconds)/$duration/$last.LogicalProcessors
        ProcessCpuMachineEquivalentPeakPercent=(Get-Range $points[1..($points.Count-1)].ProcessCpuMachineEquivalentPercent).Max
        ProcessCpuMachineEquivalentPeakAtLeast4SecondsPercent=(Get-Range $regularCpu).Max
        MachineBusyPercent=$machineIntegral/$duration
        MachineBusyPeakPercent=(Get-Range $points[1..($points.Count-1)].MachineBusyPercent).Max
        PrivateMiB=Get-Range @($points | ForEach-Object { $_.PrivateBytes/1MB })
        WorkingSetMiB=Get-Range @($points | ForEach-Object { $_.WorkingSetBytes/1MB })
        Handles=Get-Range $points.Handles; Threads=Get-Range $points.Threads
        Setup='UI state set/confirmed manually by the user; no desktop input or inspection by this sampler.'
    }
}

$windows = @()
$stabilityComplete = $false
if (Test-Path -LiteralPath (Join-Path $RawDirectory 'A-paused-1.jsonl')) { $windows += Get-ProcessWindow 'A-paused-1.jsonl' 'A-paused' 30 151 }
if (Test-Path -LiteralPath (Join-Path $RawDirectory 'B-active-1.jsonl')) {
    $windows += Get-ProcessWindow 'B-active-1.jsonl' 'B-active-repeat-1' 180 300
    $windows += Get-ProcessWindow 'B-active-1.jsonl' 'B-active-repeat-2' 300 421
}
if (Test-Path -LiteralPath (Join-Path $RawDirectory 'B-stability.jsonl')) {
    $last = Get-Content -LiteralPath (Join-Path $RawDirectory 'B-stability.jsonl') -Tail 1 | ConvertFrom-Json
    if ($last.ElapsedSeconds -ge 1445) { $stabilityComplete = $true; $windows += Get-ProcessWindow 'B-stability.jsonl' 'B-stability' 240 1446 }
}
$extraRuns = @(
    @('D-minimized.jsonl', 'D-minimized', 30, 240),
    @('B-visible-pre-C.jsonl', 'B-visible-pre-C', 60, 240),
    @('C-server-1.jsonl', 'C-server-1', 60, 240),
    @('C-client-1.jsonl', 'C-client-1', 60, 240),
    @('B-visible-post-C.jsonl', 'B-visible-post-C', 60, 240),
    @('C-server-2.jsonl', 'C-server-2', 30, 150),
    @('C-client-2.jsonl', 'C-client-2', 30, 150),
    @('B-visible-post-C2.jsonl', 'B-visible-post-C2', 30, 150)
)
foreach ($run in $extraRuns) {
    $path = Join-Path $RawDirectory $run[0]
    if (-not (Test-Path -LiteralPath $path)) { continue }
    $last = Get-Content -LiteralPath $path -Tail 1 | ConvertFrom-Json
    $start = [double]$run[2]; $end = $start + [double]$run[3]
    if ($last.ElapsedSeconds -lt $end) { continue } # Never publish an unfinished run as complete.
    if ($run[1] -like 'C-*') {
        $round = if ($run[1] -like '*-2') { 2 } else { 1 }
        $probeSeconds = if ($round -eq 2) { 210 } else { 330 }
        $probePath = Join-Path $RawDirectory "C-uia-probe-$round.json"
        if (-not (Test-Path -LiteralPath $probePath)) { continue }
        $probe = Get-Content -LiteralPath $probePath -Raw | ConvertFrom-Json
        if ($probe.Result -ne 0 -or $probe.DurationSeconds -lt $probeSeconds) { continue }
    }
    $windows += Get-ProcessWindow $run[0] $run[1] $start ($end + 1)
    $middle = $start + [double]$run[3] / 2
    $windows += Get-ProcessWindow $run[0] "$($run[1])-repeat-1" $start $middle
    $windows += Get-ProcessWindow $run[0] "$($run[1])-repeat-2" $middle ($end + 1)
    if ($run[1] -eq 'C-server-1') { $windows += Get-ProcessWindow $run[0] 'C-server-1-warmup-with-trace' 0 $start }
}
foreach ($window in $windows) {
    $window.AgentUiaProbeActive = $window.Scenario -like 'C-*'
    if ($window.Scenario -like 'C-client-*') { $window.Setup = 'Own diagnostic client after explicit consent, no visible UI or input. ProcBeacon visibility set manually by user.' }
}
$windows | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'process-scenarios.json') -Encoding utf8

$headless = foreach ($name in @('idle-smoke','idle-1','app-collectors-1','app-collectors-2','pipeline-1','pipeline-2','cli-collectors-1','cli-collectors-2')) {
    $path = Join-Path $RawDirectory "$name.json"
    if (Test-Path -LiteralPath $path) {
        $run = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
        $intervals = @(for ($index = 1; $index -lt $run.Samples.Count; $index++) {
            $duration = $run.Samples[$index].Elapsed - $run.Samples[$index - 1].Elapsed
            if ($duration -ge 4) { 100 * ($run.Samples[$index].CpuSeconds - $run.Samples[$index - 1].CpuSeconds) / $duration }
        })
        $peak = if ($intervals.Count -gt 0) { ($intervals | Measure-Object -Maximum).Maximum } else { $null }
        $run | Add-Member -NotePropertyName CpuOneCorePeakAtLeast4SecondsPercent -NotePropertyValue $peak -Force
        $run.PSObject.Properties.Remove('Samples')
        $run | Add-Member -NotePropertyName Run -NotePropertyValue $name
        $run
    }
}
$headless | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'headless-scenarios.json') -Encoding utf8

$runtime = foreach ($name in @('A-runtime-1','B-runtime-1','B-stability-runtime','D-runtime','B-pre-C-runtime','C-runtime-1','B-post-C-runtime','C-runtime-2','B-post-C2-runtime')) {
    if ($name -eq 'B-stability-runtime' -and -not $stabilityComplete) { continue }
    $requiredWindow = @{'D-runtime'='D-minimized'; 'B-pre-C-runtime'='B-visible-pre-C'; 'C-runtime-1'='C-server-1'; 'B-post-C-runtime'='B-visible-post-C'; 'C-runtime-2'='C-server-2'; 'B-post-C2-runtime'='B-visible-post-C2'}[$name]
    if ($requiredWindow -and $windows.Scenario -notcontains $requiredWindow) { continue }
    $path = Join-Path $RawDirectory "$name.csv"
    if (Test-Path -LiteralPath $path) {
        $series = Import-Csv -LiteralPath $path | Group-Object 'Counter Name'
        foreach ($counter in $series) {
            $values = @($counter.Group | ForEach-Object { [double]::Parse($_.'Mean/Increment', [Globalization.CultureInfo]::InvariantCulture) })
            [ordered]@{Run=$name; Counter=$counter.Name; Type=$counter.Group[0].'Counter Type'; Range=Get-Range $values; SumOfExportedValues=($values | Measure-Object -Sum).Sum; Note='Full export, including runtime-observer startup and warmup; Rate export period nominally 1s. Not a process CPU/machine CPU equivalence.'}
        }
    }
}
$runtime | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'runtime-counters.json') -Encoding utf8

# Counter CSV timestamps have no offset and use the exporter host's local time.
# Preserve that assumption explicitly, and align counters to each sampler window.
$counterZone = [TimeZoneInfo]::FindSystemTimeZoneById($CounterTimeZoneId)
$runtimeWindows = foreach ($window in $windows) {
    $counterFile = switch -Wildcard ($window.Scenario) {
        'A-*' { 'A-runtime-1.csv' }
        'B-active-*' { 'B-runtime-1.csv' }
        'B-stability' { 'B-stability-runtime.csv' }
        'D-minimized*' { 'D-runtime.csv' }
        'B-visible-pre-C*' { 'B-pre-C-runtime.csv' }
        'C-server-1*' { 'C-runtime-1.csv' }
        'B-visible-post-C2*' { 'B-post-C2-runtime.csv' }
        'B-visible-post-C' { 'B-post-C-runtime.csv' }
        'B-visible-post-C-repeat-*' { 'B-post-C-runtime.csv' }
        'C-server-2*' { 'C-runtime-2.csv' }
    }
    if (-not $counterFile) { continue } # The UIA client has no System.Runtime export.
    $path = Join-Path $RawDirectory $counterFile
    if (-not (Test-Path -LiteralPath $path)) { continue }
    $startUtc = ([DateTimeOffset]$window.StartUtc).UtcDateTime
    $endUtc = ([DateTimeOffset]$window.EndUtc).UtcDateTime
    $selected = @(Import-Csv -LiteralPath $path | Where-Object {
        $local = [DateTime]::ParseExact($_.Timestamp, 'MM/dd/yyyy HH:mm:ss', [Globalization.CultureInfo]::InvariantCulture)
        $stamp = [TimeZoneInfo]::ConvertTimeToUtc([DateTime]::SpecifyKind($local, [DateTimeKind]::Unspecified), $counterZone)
        $stamp -ge $startUtc -and $stamp -le $endUtc
    })
    foreach ($counter in ($selected | Group-Object 'Counter Name')) {
        $values = @($counter.Group | ForEach-Object { [double]::Parse($_.'Mean/Increment', [Globalization.CultureInfo]::InvariantCulture) })
        [ordered]@{
            Scenario=$window.Scenario; Counter=$counter.Name; ExportTimeZone=$CounterTimeZoneId
            Range=Get-Range $values; SumOfExportedValues=($values | Measure-Object -Sum).Sum
            Note='Rows aligned to sampler window; exported rates have nominal 1s periods. Sums are approximate integrals, not exact GC counts or elapsed time.'
        }
    }
}
$runtimeWindows | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'runtime-windows.json') -Encoding utf8

# Compact publication subset; detailed exports and samples stay local.
$comparisonNames = @('D-minimized','B-visible-pre-C','C-server-1','C-client-1','B-visible-post-C','C-server-2','C-client-2','B-visible-post-C2')
$windows | Where-Object { $_.Scenario -in $comparisonNames -or ($_.Scenario -match '-repeat-' -and $_.Scenario -notlike 'B-active-*') } |
    ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'uia-process-comparison.json') -Encoding utf8
$runtimeWindows | Where-Object { $_.Scenario -in $comparisonNames -and $_.Counter -match 'gc.heap.total_allocated|gc.collections|gc.pause.time|timer.count' } |
    ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'uia-runtime-comparison.json') -Encoding utf8
$probes = foreach ($round in @(1,2)) {
    $path = Join-Path $RawDirectory "C-uia-probe-$round.json"
    if (-not (Test-Path -LiteralPath $path)) { continue }
    $probe = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    $launchPath = Join-Path $RawDirectory "C-launch-$round.json"
    $exitPath = Join-Path $RawDirectory "C-exit-$round.json"
    $launch = if (Test-Path -LiteralPath $launchPath) { Get-Content -LiteralPath $launchPath -Raw | ConvertFrom-Json } else { $null }
    $exitObservation = if (Test-Path -LiteralPath $exitPath) { Get-Content -LiteralPath $exitPath -Raw | ConvertFrom-Json } else { $null }
    [ordered]@{
        Round=$round; ReadOnly=$probe.ReadOnly; SavedUiText=$probe.SavedUiText; Result=$probe.Result
        StartedUtc=$launch.ClientStartedUtc; DurationSeconds=$probe.DurationSeconds
        ExplicitUserConsent=$launch.ExplicitUserConsent; ClientExitObserved=$exitObservation.Exited; ClientOsExitCode=$exitObservation.ExitCode
        Queries=$probe.Queries.Count; QueriesPerSecond=$probe.Queries.Count/$probe.DurationSeconds
        Nodes=Get-Range $probe.Queries.Nodes; Reads=Get-Range $probe.Queries.Reads
        TotalPropertyReads=($probe.Queries.Reads | Measure-Object -Sum).Sum
        TotalUnavailable=($probe.Queries.Unavailable | Measure-Object -Sum).Sum
        QueryMs=Get-Range $probe.Queries.QueryMs
        StructureEvents=$probe.StructureEvents; PropertyEvents=$probe.PropertyEvents
        Note='Fresh FindAll plus individual current Name reads and subscriptions; 2s delay after each query. Events/nodes are not endpoint or applied-snapshot counts. Round 1 OS exit code unavailable; process exit observed separately.'
    }
}
$probes | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'uia-probe-summary.json') -Encoding utf8
