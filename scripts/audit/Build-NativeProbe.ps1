# Optional audit tool; requires an installed Visual Studio C++ toolset and Windows SDK.
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (!(Test-Path -LiteralPath $vswhere)) { throw 'Visual Studio C++ toolset not found.' }
$compiler = @(& $vswhere -latest -products '*' -find 'VC\Tools\MSVC\**\bin\Hostx64\x64\cl.exe') | Sort-Object -Descending | Select-Object -First 1
if (!$compiler) { throw 'MSVC x64 compiler not found.' }
$toolsetRoot = [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $compiler) '..\..\..'))
$sdkRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10'
$sdkVersion = Get-ChildItem -LiteralPath (Join-Path $sdkRoot 'Include') -Directory | Sort-Object Name -Descending | Select-Object -First 1 -ExpandProperty Name
$outputPath = Join-Path $projectRoot '.tools\audit-native'
New-Item -ItemType Directory -Path $outputPath -Force | Out-Null
$executable = Join-Path $outputPath 'native-probe.exe'
$objectFile = Join-Path $outputPath 'native-probe.obj'
$sourceFile = Join-Path $PSScriptRoot 'native-probe.cpp'
& $compiler /nologo /EHsc /W4 /WX /std:c++17 "/I$toolsetRoot\include" "/I$sdkRoot\Include\$sdkVersion\ucrt" "/I$sdkRoot\Include\$sdkVersion\shared" "/I$sdkRoot\Include\$sdkVersion\um" "/Fe:$executable" "/Fo:$objectFile" $sourceFile /link "/LIBPATH:$toolsetRoot\lib\x64" "/LIBPATH:$sdkRoot\Lib\$sdkVersion\ucrt\x64" "/LIBPATH:$sdkRoot\Lib\$sdkVersion\um\x64" iphlpapi.lib ws2_32.lib | Out-Host
if ($LASTEXITCODE -ne 0) { throw "Native probe build failed: $LASTEXITCODE" }
Write-Output $executable
