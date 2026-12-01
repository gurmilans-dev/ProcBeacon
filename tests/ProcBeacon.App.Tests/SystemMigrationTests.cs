using System.ComponentModel;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Models;
using static ProcBeacon.App.Tests.SystemPerformanceSamplerTests;

namespace ProcBeacon.App.Tests;

public sealed class SystemMigrationTests
{
    [Fact]
    public void ResourceNavigationNeverChangesTheChosenDiskInterfacesOrHistory()
    {
        var monitor = new TestMonitor(); var vm = new PerformanceViewModel(monitor); var sampler = new SystemPerformanceSampler();
        vm.Apply(new(1, 1, MonitorState.Complete, PerformanceViewModelTests.Snapshot(Sample(1, Network(1), Network(1, id: "vpn")), sampler)));
        vm.Apply(new(1, 2, MonitorState.Complete, PerformanceViewModelTests.Snapshot(Sample(2, Network(2, 2148), Network(2, 4196, id: "vpn")), sampler)));
        vm.SelectedDisk = "_Total"; vm.Interfaces[1].IsSelected = true;
        var points = vm.History.ToArray(); var nic = vm.Interfaces[1];
        foreach (int resource in new[] { 3, 1, 2, 0, 3 })
        {
            vm.SelectedResource = resource;
            Assert.Equal("_Total", vm.SelectedDisk); Assert.Same(nic, vm.Interfaces[1]); Assert.True(nic.IsSelected);
            Assert.Equal(points, vm.History.ToArray());
        }
        Assert.True(vm.IsTransfer); Assert.False(vm.ShowRanking); Assert.Contains("byte/s", vm.ResourceScope);
        vm.SelectedResource = 1; Assert.Contains("fisica", vm.ResourceScope); Assert.Contains("Working Set", vm.RankingTitle);
        vm.SelectedResource = 99; Assert.Equal(1, vm.SelectedResource);
        Assert.Equal(0, monitor.Refreshes); Assert.Equal(0, monitor.Starts); Assert.Equal(0, monitor.Pauses);
    }

    [Fact]
    public Task StatusAndRankingRoutesPreserveExactIdentityAndExplicitSortScope() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var dispatcher = new TestDispatcher(); var vm = new MainViewModel(monitor, dispatcher);
        vm.Start(); var process = ProcessCpuSamplerTests.Sample(42); var snapshot = ProcessManagerTests.Snapshot([process]); monitor.Emit(1, snapshot);
        vm.ShowCpuResourcesCommand.Execute(null); Assert.True(vm.IsPerformanceActive); Assert.Equal(0, vm.Performance.SelectedResource);
        vm.ShowMemoryResourcesCommand.Execute(null); Assert.Equal(1, vm.Performance.SelectedResource);
        vm.Processes.SearchText = "unrelated"; vm.Processes.RuntimeFilter = "Non identificato";
        vm.ShowResourceProcessesCommand.Execute(null);
        Assert.True(vm.IsProcessesActive); Assert.Empty(vm.Processes.SearchText); Assert.Equal("Tutti", vm.Processes.RuntimeFilter); Assert.Null(vm.Processes.SelectedRow);
        Assert.Equal(new SortDescription(nameof(ProcessRowViewModel.WorkingSetBytes), ListSortDirection.Descending), Assert.Single(vm.Processes.Processes.SortDescriptions));
        var ranked = Assert.Single(vm.Summary.TopMemory); vm.Summary.OpenProcessCommand.Execute(ranked); Assert.Equal(process.Identity, vm.Processes.SelectedRow?.Identity);
        monitor.Emit(2, ProcessManagerTests.Snapshot([process with { CreatedAt = process.CreatedAt!.Value.AddTicks(1) }]));
        vm.Summary.OpenProcessCommand.Execute(ranked); Assert.Null(vm.Processes.SelectedRow); Assert.Contains("nessuna selezione", vm.Processes.Notice);
        vm.ShowCpuResourcesCommand.Execute(null); vm.ShowResourceProcessesCommand.Execute(null);
        Assert.Equal(nameof(ProcessRowViewModel.CpuPercent), Assert.Single(vm.Processes.Processes.SortDescriptions).PropertyName);
        Assert.Equal(1, monitor.Starts); Assert.Equal(0, monitor.Refreshes); vm.StopAsync().GetAwaiter().GetResult();
    });
}
