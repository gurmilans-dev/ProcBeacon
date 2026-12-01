# Security and privacy

ProcBeacon is a local tool. It observes local endpoints, processes, resource counters and metadata readable by the current standard user. Optional Node context reads require consent. Explicit loopback diagnostics send TCP connections or HTTP(S) HEAD requests to `127.0.0.1` or `::1`. The app has no telemetry, sign-in, or automatic updater. Executables launched by the user can have their own network and file access.

Workspace definitions, task definitions and appearance settings are stored under `%LOCALAPPDATA%\ProcBeacon`. Workspace and task stores may keep recovery backups. Task arguments are persisted in clear text. Timeline and retained session output are bounded in-memory data. Copying potentially sensitive details to the clipboard is an explicit action.

An observed PID, a port or an inferred association alone cannot authorize termination. The app checks process identity before a confirmed action. Managed session actions use the launch handle and verify identity; force-stop targets the root only. Unknown and inaccessible metadata remain visible. Launcher selection is a decision about code running as the current user. ProcBeacon does not sandbox the launched executable.

The local `0.1.0-preview.1` candidate is unsigned. Match artifact hashes against a manifest you obtained from a trusted source. Watch Windows warnings and preserve Defender and SmartScreen settings. A hash identifies file content, an Authenticode signature binds it to a certificate, and SmartScreen reputation is a separate signal. [Packaging and signing](docs/packaging.md#signing)

Open **Security → Advisories → Report a vulnerability** on the official GitHub repository to submit a private report once the maintainer enables GitHub Private Vulnerability Reporting. If the button is unavailable, contact the maintainer through an established private channel or ask publicly to enable reporting without disclosing any vulnerability details.

Include the version or commit, affected component, impact and minimal steps using synthetic data. Omit credentials, raw process output, host identifiers and personal paths. Keep details private while the maintainer investigates. [GitHub private reporting instructions](https://docs.github.com/en/code-security/security-advisories/guidance-on-reporting-and-writing-information-about-vulnerabilities/privately-reporting-a-security-vulnerability)
