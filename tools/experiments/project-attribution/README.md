# E1 / E1.1 — Windows project attribution experiment

Isolated CLI; not part of ProcBeacon.sln or the shipped application. Scope
authorized on 2026-11-16: only controlled test children, ordinary privileges,
no desktop, process-user scan, launch feature, forced termination or CPU profiling.

## E1.1 criteria fixed before corrected native execution

- Ten repetitions of five controlled Node children: absolute script, local tool,
  coherent project/service evidence, relative script, missing/denied context.
- The first three must be Inferred when identity and paths are valid; the last
  two Unknown. Native failure is recorded, never replaced by a synthetic PASS.
- PID + native creation remain exact identity before/after the same WMI query,
  against the creation handle ground truth. Informational WMI matching uses
  equality after UTC microsecond truncation, with explicit Exact or
  SameUtcMicrosecond diagnostics. A missing/invalid value, different bucket,
  changed native identity or exited process fails. No absolute-delta tolerance.
  This rule is never used for process actions or manual identity bindings.
- Zero false automatic attributions in the defined cases, including nested roots,
  contradictions, same filename, synthetic PID reuse and invalid parent identity.
- Manual Confirmed means explicit assignment of that exact validated incarnation;
  it does not confer process ownership or authorize an OS operation.
- Canary arguments must never appear in public evidence, console, report or
  persisted exception text. Only relative allowlisted fixture evidence is emitted.
- Rules are reused on service restart, manual process bindings are not inherited.
- Cleanup is cooperative via child stdin. No Process.Kill, TerminateProcess or
  shell/task runner. Exiting children are never replaced with an arbitrary PID.
- Separate real Windows observations from injected failures/synthetic identity
  cases. No claim of real access-denied/PPL coverage from a fake provider.
- Product thresholds from the E1.1 request: at least 70% supported recognition,
  80% after restart, zero false attributions and all operational invariants.
  Below coverage thresholds: PIVOT, with no automatic E1.2. Unsafe result: NO-GO.

## Run from the repository root

```powershell
.\scripts\dotnet.ps1 build tools/experiments/project-attribution/ProcBeacon.AttributionExperiment.csproj -c Release --artifacts-path .tools/e1/build
.\scripts\dotnet.ps1 test tools/experiments/project-attribution/tests/ProcBeacon.AttributionExperiment.Tests.csproj -c Release --artifacts-path .tools/e1/build
.\scripts\dotnet.ps1 .tools/e1/build/bin/ProcBeacon.AttributionExperiment/release/ProcBeacon.AttributionExperiment.dll --node (Get-Command node).Source --repeat 10 --output .tools/e1/results.json
```

The Node executable must be an explicitly selected absolute `node.exe` path. The
CLI accepts no arbitrary-PID or arbitrary-script option. Generated scripts and
configuration stay under ignored `.tools/e1/fixtures`; output must stay under
`.tools/e1`. No fixture directory is recursively deleted. `--repeat` accepts 1–10.

Exit code zero means the experiment completed and wrote a sanitized report;
**the report's Decision determines feasibility**, not the exit code. Exceptions
emit type only, never message/stack/argv. In-memory strings are not guaranteed
to be zeroized. The WMI timeout is not a guaranteed hard wall-clock cancellation.

Core/Windows are project references solely to reuse the PID-filtered process
collector and identity model. `System.Management` 10.0.15 is confined to this
experiment. The solution, production dependencies, collectors and WPF are unchanged.
The new query-only P/Invoke lease is needed to compare native creation on the
same object before/after WMI and to confirm cooperative fixture exit.

Historical E1 produced 4/30 supported cases and 2/10 after restart. The corrected E1.1 fixture campaign produced 30/30 supported and 10/10 after restart, with zero false automatic attributions in that experimental profile. These figures describe historical fixtures. Run the tests on the candidate before relying on its behavior.
