# Third-party software

The source checkout references NuGet packages through project files. Restore downloads those packages from nuget.org. The project license covers eligible original material only. Third-party components retain the terms of their publishers.

| Components | Versions | Role and terms |
|---|---|---|
| CommunityToolkit.Mvvm | 8.4.2 | Application, MIT |
| Microsoft.Extensions.DependencyInjection and Abstractions, System.Management, System.CodeDom | 10.0.15 | Application graph, MIT at package level. The self-contained CodeDom DLL comes from the desktop runtime pack. |
| Microsoft.NET.Test.Sdk, Microsoft.CodeCoverage, Microsoft.TestPlatform.ObjectModel, Microsoft.TestPlatform.TestHost | 18.11.1 | Test graph, MIT |
| xunit, xunit.assert, xunit.core, xunit.extensibility.core, xunit.extensibility.execution | 2.9.3 | Test graph, Apache-2.0 |
| xunit.abstractions, xunit.analyzers, xunit.runner.visualstudio | 2.0.3, 1.18.0, 4.0.1 respectively | Test graph, Apache-2.0 |
| Microsoft.NETCore.App.Runtime.win-x64 and Microsoft.WindowsDesktop.App.Runtime.win-x64 | 10.0.15 | Self-contained distribution, MIT package metadata, third-party notices and the per-file exceptions below |
| Microsoft.AspNetCore.App.Runtime.win-x64 | 10.0.15 | May be downloaded during self-contained restore. Excluded from the desktop payload. |

Keep upstream copyright notices, licenses and applicable third-party notices with redistributed copies. The packaging script copies available package notices into `notices/`. For a given binary release, use its manifest to determine which packages and individual files it contains. Test-only libraries remain outside both application payloads. [NuGet](https://www.nuget.org/) · [xUnit abstractions license](https://github.com/xunit/abstractions.xunit/blob/main/license.txt)

## Microsoft Windows runtime exceptions

| Applicable terms | Files in the self-contained Windows x64 build |
|---|---|
| Microsoft .NET Library License | `coreclr.dll`, `Microsoft.DiaSymReader.Native.amd64.dll`, `PresentationNative_cor3.dll`, `vcruntime140_cor3.dll`, `wpfgfx_cor3.dll` |
| Microsoft Windows SDK License | `D3DCompiler_47_cor3.dll` |

These files are distributed in object form under their applicable Microsoft terms. Review the distributable-code provisions, including conditions on passing terms to recipients, notices and excluded licenses. Preserve all applicable third-party notices in addition to the package licenses. The framework-dependent deployment obtains the runtime from the user's separately installed Windows Desktop Runtime. [Microsoft's file mapping](https://github.com/dotnet/core/blob/main/license-information-windows.md) · [.NET Library terms](docs/licenses/Microsoft-NET-Library.txt) · [Windows SDK terms](docs/licenses/Microsoft-Windows-SDK.txt) · [Windows SDK redistributable list](https://learn.microsoft.com/en-us/legal/windows-sdk/redist)

## Installer and development tools

Inno Setup 6.7.4 builds the installer and supplies its engine. Its own license covers that engine, with origin, notice and modification conditions. The producer also requests a commercial license purchase from commercial users. The compiler stays outside the product. Systems using only the ZIP do not run the installer. Microsoft SDK/build tools, system fonts and Git are external prerequisites with their publishers' terms. The application references installed fonts without bundling font files. [Inno Setup license](https://github.com/jrsoftware/issrc/blob/is-6_7_4/license.txt) · [Commercial-use information](https://jrsoftware.org/inno-setup/purchase)
