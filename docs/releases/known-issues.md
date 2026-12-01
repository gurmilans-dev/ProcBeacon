# Known issues and limits

| Area | What to expect |
| --- | --- |
| Attribution | **Explicit** records the user's choice for a verified incarnation. **Inferred** requires supported evidence. Without qualifying context, attribution remains **Unknown**. Optional automatic context is limited to the validated Node profiles. Runtime classification is evidence, with no version or signature attestation. |
| Process and endpoint inventory | Protected and exiting processes can leave fields unreadable. TCP can return an undocumented state on some Windows builds. Rows preserve Unknown, timestamps and partial-data indicators; process and endpoint inventories are separate samples. A local port with no observed row may still be unavailable. |
| Diagnostics | History is sampled and bounded. Changes between samples can be missed. The only probe targets are `127.0.0.1` and `::1`, with TCP or HTTP(S) HEAD `/`. Probe responses describe the observed endpoint at test time; they do not establish process ownership. |
| Managed sessions | A task needs an explicit local executable and compatible working directory. Direct `node.exe` and .NET hosts were tested. Shell wrappers, npm/pnpm, Docker and WSL integration are outside the supported launcher set. Graceful stop is disabled. Force-stop addresses the original root; child processes can remain. |
| Windows and accessibility | Candidate targets x64. Native DPI, mixed-DPI monitors, Narrator, High Contrast and final keyboard workflows on the installed package are pending. The offscreen gallery uses the packaged WPF assembly and synthetic fixture data. |
| Desktop responsiveness | Phase 6 Workspaces software-render p95 rose from 535 to 690 ms under the test load. The effect in a native desktop window remains unmeasured. Phase 6 pipeline metrics describe the pipeline alone. |
| Historical findings | SAFE-02 is non-blocking in the tested profile based on the corrected fixture and independent fail-closed checks. The original SAFE-02 failure and historical `File.Replace` errors still lack a confirmed cause. |
| Distribution | Installer and application are unsigned. Windows can show publisher or SmartScreen warnings. Project licensing, installer lifecycle and owner approvals remain in the [acceptance checklist](acceptance.md). |
