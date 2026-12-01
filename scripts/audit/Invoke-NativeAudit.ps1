param(
    [ValidateSet('ipv4', 'ipv6')][string]$Family = 'ipv4',
    [switch]$LinkLocal,
    [switch]$SkipProbeBuild
)
$ErrorActionPreference = 'Stop'
if ($LinkLocal -and $Family -ne 'ipv6') { throw '-LinkLocal requires -Family ipv6.' }
$projectRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$probePath = Join-Path $projectRoot '.tools\audit-native\native-probe.exe'
if (!$SkipProbeBuild) { $probePath = & (Join-Path $PSScriptRoot 'Build-NativeProbe.ps1') }
if (!(Test-Path -LiteralPath $probePath)) { throw 'Build the native probe first.' }
$dotnetPath = Join-Path $projectRoot '.tools\dotnet\dotnet.exe'
if (!(Test-Path -LiteralPath $dotnetPath)) { $dotnetPath = (Get-Command dotnet).Source }
$cliAssembly = Join-Path $projectRoot 'src\ProcBeacon.Cli\bin\Release\net10.0-windows\ProcBeacon.Cli.dll'
$fixture = $null
$udpSocket = $null
$listener = $null
try {
    $expectedScope = 0
    if ($LinkLocal) {
        $candidate = Get-NetIPAddress -AddressFamily IPv6 | Where-Object {
            $_.IPAddress -like 'fe80:*' -and $_.AddressState -eq 'Preferred'
        } | Select-Object -First 1
        if (!$candidate) { throw 'No preferred IPv6 link-local address is available for the audit.' }
        $address = [Net.IPAddress]::Parse($candidate.IPAddress)
        $udpSocket = [Net.Sockets.Socket]::new([Net.Sockets.AddressFamily]::InterNetworkV6,
            [Net.Sockets.SocketType]::Dgram, [Net.Sockets.ProtocolType]::Udp)
        $udpSocket.Bind([Net.IPEndPoint]::new($address, 0))
        $listener = [Net.Sockets.TcpListener]::new($address, 0)
        $listener.Server.DualMode = $false
        $listener.Start()
        $expectedScope = $address.ScopeId
        $info = [pscustomobject]@{ProcessId=$PID; TcpPort=$listener.LocalEndpoint.Port;
            UdpPort=$udpSocket.LocalEndPoint.Port; ClientPort=$null}
    } else {
        $start = [Diagnostics.ProcessStartInfo]::new($dotnetPath)
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardInput = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        $start.ArgumentList.Add((Join-Path $projectRoot 'tests\ProcBeacon.Windows.Tests\bin\Release\net10.0-windows\ProcBeacon.Windows.Tests.dll'))
        $start.ArgumentList.Add('--fixture')
        $start.ArgumentList.Add($Family)
        $fixture = [Diagnostics.Process]::Start($start)
        $lineTask = $fixture.StandardOutput.ReadLineAsync()
        if (!$lineTask.Wait(15000)) { throw 'Fixture startup timed out.' }
        if (!$lineTask.Result) { throw "Fixture did not start: $($fixture.StandardError.ReadToEnd())" }
        $info = $lineTask.Result | ConvertFrom-Json
    }
    $familyNumber = if ($Family -eq 'ipv6') { 6 } else { 4 }
    $nativeRaw = & $probePath $info.ProcessId $familyNumber
    if ($LASTEXITCODE -ne 0) { throw 'Windows SDK probe failed.' }
    $native = ($nativeRaw -join "`n") | ConvertFrom-Json
    $familyOption = if ($Family -eq 'ipv6') { '--ipv6' } else { '--ipv4' }
    $cliRaw = & $dotnetPath $cliAssembly --pid $info.ProcessId $familyOption --json
    if ($LASTEXITCODE -notin 0, 1) { throw 'CLI failed.' }
    $managed = ($cliRaw -join "`n") | ConvertFrom-Json
    $nativeTcp = @($native.Tcp | Where-Object { $_.LocalPort -in $info.TcpPort, $info.ClientPort })
    $nativeUdp = @($native.Udp | Where-Object LocalPort -eq $info.UdpPort)
    $secondTcp = @($native.TcpTable2 | Where-Object { $_.LocalPort -in $info.TcpPort, $info.ClientPort })
    $managedTcp = @($managed.Items | Where-Object { $_.Protocol -eq 'Tcp' -and $_.LocalPort -in $info.TcpPort, $info.ClientPort })
    $managedUdp = @($managed.Items | Where-Object { $_.Protocol -eq 'Udp' -and $_.LocalPort -eq $info.UdpPort })
    $expectedTcpCount = if ($LinkLocal) { 1 } else { 3 }
    if ($nativeTcp.Count -ne $expectedTcpCount -or $secondTcp.Count -ne $expectedTcpCount -or
        $managedTcp.Count -ne $expectedTcpCount -or $nativeUdp.Count -ne 1 -or $managedUdp.Count -ne 1) {
        throw 'Controlled endpoint counts differ.'
    }
    foreach ($nativeRow in $nativeTcp) {
        $matches = @($managedTcp | Where-Object {
            $_.LocalPort -eq $nativeRow.LocalPort -and
            ($_.RemotePort -eq $nativeRow.RemotePort -or ($null -eq $_.RemotePort -and $nativeRow.State -eq 2))
        })
        $secondMatches = @($secondTcp | Where-Object { $_.LocalPort -eq $nativeRow.LocalPort -and $_.RemotePort -eq $nativeRow.RemotePort })
        if ($matches.Count -ne 1 -or $secondMatches.Count -ne 1 -or
            [int][Net.NetworkInformation.TcpState]$matches[0].State -ne $nativeRow.State -or
            $matches[0].OwnerProcessId -ne $nativeRow.Pid -or $secondMatches[0].State -ne $nativeRow.State -or
            ($Family -eq 'ipv6' -and ([Net.IPAddress]::Parse($matches[0].LocalAddress)).ScopeId -ne $nativeRow.LocalScopeRaw)) {
            throw 'Native SDK/second API/collector TCP state, port, scope or PID mismatch.'
        }
    }
    if ($nativeUdp[0].Pid -ne $managedUdp[0].OwnerProcessId -or
        $nativeUdp[0].LocalScopeRaw -ne $expectedScope -or
        ($Family -eq 'ipv6' -and ([Net.IPAddress]::Parse($managedUdp[0].LocalAddress)).ScopeId -ne $expectedScope)) {
        throw 'Native SDK/socket/collector UDP scope or PID mismatch.'
    }
    $nativeListener = @($nativeTcp | Where-Object { $_.LocalPort -eq $info.TcpPort -and $_.RemotePort -eq 0 })
    if ($nativeListener.Count -ne 1) { throw 'Controlled listener row is missing.' }
    if ($nativeListener[0].State -eq 0 -and ($managed.IsComplete -or
        !@($managed.Issues | Where-Object { $_.Kind -eq 'InformationUnavailable' -and $_.Source -like '*.State' }).Count)) {
        throw 'The anomalous state was incorrectly presented as complete.'
    }
    [pscustomobject]@{
        Family = $Family
        LinkLocal = [bool]$LinkLocal
        FixturePid = $info.ProcessId
        TcpPort = $info.TcpPort
        UdpPort = $info.UdpPort
        ExpectedSocketScope = $expectedScope
        NativeUdpScope = $nativeUdp[0].LocalScopeRaw
        ListenerNativeState = $nativeListener[0].State
        IsComplete = $managed.IsComplete
        Layout = $native.Layout
        Tcp = $nativeTcp
        TcpTable2 = $secondTcp
        Outcome = 'PASS: independent Windows SDK layouts and native fields match the collector; no state remapping'
    }
} finally {
    if ($fixture) {
        $fixture.StandardInput.Close()
        try { if (!$fixture.WaitForExit(15000)) { throw 'Fixture shutdown timed out.' } }
        finally { $fixture.Dispose() }
    }
    if ($udpSocket) { $udpSocket.Dispose() }
    if ($listener) { $listener.Stop() }
}
