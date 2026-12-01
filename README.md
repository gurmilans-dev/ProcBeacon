<img src="branding/procbeacon.svg" alt="ProcBeacon logo" width="48" height="48">

# ProcBeacon

**Understand your local development environment.** ProcBeacon is a native Windows tool for exploring how local workspaces, services, processes and ports are connected. Start with a port or a project and follow the observed process, its resource usage and the evidence for its workspace attribution.

**Source preview. Public binary release pending.** Version `0.1.0-preview.1`. Final desktop and installer acceptance is pending. This repository contains a source snapshot.

![Workspaces view with attribution evidence for a synthetic local service](docs/assets/workspaces.png)

These are offscreen WPF renders of the preview build using synthetic data.

<details>
<summary>Ports, Processes, System and Ctrl+K</summary>

| Ports | Processes |
| --- | --- |
| ![Ports with an endpoint selected and the sampled timeline visible](docs/assets/ports.png) | ![Processes with CPU, working set, runtime and workspace columns](docs/assets/processes.png) |

| System | Ctrl+K |
| --- | --- |
| ![System overview with CPU, physical memory, disk and network histories](docs/assets/system.png) | ![Global search palette showing a suggested local port and matching observations](docs/assets/search.png) |

</details>

## Capabilities

- **Workspaces** registers project and service folders, shows process attribution evidence and tracks explicitly configured local tasks and managed sessions.
- **Ports** inspects TCP and UDP endpoints, supports exact local-port lookup and shows a sampled timeline. Loopback checks run on request.
- **Processes** shows process identity, CPU, working set, endpoints and runtime evidence. Process actions require confirmation and identity checks.
- **System** shows CPU, physical memory, disk and network together in a live overview, with history and per-resource details. **Ctrl+K** navigates across all four areas.

## Build and run

Use **Windows 11 x64** and the **.NET 10 SDK** selected by [global.json](global.json). Visual Studio is optional. An optional bootstrap verifies the Windows x64 SDK archive against its pinned SHA-512 before extracting it. Use a fresh checkout for this operation. The PowerShell wrapper uses the repository-local SDK when available and the installed SDK otherwise.

```powershell
.\scripts\dotnet.ps1 build ProcBeacon.sln -c Release
.\scripts\dotnet.ps1 test ProcBeacon.sln -c Release --no-build
.\scripts\dotnet.ps1 .\src\ProcBeacon.App\bin\Release\net10.0-windows\ProcBeacon.App.dll
```

Start in **Workspaces** to register a local folder. Use **Ctrl+K** and type `port:5173` to look up an exact local port, or `pid:1234` to look up a process. The current UI includes Italian labels.

## Architecture

C#, .NET 10, WPF/MVVM, native Windows APIs and xUnit.

| Project | Responsibility |
| --- | --- |
| `ProcBeacon.Core` | Platform-neutral models, collector contracts and diagnostics |
| `ProcBeacon.Windows` | Windows collectors, process identity, local persistence and controlled process operations |
| `ProcBeacon.App` | WPF desktop views, view models and navigation |
| `ProcBeacon.Cli` | Development and validation entry point |

[Historical benchmark and method](docs/benchmarks.md) · [Release acceptance](docs/releases/acceptance.md)

## Limits and privacy

Windows can withhold process metadata. Port and process inventories are separate snapshots, and attribution can remain unknown. Diagnostics are local. Managed launch supports explicit local executables. Graceful stop is disabled, and force-stopping a managed root can leave child processes running. Workspace and task definitions stay in the local profile. Task arguments are stored in clear text.

[Known issues](docs/releases/known-issues.md) · [Security and privacy](SECURITY.md) · [Packaging](docs/packaging.md)

## License

Apache-2.0 is prepared for the rights holder’s approval for original source code and original documentation. Branding is excluded. Third-party components retain their own licenses. [License scope](docs/releases/licensing.md) · [License text](LICENSE) · [Third-party notices](THIRD_PARTY_NOTICES.md)
