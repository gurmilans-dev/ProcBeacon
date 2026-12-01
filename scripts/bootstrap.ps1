# Download the official Windows x64 SDK archive selected for this source snapshot.
[CmdletBinding()]
param([string]$SdkVersion = '10.0.404')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$required = (Get-Content -LiteralPath (Join-Path $root 'global.json') -Raw | ConvertFrom-Json).sdk.version
if ($SdkVersion -ne $required -or $SdkVersion -ne '10.0.404') {
    throw 'Update global.json and the verified SDK archive digest together.'
}
$url = 'https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.404/dotnet-sdk-10.0.404-win-x64.zip'
$expected = '330ddd2665b43cd2e428216a0d8ea1ac7bb19b5434fdc530e62010dc3b52823a620bf95489d628e1ed6f5122401793ee4887cca4a019122361a1231497f632ee'
$tools = Join-Path $root '.tools'
$destination = Join-Path $tools 'dotnet'
if (Test-Path -LiteralPath $destination) { throw 'A local SDK directory already exists. Use a fresh checkout for a verified installation.' }
[IO.Directory]::CreateDirectory($tools) | Out-Null
$staging = Join-Path $tools ('sdk-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($staging) | Out-Null
$archive = Join-Path $staging 'sdk.zip'
$unpacked = Join-Path $staging 'sdk'
Invoke-WebRequest -Uri $url -OutFile $archive
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA512).Hash -ne $expected) {
    throw 'Microsoft SDK archive SHA-512 mismatch. Installation stopped.'
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory($archive, $unpacked)
[IO.Directory]::Move($unpacked, $destination)
[IO.File]::Delete($archive)
[IO.Directory]::Delete($staging)
Write-Output "Installed verified .NET SDK $SdkVersion."
