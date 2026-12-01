# ProcBeacon performance diagnostics

Explicit console-only diagnostics; not part of the application or its startup.
No additional NuGet dependencies. The standard scenarios never create a visible
window or an automation client, and do not manipulate the desktop.

```powershell
.\scripts\dotnet.ps1 build tools/ProcBeacon.Performance -c Release --artifacts-path .tools/phase12/build
.\.tools\dotnet\dotnet.exe .\.tools\phase12\build\bin\ProcBeacon.Performance\release\ProcBeacon.Performance.dll --scenario=pipeline --warmup=30 --seconds=120 --output=.tools/phase12/new-pipeline-run.json
```

| Scenario | Work performed |
| --- | --- |
| `idle` | Dispatcher and measurement overhead; no collectors or ViewModel |
| `app-collectors` | Real PortScanService/Windows collectors and the production PortMonitor; no ViewModel |
| `cli-collectors` | Real collectors, using the CLI's owner-per-PID correlation path; no text/JSON endpoint serialization |
| `pipeline` | Real application scan/monitor plus MainViewModel on its owning WPF dispatcher; no View, bindings, rendering or automation peers |
| `phase6-active` | Production collector composition including System, shared monitor at the application cadence, MainViewModel and numeric diagnostics |
| `phase6-paused` | Same composition and warmup, pause the diagnostic monitor, wait two seconds, then measure residual activity |

The historical collector and pipeline modes wait **2 seconds after completion**.
The two `phase6-*` modes use a one-second monitor interval and the current
two-second inspection cadence of `PortScanService`. They also report the first
snapshot, heap estimate, handles and threads. The P0 reader and session service
are disabled in this diagnostic host. See the [Phase 6 measurement protocol](../../docs/benchmarks.md).
Each run writes numeric aggregates and samples, never endpoint addresses, process
names/paths or native Issue messages. Existing output files are not overwritten.
Allocations and GC pauses are process-wide runtime totals; native allocations are
not included. Sampling/measurement queues contribute a small overhead, observable
with `idle`. Warm-up data are excluded from the measured samples. Boundary-crossing
scans are excluded from scan duration/count aggregates. Max concurrency includes
warm-up; cancellation counts are captured before the final orderly StopAsync.
Raw CPU peaks can include a short final sampling interval. For comparisons use
`CpuOneCorePeakAtLeast4SecondsPercent`, which excludes intervals shorter than 4 s;
it is null for the two-second idle smoke. Never treat either as an instantaneous peak.

These results do not stand in for a benchmark of the visible WPF application.
`cli-collectors` measures the real collector path in a persistent diagnostic process;
it does not include launching a new CLI process or serializing its complete output.

## Read-only UI Automation probe — explicit consent required

`uia-client` is a separate opt-in diagnostic client. Do not run it when desktop
automation/inspection has not been authorized. Its additional mandatory arguments
are `--allow-uia-read-only` and `--target=<ProcBeacon process ID>`.

It targets only that process's main window and matching descendants, reads Name
properties, and subscribes to structure/name events. It never invokes controls,
changes focus, injects input, scrolls, realizes virtualized items explicitly,
captures screenshots or saves UI text. Only counts/timings are written. It removes
its event handlers on exit. This probe can itself induce server-side automation
work; measure client and server independently and record this condition.

`scripts/Measure-ProcBeaconPerformance.ps1` independently samples a specified
process and actual machine busy time. It does not inspect windows or UI state.
The user must set/confirm visible/paused/minimized scenarios manually when desktop
control is disallowed. Runtime counters and traces are collected separately with
the local dotnet-counters/dotnet-trace tools. Keep all raw outputs under `.tools`.

`Summarize.ps1 -RawDirectory .tools/phase12 -OutputDirectory .tools/phase12/summary`
extracts the named runs used in the Phase 1.2 report without endpoint data. It
records exact sampler windows and aligns runtime counter rows to them. Counter
CSV timestamps have no offset: pass `-CounterTimeZoneId` for the exporter's Windows
time zone. Rate sums are only
approximate integrals of nominal one-second exports. Do not sum CPU rate values
and describe them as machine utilization. Raw traces, CSV and JSONL stay local;
only reviewed aggregates belong in validation documentation.

The authorized follow-up records `D-minimized`, `B-visible-pre-C`, two independent
`C-server-*` / `C-client-*` attachments and their `B-visible-post-C*` controls.
Process windows are emitted only after their planned duration. UIA windows also
require a successful completed probe JSON; presence of a partial sampler file is
insufficient. Separate subwindows are descriptive repetitions within one run;
the two probe processes are independent attachments. `AgentUiaProbeActive` refers
only to this diagnostic client, not every third-party accessibility client.
Regular process CPU peaks exclude intervals shorter than 4 seconds. Runtime
exports remain aligned to server windows; no client GC counters were collected.
The `uia-process-comparison.json`, `uia-runtime-comparison.json` and
`uia-probe-summary.json` outputs are compact publication subsets. Probe summaries
contain numeric query/event ranges and exit observations, never individual Name
values. An unavailable OS exit code is retained as null rather than inferred.
