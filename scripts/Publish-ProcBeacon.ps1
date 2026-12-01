#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CompilerPath,
    [Parameter(Mandatory)][string]$Destination,
    [ValidateSet('SelfContained','FrameworkDependent')][string]$Deployment = 'SelfContained'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$selfContained = $Deployment -eq 'SelfContained'
$repository = Split-Path -Parent $PSScriptRoot
$compiler = Get-Item -LiteralPath $CompilerPath
$compilerHash = (Get-FileHash -LiteralPath $compiler.FullName -Algorithm SHA256).Hash
if ($compilerHash -ne 'F02FA0E5F237B47D7ED1EDAE9B991866EC94FE02AF61EB6A73E94F92FE8E0604') {
    throw 'Expected the verified ISCC.exe from Inno Setup 6.7.4. Use the complete official compiler distribution.'
}
$destinationPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if (Test-Path -LiteralPath $destinationPath) { throw 'Use a fresh destination.' }

Push-Location $repository
try {
    $status = git status --porcelain
    if ($LASTEXITCODE -ne 0 -or $status) { throw 'Publish requires a clean Git checkout.' }
    $commit = git rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Could not resolve the build commit.' }

    $project = 'src/ProcBeacon.App/ProcBeacon.App.csproj'
    $profile = 'src/ProcBeacon.App/Properties/PublishProfiles/WindowsX64.pubxml'
    $runtime = ([xml](Get-Content -LiteralPath $profile -Raw)).Project.PropertyGroup.RuntimeFrameworkVersion
    $product = ([xml](Get-Content -LiteralPath 'Directory.Build.props' -Raw)).Project.PropertyGroup
    $version = $product.VersionPrefix
    if ($product.VersionSuffix) { $version += '-' + $product.VersionSuffix }
    $name = "ProcBeacon-$version-win-x64"
    if (-not $selfContained) { $name += '-framework-dependent' }
    $app = Join-Path $destinationPath 'app'
    $build = Join-Path $repository ('.tools/packaging/' + [guid]::NewGuid())
    $dotnet = Join-Path $PSScriptRoot 'dotnet.ps1'

    # Portable PDB references can embed absolute build paths in the distributed PE files.
    & $dotnet publish $project -c Release '-p:PublishProfile=WindowsX64' "-p:SelfContained=$($selfContained.ToString().ToLowerInvariant())" '-p:DebugType=None' --artifacts-path $build --output $app --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

    $appExe = Join-Path $app 'ProcBeacon.App.exe'
    $versionInfo = (Get-Item -LiteralPath $appExe).VersionInfo
    if ($versionInfo.ProductVersion -ne "$version+$commit" -or $versionInfo.FileVersion -ne $product.FileVersion) {
        throw 'AppHost version does not match the clean source checkout.'
    }
    $runtimeConfig = Get-Content -LiteralPath (Join-Path $app 'ProcBeacon.App.runtimeconfig.json') -Raw | ConvertFrom-Json
    $frameworks = if ($selfContained) { $runtimeConfig.runtimeOptions.includedFrameworks } else { $runtimeConfig.runtimeOptions.frameworks }
    $frameworkNames = @($frameworks | ForEach-Object name | Sort-Object)
    if (($frameworkNames -join ',') -ne 'Microsoft.NETCore.App,Microsoft.WindowsDesktop.App' -or
        ($selfContained -and @($frameworks | Where-Object version -ne $runtime).Count -ne 0)) {
        throw 'The packaged frameworks do not match the publish profile.'
    }

    $assets = Get-Content -LiteralPath (Join-Path $build 'obj/ProcBeacon.App/project.assets.json') -Raw | ConvertFrom-Json
    $deps = Get-Content -LiteralPath (Join-Path $app 'ProcBeacon.App.deps.json') -Raw | ConvertFrom-Json
    $packages = @($deps.libraries.PSObject.Properties | Where-Object { $_.Value.type -eq 'package' } | ForEach-Object Name)
    if ($selfContained) { $packages += @($frameworks | ForEach-Object { "$($_.name).Runtime.win-x64/$($_.version)" }) }
    $notices = New-Item -ItemType Directory -Path (Join-Path $app 'notices')
    $satellites = @{}
    $packageRoots = @{}
    $packageManifest = foreach ($package in $packages) {
        $path = $package.ToLowerInvariant()
        $folder = $assets.packageFolders.PSObject.Properties.Name |
            ForEach-Object { Join-Path $_ $path } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if (-not $folder) { throw "Missing package $package" }
        $packageRoots[$package.Split('/')[0]] = $folder
        if ($package -like '*.Runtime.win-x64/*') {
            $runtimeList = [xml](Get-Content -LiteralPath (Join-Path $folder 'data/RuntimeList.xml') -Raw)
            foreach ($item in $runtimeList.SelectNodes('/FileList/File[@Type="Resources"]')) {
                $profiles = $item.GetAttribute('Profile') -split ';'
                if ($package -like 'Microsoft.WindowsDesktop.*' -and 'WPF' -notin $profiles) { continue }
                $relativePath = $item.GetAttribute('Culture') + '/' + [IO.Path]::GetFileName($item.GetAttribute('Path'))
                $satellites[$relativePath] = Join-Path $folder $item.GetAttribute('Path')
            }
        }
        $metadata = Get-ChildItem -LiteralPath $folder -Filter '*.nuspec' | Select-Object -First 1
        $license = ([xml](Get-Content -LiteralPath $metadata.FullName -Raw)).package.metadata.license
        $target = New-Item -ItemType Directory -Path (Join-Path $notices.FullName ($package.Replace('/', '-')))
        $files = Get-ChildItem -LiteralPath $folder -File | Where-Object Name -Match '^(LICENSE|THIRD-?PARTY-?NOTICES)(\.|$)'
        foreach ($file in $files) { Copy-Item -LiteralPath $file.FullName -Destination $target.FullName }
        if ($license.type -eq 'expression' -and $license.'#text' -eq 'MIT' -and -not ($files.Name -match '^LICENSE')) {
            # The .NET runtime pack ships the authoritative .NET Foundation MIT text.
            Copy-Item -LiteralPath (Join-Path $repository 'docs/licenses/Dotnet-MIT.txt') -Destination (Join-Path $target.FullName 'LICENSE.TXT')
        }
        if (-not (Get-ChildItem -LiteralPath $target.FullName -File | Where-Object Name -Match '^LICENSE')) {
            throw "Missing license text for $package"
        }
        [ordered]@{ package = $package; license = $license.'#text'; licenseType = $license.type }
    }

    function Get-Payload {
        param([string]$Root)
        Get-ChildItem -LiteralPath $Root -File -Recurse | Sort-Object FullName | ForEach-Object {
            [ordered]@{
                path = $_.FullName.Substring($Root.Length + 1).Replace('\', '/')
                bytes = $_.Length
                sha256 = (Get-FileHash -LiteralPath $_.FullName).Hash
            }
        }
    }

    foreach ($document in 'LICENSE','NOTICE','THIRD_PARTY_NOTICES.md') {
        Copy-Item -LiteralPath (Join-Path $repository $document) -Destination $notices.FullName
    }
    $legalDir = New-Item -ItemType Directory -Path (Join-Path $notices.FullName 'docs/licenses') -Force
    foreach ($termsName in 'Microsoft-NET-Library.txt','Microsoft-Windows-SDK.txt','Dotnet-MIT.txt') {
        Copy-Item -LiteralPath (Join-Path $repository "docs/licenses/$termsName") -Destination $legalDir.FullName
    }
    $scopeDir = New-Item -ItemType Directory -Path (Join-Path $notices.FullName 'docs/releases') -Force
    Copy-Item -LiteralPath (Join-Path $repository 'docs/releases/licensing.md') -Destination $scopeDir.FullName
    $compilerLicense = Join-Path $compiler.DirectoryName 'license.txt'
    Copy-Item -LiteralPath $compilerLicense -Destination (Join-Path $notices.FullName 'Inno-Setup.txt')
    $exceptionMap = Get-Content -LiteralPath (Join-Path $repository 'packaging/windows-runtime-licenses.json') -Raw | ConvertFrom-Json
    $binaryLicenses = @(foreach ($entry in $exceptionMap) {
        $binary = Join-Path $app $entry.file
        if (-not $selfContained) {
            if (Test-Path -LiteralPath $binary) { throw "Unexpected runtime binary: $($entry.file)" }
            continue
        }
        $published = Get-Item -LiteralPath $binary
        $origin = Join-Path $packageRoots[$entry.package] $entry.packagePath
        $hash = (Get-FileHash -LiteralPath $binary -Algorithm SHA256).Hash
        if ($hash -ne (Get-FileHash -LiteralPath $origin -Algorithm SHA256).Hash) { throw "Runtime origin mismatch: $($entry.file)" }
        [ordered]@{ file = $entry.file; fileVersion = $published.VersionInfo.FileVersion; sha256 = $hash
            package = $entry.package; packageVersion = $runtime; packagePath = $entry.packagePath; terms = "docs/licenses/$($entry.terms)" }
    })
    $terms = @(
        'ProcBeacon distribution terms'
        (Get-Content -LiteralPath (Join-Path $repository 'NOTICE') -Raw)
        (Get-Content -LiteralPath (Join-Path $repository 'LICENSE') -Raw)
        (Get-Content -LiteralPath (Join-Path $repository 'THIRD_PARTY_NOTICES.md') -Raw)
    )
    if ($selfContained) {
        foreach ($termsName in @($exceptionMap.terms | Sort-Object -Unique)) {
            $source = Join-Path $repository "docs/licenses/$termsName"
            $terms += Get-Content -LiteralPath $source -Raw -Encoding utf8
        }
    }
    $termsPath = Join-Path $notices.FullName 'DISTRIBUTION-TERMS.txt'
    $terms -join ([Environment]::NewLine * 2) | Set-Content -LiteralPath $termsPath -Encoding utf8BOM

    $payload = @(Get-Payload $app)
    $dependencies = @($deps.targets.PSObject.Properties[$deps.runtimeTarget.name].Value.PSObject.Properties | ForEach-Object {
        foreach ($section in $_.Value.PSObject.Properties | Where-Object Name -In 'runtime', 'native', 'resources') {
            foreach ($entry in $section.Value.PSObject.Properties.Name) {
                if ($section.Name -eq 'resources') { ($entry -split '/')[-2..-1] -join '/' }
                else { ($entry -split '/')[-1] }
            }
        }
    })
    $expected = $dependencies + @($satellites.Keys) + @('ProcBeacon.App.exe', 'ProcBeacon.App.deps.json', 'ProcBeacon.App.runtimeconfig.json')
    $missing = @($expected | Sort-Object -Unique | Where-Object { $_ -notin $payload.path })
    if ($missing.Count) { throw "Missing publish files: $($missing -join ', ')" }
    $unexpected = @($payload | Where-Object { $_.path -notin $expected -and $_.path -notlike 'notices/*' })
    if ($unexpected.Count) { throw "Unexpected publish files: $($unexpected.path -join ', ')" }
    foreach ($file in $payload | Where-Object { $satellites.ContainsKey($_.path) }) {
        if ((Get-FileHash -LiteralPath $satellites[$file.path]).Hash -cne $file.sha256) {
            throw "Unexpected runtime satellite content: $($file.path)"
        }
    }

    $zip = Join-Path $destinationPath "$name.zip"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, 'Optimal', $false)
    $zipCheck = Join-Path $build 'ZIP payload check'
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $zipCheck)
    if ((Get-Payload $zipCheck | ConvertTo-Json -Compress) -cne ($payload | ConvertTo-Json -Compress)) {
        throw 'ZIP payload differs from publish.'
    }

    $icon = Join-Path $build 'obj/ProcBeacon.App/release_win-x64/ProcBeacon.ico'
    $compilerOutput = & $compiler.FullName "/DBuildVersion=$version" "/DNumericVersion=$($product.FileVersion)" "/DAppFiles=$app" "/DIconFile=$icon" "/DOutputRoot=$destinationPath" "/DBundleName=$name" "/DTermsFile=$termsPath" 'packaging/ProcBeacon.iss'
    $compilerOutput | Write-Verbose
    if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }
    $compilerVersion = [regex]::Match(($compilerOutput -join "`n"), 'Compiler engine version: Inno Setup ([\d.]+)').Groups[1].Value
    if (-not $compilerVersion) { throw 'Could not read the compiler engine version.' }
    $setup = Join-Path $destinationPath "$name-setup.exe"
    $setupInfo = (Get-Item -LiteralPath $setup).VersionInfo
    if ($setupInfo.ProductVersion.TrimEnd() -ne $version -or $setupInfo.FileVersionRaw.ToString() -ne $product.FileVersion) {
        throw 'Setup version resources do not match the requested version.'
    }
    Copy-Item -LiteralPath $compilerLicense -Destination (Join-Path $destinationPath 'INNO-SETUP-LICENSE.txt')

    $files = foreach ($file in $zip, $setup) {
        $item = Get-Item -LiteralPath $file
        [ordered]@{ name = $item.Name; bytes = $item.Length; sha256 = (Get-FileHash -LiteralPath $file).Hash }
    }
    $manifest = [ordered]@{
        product = $product.Product; version = $version; architecture = 'win-x64'; windowsMinimum = '10.0.22000'
        sourceCommit = $commit; configuration = 'Release'; deployment = $Deployment; frameworks = $frameworks; binaryLicenseExceptions = $binaryLicenses
        sdk = (& $dotnet --version | Select-Object -Last 1); installerCompiler = "Inno Setup $compilerVersion"
        installerCompilerSha256 = $compilerHash
        appSignature = (Get-AuthenticodeSignature -LiteralPath $appExe).Status.ToString()
        installerSignature = (Get-AuthenticodeSignature -LiteralPath $setup).Status.ToString()
        packages = @($packageManifest); files = @($files); payload = $payload
    }
    $manifestPath = Join-Path $destinationPath 'manifest.json'
    $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath -Encoding UTF8
    $sumEntries = @($files) + @(@{ name = 'manifest.json'; sha256 = (Get-FileHash -LiteralPath $manifestPath).Hash })
    $sums = Join-Path $destinationPath 'SHA256SUMS'
    $sumEntries | ForEach-Object { "$($_.sha256)  $($_.name)" } | Set-Content -LiteralPath $sums -Encoding ASCII
    foreach ($line in Get-Content -LiteralPath $sums) {
        $hash, $file = $line -split '  ', 2
        if ((Get-FileHash -LiteralPath (Join-Path $destinationPath $file)).Hash -cne $hash) { throw "Hash mismatch: $file" }
    }
    Write-Host "Packaged $name from $commit."
} finally {
    Pop-Location
}
