# Build and verify Windows packages

Use Windows 11 x64, PowerShell 7, Git, the SDK selected by `global.json`, and Inno Setup 6.7.4 from its official release. Use the x64 compiler payload from that verified release. The packaging script records compiler and artifact hashes. Build from a clean commit. Each destination must be new.

```powershell
$compiler = (Get-Command ISCC.exe -ErrorAction Stop).Source
./scripts/Publish-ProcBeacon.ps1 -CompilerPath $compiler -Destination artifacts/framework-dependent -Deployment FrameworkDependent
./scripts/Publish-ProcBeacon.ps1 -CompilerPath $compiler -Destination artifacts/self-contained -Deployment SelfContained
```

**Framework-dependent** is the simpler candidate to redistribute. Install the supported x64 .NET 10 **Windows Desktop Runtime** separately from Microsoft. Both ZIP and installer need this prerequisite. Recheck the installed servicing patch before use. The framework-dependent Setup does not install or download a runtime.

**Self-contained** supports offline use without a separately installed .NET runtime. Keep the complete runtime payload and its notices together. Service the private runtime by rebuilding and redistributing the package. Individual native graphics and runtime files have Microsoft-specific terms. [Third-party notices](../THIRD_PARTY_NOTICES.md) · [Microsoft runtime downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) · [Inno Setup 6.7.4](https://github.com/jrsoftware/issrc/releases/tag/is-6_7_4)

## Verify and open

Obtain the expected SHA-256 through a trusted channel. Compare using `Get-FileHash -Algorithm SHA256`. Check the package's signature using `Get-AuthenticodeSignature`. The two checks measure different things. Keep Defender and SmartScreen enabled. Run an approved installer as a standard user, or extract an approved ZIP completely before opening `ProcBeacon.App.exe`. The installer's default directory is under the current user's Programs directory. Uninstall through Installed apps. Both formats keep settings under `%LOCALAPPDATA%\ProcBeacon`.

The ZIP includes `notices/`. Read the applicable terms before redistribution. The installer displays the accompanying license information. A public release requires approval of the project rights, applicable third-party distribution terms and the exact binary candidate. [Acceptance protocol](releases/acceptance.md)

## Signing

If signing is approved, use a publicly trusted code-signing certificate or a managed signing identity with appropriate authorization. Timestamp using RFC 3161 and SHA-256. Sign the app before packaging, sign Setup afterwards, then recompute manifests/checksums and repeat payload, signature and lifecycle verification. Keep private keys outside the repository. The current build process does not apply signatures. [Microsoft SignTool](https://learn.microsoft.com/en-us/windows/win32/seccrypto/signtool)
