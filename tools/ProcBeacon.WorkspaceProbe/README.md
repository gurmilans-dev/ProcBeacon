# P0/P1/P2 controlled workspace validation

Phase 6 output includes the number and elapsed time of existing calls to the
native P0 reader. The instrumented wrapper delegates each read exactly once and
reports only aggregates.

B10 reran the complete controlled `--p2` campaign on the final App assembly,
including P0/P1 and session/output navigation. The fixture now explicitly opens
the Session tab and settles layout before inspecting its Output control; it no
longer assumes the retired combined Tasks/Sessions presentation. Report dates
come from the run, and bounded waits identify their stage without output/argv.
No production P2 policy or timeout was changed.
Use an explicitly selected physical `node.exe` path for `--p2`; a path below
an fnm junction is conservatively rejected by the production launch guard.
The tool does not resolve that path automatically or weaken the guard.

B9 migration: navigation now reaches the Ports inspector directly, through
`Main.PortDiagnostics`; there is no transitional Developer Tools page. The P0/P1/P2
fixture logic and native action scope below are unchanged. B9 rebuilt Debug and
Release; it did not rerun this tool's complete native campaign.

Validation tool, outside ProcBeacon.sln. Uses the production registry, Node
context reader, coordinator, ViewModels and real WPF XAML. Creates only its own
harmless Node scripts and IPv4 loopback listeners under ignored `.tools/p0`.
No user process scan, project commands or elevation. Default/P1 modes do not
force termination; P2 explicitly force-terminates only its own managed fixture root.

From the repository root:

```powershell
.\scripts\dotnet.ps1 build tools/ProcBeacon.WorkspaceProbe/ProcBeacon.WorkspaceProbe.csproj -c Release --artifacts-path .tools/p0/build
.\scripts\dotnet.ps1 .tools/p0/build/bin/ProcBeacon.WorkspaceProbe/release/ProcBeacon.WorkspaceProbe.dll --node (Get-Command node).Source
```

Default mode reads only the controlled child PIDs through the existing process
collector and PID-filtered native endpoint tables, then exercises the shipping
context reader and UI pipeline. The plain WPF Application never calls Show or
EnsureHandle; screenshots are software renders, not desktop evidence.
Three absolute entries infer two projects/two monorepo services, one relative
entry stays Unknown and one eval-mode child stays Unknown. The last is a real
unsupported metadata profile, **not** an OS access-denied test. Two explicit
assignments, endpoint navigation, CPU after two readings and supported/manual
restarts are checked. Children exit through stdin; the original native process
handle must signal before cleanup is reported. Public JSON contains only fixture
aliases, relative evidence, states and checks. No raw argv or absolute paths.
`last-native-output.txt` points to the private result directory. Never commit
that directory, registry, PNGs or raw test logs.

P1 adds `--p1` (build with `--artifacts-path .tools/p1/build`). It runs the same
P0 regression plus the production Port Conflict Inspector, P0 workspace join,
navigation, an explicit TCP attempt and an HTTP attempt against the TCP-only
fixture. Case A restarts on the same port with a new native identity; case D
restarts on a new port. Timeline observations and any incompleteness remain
explicit. Output and the result pointer are under ignored `.tools/p1`. This is
still software rendering without desktop access, not a human UI test.

P2 adds `--p2` (build with `--artifacts-path .tools/p2/build`). It includes P0/P1
regressions (seven controlled Node children including replacements), plus two
native Node HTTP fixture roots launched through the production managed service
and ViewModel. It checks exact native identity, both output streams, task registry
reopen, process/port/workspace/P1 navigation, active close refusal, force of only
one own root while the other remains active, natural exit of the latter and a
fresh service without reattachment. The consent provider approves only those
fixture definitions/identities; this is not evidence of human dialog interaction.
One owned root is deliberately terminated; zero user processes are terminated.
The Windows test suite separately verifies a child surviving force of its parent.
All other children exit cooperatively; `CooperativeCleanup` in JSON describes the
seven P0 regression children, not the forcibly terminated managed root.
P2 updates the report counters for nine children and one controlled force action.
UI output/session binding checks and software renders remain offscreen, without
Show/EnsureHandle, desktop UIA, mouse or keys. Private results/pointer are under
ignored `.tools/p2`; task output and fixture registries must not be committed.

```powershell
.\scripts\dotnet.ps1 build tools/ProcBeacon.WorkspaceProbe/ProcBeacon.WorkspaceProbe.csproj -c Release --artifacts-path .tools/p2/build
.\scripts\dotnet.ps1 .tools/p2/build/bin/ProcBeacon.WorkspaceProbe/release/ProcBeacon.WorkspaceProbe.dll --node 'C:\Program Files\nodejs\node.exe' --p2
```

For an optional manual demo, add `--demo`. It prints only its own fixture roots,
PIDs and loopback ports, holds the five children until Enter (or their ten-minute
safety deadline), and leaves the real ProcBeacon configuration untouched. Open
the P0 app yourself, register the printed Atlas/Notes folders and services and
explicitly enable context reading. Cases D/E still need manual association.
This mode does not control the desktop and does not launch project repositories.
Do not approve any OS permission prompt automatically. The agent's validation
does not claim the interactive demo was performed by a human.
