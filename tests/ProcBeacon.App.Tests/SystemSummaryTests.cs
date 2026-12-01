using System.Net.NetworkInformation;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.Tests;

public sealed class SystemSummaryTests
{
    [Fact]
    public Task SummarySharesMetricsAndCountsAllUnfilteredRowsWhilePalettePreservesDeveloperPorts() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var vm = new MainViewModel(monitor, new TestDispatcher(), globalSearch: new GlobalSearchNavigationTests.InlineSearch());
        var process = ProcessCpuSamplerTests.Sample() with { Name = "node", ExecutablePath = @"C:\Fixture QA\node.exe" };
        var snapshot = ProcessManagerTests.Snapshot([process]);
        var entries = new[] { Samples.Entry(3000, state: TcpState.Unknown) with { Process = process }, Samples.Entry(3000, pid: 99, protocol: TransportProtocol.Udp) };
        monitor.Emit(1, new(entries, snapshot.Issues, snapshot.CapturedAt, snapshot.CompletedAt, snapshot.Processes, performance: PerformanceViewModelTests.Snapshot(SystemPerformanceSamplerTests.Sample(1)).Performance));
        Assert.Same(vm.Performance, vm.Summary.Resources); Assert.Equal(vm.Performance.CpuText, vm.Summary.Resources.CpuText);
        Assert.Equal("1", vm.Summary.ProcessCount); Assert.Contains("TCP 1", vm.Summary.EndpointCount); Assert.Contains("UDP 1", vm.Summary.EndpointCount);
        vm.SearchText = "port:9999"; Assert.True(vm.IsEmpty); Assert.Contains("TCP 1", vm.Summary.EndpointCount);
        vm.GlobalSearch.Open(); var ports = vm.GlobalSearch.Results.Where(r => r.Target.Kind == SearchTargetKind.LocalPort).ToArray();
        Assert.Equal(8, ports.Length); Assert.All(ports, r => { Assert.Contains("Uso comune:", r.Detail); Assert.Contains("non rilevamento", r.Information); });
        var port = Assert.Single(ports, r => r.Target.LocalPort == 3000); Assert.Contains("Web dev", port.Detail); Assert.Contains("2 endpoint", port.Detail);
        vm.GlobalSearch.Selected = port; vm.GlobalSearch.OpenSelectedCommand.Execute(null); Assert.True(vm.IsPortsActive); Assert.Equal(2, vm.Ports.Cast<object>().Count());
        vm.Summary.OpenProcessCommand.Execute(Assert.Single(vm.Summary.TopCpu)); Assert.True(vm.IsProcessesActive); Assert.Equal(process.Identity, vm.Processes.SelectedRow!.Identity);
        vm.ShowPerformanceCommand.Execute(null); Assert.True(vm.IsPerformanceActive); Assert.Equal(0, monitor.Starts); Assert.Equal(0, monitor.Refreshes);
        vm.StopAsync().GetAwaiter().GetResult();
    });
    [Fact]
    public void RankingsExcludeUnavailableValuesAndFailuresDoNotBecomeZeroCounts()
    {
        var vm = new SystemSummaryViewModel(new(new TestMonitor()), _ => { });
        var processes = Enumerable.Range(1, 20).Select(pid => new ProcessReading(ProcessCpuSamplerTests.Sample(pid) with { WorkingSetBytes = pid * 100 }, new(pid, "fixture"))).ToArray();
        var inventory = new ProcessInventory(processes.Append(new(ProcessCpuSamplerTests.Sample(99) with { WorkingSetBytes = null }, new(null, "n/d"))), [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        vm.Apply(new(1, 1, MonitorState.Complete, new([], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, inventory)));
        Assert.Equal(5, vm.TopCpu.Count); Assert.Equal(20, vm.TopCpu[0].Pid); Assert.Equal(20, vm.TopMemory[0].Pid);
        var error = new CollectionIssue("Process.Enumerate", CollectionIssueKind.NativeError, "fixture error");
        vm.Apply(new(1, 2, MonitorState.Partial, new([], [error], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, new([], [error], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "failed"), false, "network failed")));
        Assert.Equal("n/d", vm.ProcessCount); Assert.Equal("n/d", vm.EndpointCount); Assert.Empty(vm.TopCpu); Assert.Empty(vm.TopMemory); Assert.Contains("fixture error", vm.IssuesText);
        var search = new GlobalSearchService().Search(GlobalSearchServiceTests.Source() with { NetworkAvailable = false }, "", default);
        Assert.All(search.Results.Where(r => r.Target.Kind == SearchTargetKind.LocalPort), r => Assert.Contains("non disponibili", r.Detail));
    }
    [Fact]
    public Task LookupWithUnknownTcpAndUnverifiableOwnerNeverEnablesDestructiveAction() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var vm = new MainViewModel(monitor, new TestDispatcher());
        var process = ProcessCpuSamplerTests.Sample() with { CreatedAt = null }; var inventory = ProcessManagerTests.Snapshot([process]).Processes;
        monitor.Emit(1, new([Samples.Entry(8080, state: TcpState.Unknown) with { Process = process }], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, inventory));
        vm.PortDiagnostics.Query = "8080"; vm.PortDiagnostics.Selected = Assert.Single(vm.PortDiagnostics.Endpoints); vm.PortDiagnostics.OpenProcessCommand.Execute(null);
        Assert.True(vm.IsProcessesActive); Assert.Null(vm.Processes.SelectedRow); Assert.False(vm.SafeActions.ForceTerminateCommand.CanExecute(null));
        var other = ProcessCpuSamplerTests.Sample(pid: 99); monitor.Emit(2, ProcessManagerTests.Snapshot([other])); vm.Processes.SelectFromPort(42, other.Identity); Assert.Null(vm.Processes.SelectedRow);
        vm.StopAsync().GetAwaiter().GetResult();
    });
    [Fact]
    public async Task RealWindowsSnapshotFeedsTheFourAreasWithoutNewCollectorsOrActions()
    {
        using var performance = new ProcBeacon.Windows.Collectors.WindowsSystemPerformanceCollector();
        var scanner = new PortScanService(new ProcBeacon.Windows.Collectors.WindowsPortCollector(), new ProcBeacon.Windows.Collectors.WindowsProcessCollector(), performance);
        var snapshot = await scanner.CollectAsync(default); Assert.NotEmpty(snapshot.Entries); Assert.NotEmpty(snapshot.Processes!.Entries);
        await Sta.Run(() =>
        {
            var monitor = new TestMonitor(); var vm = new MainViewModel(monitor, new TestDispatcher()); monitor.Emit(1, snapshot);
            Assert.Same(vm.Performance, vm.Summary.Resources); Assert.Equal(snapshot.Processes.Entries.Count.ToString("N0") + (snapshot.Processes.IsComplete ? "" : " osservati · parziale"), vm.Summary.ProcessCount); Assert.NotEmpty(vm.Summary.TopMemory);
            int port = snapshot.Entries[0].Endpoint.LocalPort; vm.PortDiagnostics.Query = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(snapshot.Entries.Count(entry => entry.Endpoint.LocalPort == port), vm.PortDiagnostics.Endpoints.Count);
            vm.Processes.SelectFromPort(Environment.ProcessId, snapshot.Processes.Entries.Single(row => row.Process.ProcessId == Environment.ProcessId).Process.Identity); Assert.False(vm.SafeActions.ForceTerminateCommand.CanExecute(null));
            Assert.Equal(0, monitor.Starts); Assert.Equal(0, monitor.Refreshes); vm.StopAsync().GetAwaiter().GetResult();
        });
    }
    [Fact]
    public Task OldQueuedFramesNeverReachSystemSummaryOrPortsDiagnostics() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var dispatcher = new TestDispatcher { Queue = true }; var vm = new MainViewModel(monitor, dispatcher); vm.PortDiagnostics.Query = "8080";
        monitor.Emit(1, Samples.Snapshot(8080)); monitor.Emit(2, Samples.Snapshot(5173)); dispatcher.Drain(reverse: true); Assert.Empty(vm.PortDiagnostics.Endpoints); Assert.Contains("TCP 1", vm.Summary.EndpointCount);
        monitor.Emit(3, Samples.Snapshot(8080)); monitor.Generation++; dispatcher.Drain(); Assert.Empty(vm.PortDiagnostics.Endpoints); vm.StopAsync().GetAwaiter().GetResult();
    });
}
