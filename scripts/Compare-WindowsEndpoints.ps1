param(
    [ValidateSet('ipv4', 'ipv6')][string]$Family = 'ipv4',
    [string]$Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$localDotnet = Join-Path $projectRoot '.tools\dotnet\dotnet.exe'
$dotnetPath = if (Test-Path -LiteralPath $localDotnet) { $localDotnet } else { (Get-Command dotnet).Source }
$fixtureAssembly = Join-Path $projectRoot "tests\ProcBeacon.Windows.Tests\bin\$Configuration\net10.0-windows\ProcBeacon.Windows.Tests.dll"
$cliAssembly = Join-Path $projectRoot "src\ProcBeacon.Cli\bin\$Configuration\net10.0-windows\ProcBeacon.Cli.dll"
if (!(Test-Path -LiteralPath $fixtureAssembly) -or !(Test-Path -LiteralPath $cliAssembly)) {
    throw 'Compilare prima: .\scripts\dotnet.ps1 build ProcBeacon.sln -c Release'
}

$start = [System.Diagnostics.ProcessStartInfo]::new($dotnetPath)
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardInput = $true
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
$start.ArgumentList.Add($fixtureAssembly)
$start.ArgumentList.Add('--fixture')
$start.ArgumentList.Add($Family)
$fixture = [System.Diagnostics.Process]::Start($start)
try {
    $lineTask = $fixture.StandardOutput.ReadLineAsync()
    if (!$lineTask.Wait(15000)) { throw 'Timeout avvio fixture.' }
    if (!$lineTask.Result) { throw "Fixture non avviata: $($fixture.StandardError.ReadToEnd())" }
    $info = $lineTask.Result | ConvertFrom-Json
    $raw = & $dotnetPath $cliAssembly --pid $info.ProcessId --json
    if ($LASTEXITCODE -notin 0, 1) { throw "CLI fallita con exit code $LASTEXITCODE" }
    $snapshot = ($raw -join "`n") | ConvertFrom-Json
    $unexpectedIssues = @($snapshot.Issues | Where-Object { $_.Kind -ne 'InformationUnavailable' -or $_.Source -notlike '*.State' })
    if ($unexpectedIssues.Count -gt 0) { throw ($unexpectedIssues | ConvertTo-Json -Depth 5) }
    $familyOption = if ($Family -eq 'ipv6') { '--ipv6' } else { '--ipv4' }
    $filteredRaw = & $dotnetPath $cliAssembly --port $info.UdpPort --pid $info.ProcessId --protocol udp $familyOption --json
    if ($LASTEXITCODE -ne 0) { throw 'La ricerca CLI della porta UDP non ha prodotto una raccolta completa.' }
    $filtered = ($filteredRaw -join "`n") | ConvertFrom-Json
    if ($filtered.Items.Count -ne 1 -or $filtered.Items[0].LocalPort -ne $info.UdpPort -or
        $filtered.Items[0].OwnerProcessId -ne $info.ProcessId -or $filtered.Items[0].Protocol -ne 'Udp') {
        throw 'Filtri CLI di porta/PID/protocollo/famiglia non corretti.'
    }
    $processRaw = & $dotnetPath $cliAssembly --processes --pid $info.ProcessId --json
    if ($LASTEXITCODE -ne 0) { throw 'La raccolta CLI del processo controllato non è completa.' }
    $processSnapshot = ($processRaw -join "`n") | ConvertFrom-Json
    if ($processSnapshot.Items.Count -ne 1 -or $processSnapshot.Items[0].ProcessId -ne $info.ProcessId -or
        !$processSnapshot.Items[0].ExecutablePath -or $processSnapshot.Items[0].WorkingSetBytes -le 0 -or
        !$processSnapshot.Items[0].CreatedAt) {
        throw 'Informazioni CLI del processo controllato non corrette.'
    }
    $windowsTcp = @(Get-NetTCPConnection -OwningProcess $info.ProcessId -ErrorAction Stop)
    $loopback = if ($Family -eq 'ipv6') { '::1' } else { '127.0.0.1' }
    # CIM may also expose wildcard/bound rows outside the active loopback endpoints created by the fixture.
    # Compare the independent fixture's known addresses/ports, and report extra CIM rows separately.
    $tcp = @($windowsTcp | Where-Object { $_.LocalAddress -eq $loopback -and $_.LocalPort -in $info.TcpPort, $info.ClientPort })
    $udp = @(Get-NetUDPEndpoint -OwningProcess $info.ProcessId -ErrorAction Stop)

    $expected = @(
        $tcp | ForEach-Object {
            $remote = if ($_.State -eq 'Listen') { '-' } else { "$($_.RemoteAddress):$($_.RemotePort)" }
            $state = if ([string]::IsNullOrWhiteSpace([string]$_.State) -or [uint32]$_.State -eq 0) { 'Unknown' } else { [string]$_.State }
            "Tcp|$($_.LocalAddress)|$($_.LocalPort)|$remote|$state|$($_.OwningProcess)"
        }
        $udp | ForEach-Object { "Udp|$($_.LocalAddress)|$($_.LocalPort)|-|-|$($_.OwningProcess)" }
    ) | Sort-Object
    $actual = @($snapshot.Items | ForEach-Object {
        $remote = if ($null -eq $_.RemoteAddress) { '-' } else { "$($_.RemoteAddress):$($_.RemotePort)" }
        $state = if ($null -eq $_.State) { '-' } else { $_.State }
        "$($_.Protocol)|$($_.LocalAddress)|$($_.LocalPort)|$remote|$state|$($_.OwnerProcessId)"
    }) | Sort-Object
    $differences = @(Compare-Object -ReferenceObject $expected -DifferenceObject $actual)
    if ($differences.Count -gt 0) {
        $differences | Format-Table | Out-Host
        throw 'Le tabelle native differiscono dagli strumenti Windows.'
    }
    if ($actual.Count -ne 4) { throw "Attesi 4 endpoint controllati, trovati $($actual.Count)." }
    [pscustomobject]@{
        Family = $Family
        FixturePid = $info.ProcessId
        TcpPort = $info.TcpPort
        UdpPort = $info.UdpPort
        TcpRows = $tcp.Count
        UdpRows = $udp.Count
        AdditionalWindowsTcpRows = $windowsTcp.Count - $tcp.Count
        ListenerState = ($snapshot.Items | Where-Object { $_.Protocol -eq 'Tcp' -and $_.LocalPort -eq $info.TcpPort -and $_.RemotePort -in $null, 0 }).State
        StateAvailabilityIssues = $snapshot.Issues.Count
        CliCombinedFilters = 'PASS'
        CliProcessDetails = 'PASS'
        Outcome = 'PASS: endpoint controllati e stati disponibili coincidono; Unknown conserva lo stato nativo 0'
    }
} finally {
    $fixture.StandardInput.Close()
    if (!$fixture.WaitForExit(15000)) { Write-Warning 'La fixture non ha completato la chiusura cooperativa.' }
    $fixture.Dispose()
}
