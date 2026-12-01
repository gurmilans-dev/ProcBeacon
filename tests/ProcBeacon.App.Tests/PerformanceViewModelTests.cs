using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Models;
using static ProcBeacon.App.Tests.SystemPerformanceSamplerTests;

namespace ProcBeacon.App.Tests;

public sealed class PerformanceViewModelTests
{
    internal static PortSnapshot Snapshot(SystemPerformanceSample sample, SystemPerformanceSampler? sampler = null) =>
        new([], [], sample.CapturedAt, sample.CapturedAt, performance: (sampler ?? new()).Sample(sample, default));
    private static void Apply(PerformanceViewModel vm, PortSnapshot snapshot, long sequence = 1) =>
        vm.Apply(new(1, sequence, MonitorState.Complete, snapshot));

    [Fact]
    public void DefaultIsOneCandidateAndMissingSelectedInterfaceInvalidatesWholeAggregate()
    {
        var vm = new PerformanceViewModel(new TestMonitor());
        var sampler = new SystemPerformanceSampler();
        Apply(vm, Snapshot(Sample(1, Network(1), Network(1, id: "virtual-layer")), sampler));
        Assert.Single(vm.Interfaces, row => row.IsSelected);
        Apply(vm, Snapshot(Sample(2, Network(2, 1124), Network(2, 2148, id: "virtual-layer")), sampler));
        Assert.Contains("1", vm.Receive);
        Assert.Equal(1024d, vm.History[^1].Receive);
        vm.Interfaces[1].IsSelected = true;
        Assert.All(vm.History, point => Assert.Null(point.Receive));
        Apply(vm, Snapshot(Sample(3, Network(3, 2148), Network(3, 4196, id: "virtual-layer")), sampler));
        Assert.Equal(3072d, vm.History[^1].Receive);
        Apply(vm, Snapshot(Sample(4, Network(4, 3172)), sampler));
        Assert.Equal(2, vm.Interfaces.Count);
        Assert.Null(vm.History[^1].Receive);
        Assert.Contains("n/d", vm.Receive);
        vm.Interfaces[1].IsSelected = false;
        Assert.DoesNotContain("n/d", vm.Receive);
    }

    [Fact]
    public void ChangingDiskScopeClearsOnlyDiskHistoryAndMissingInstanceIsNotReassigned()
    {
        var vm = new PerformanceViewModel(new TestMonitor());
        var sample = Sample(1);
        Apply(vm, Snapshot(sample));
        Assert.Equal("0 Fixture QA", vm.SelectedDisk);
        Assert.Equal(1024d, vm.History[^1].DiskRead);
        vm.SelectedDisk = "_Total";
        Assert.All(vm.History, point => Assert.Null(point.DiskRead));
        Assert.Equal(25d, vm.History[^1].Cpu);
        Apply(vm, Snapshot(Sample(2)));
        Assert.Equal("_Total", vm.SelectedDisk);
        Assert.Contains("n/d", vm.DiskRead);
        Assert.Null(vm.History[^1].DiskRead);
    }

    [Fact]
    public void DuplicateSnapshotsAndStateOnlyNotificationsDoNotDuplicateHistoryOrInventZeros()
    {
        var monitor = new TestMonitor(); var vm = new PerformanceViewModel(monitor);
        var snapshot = Snapshot(Sample(1, Network(1)));
        Apply(vm, snapshot); Apply(vm, snapshot, 2);
        vm.Apply(new(1, 3, MonitorState.Paused));
        Assert.Single(vm.History); Assert.Null(vm.History[0].Receive);
        Assert.Contains("Sospeso", vm.Status);
        vm.ToggleCommand.Execute(null); Assert.Equal(1, monitor.Refreshes);
        vm.Apply(new(1, 4, MonitorState.Error)); Assert.Contains("Errore", vm.Status);
        vm.Apply(new(1, 4, MonitorState.Error, Error: "fixture failure"));
        Assert.Contains("dati precedenti", vm.Status); Assert.Single(vm.History);
        Apply(vm, Snapshot(Sample(2)), 5);
        Assert.True(vm.History[^1].BreakBefore);
    }

    [Fact]
    public void InitialDiskFailurePreservesErrorInsteadOfShowingUnknownOrZero()
    {
        var vm = new PerformanceViewModel(new TestMonitor());
        vm.Apply(new(1, 1, MonitorState.Error)); Assert.Contains("nessun campione", vm.Status);
        Assert.Empty(vm.History);
        var error = MetricReading.Missing(MetricStatus.Error, "fixture provider failure");
        var sample = Sample(1);
        Apply(vm, Snapshot(new(sample.CapturedAt, sample.Timestamp, error, sample.Memory,
            [new("PhysicalDisk", error, error, error)], [], sample.Hardware, [])));
        Assert.Null(vm.SelectedDisk);
        Assert.Contains("Errore", vm.DiskRead);
        Assert.Null(vm.History[^1].DiskRead);
    }

    [Theory]
    [InlineData(1024d, "KiB")]
    [InlineData(1048576d, "MiB")]
    [InlineData(1073741824d, "GiB")]
    public void UsesBinaryUnitsAndPreservesRealZero(double bytes, string unit)
    {
        Assert.Contains(unit, MetricText.Bytes(bytes));
        Assert.DoesNotContain("n/d", MetricText.Rate(MetricReading.Known(0, "zero")));
        Assert.Contains("Primo campione", MetricText.Rate(MetricReading.Missing(MetricStatus.FirstSample, "missing")));
    }

    [Fact]
    public Task AllThreePagesShareOneSubscriptionAndRejectStaleAndStoppedPerformanceFrames() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var dispatcher = new TestDispatcher { Queue = true };
        var main = new MainViewModel(monitor, dispatcher);
        main.Start();
        for (int index = 0; index < 20; index++)
        { main.ShowPerformanceCommand.Execute(null); main.ShowProcessesCommand.Execute(null); main.ShowPortsCommand.Execute(null); }
        Assert.Equal(1, monitor.Starts); Assert.Equal(0, monitor.Refreshes);
        monitor.Emit(1, Snapshot(Sample(1))); monitor.Emit(2, Snapshot(Sample(2)));
        dispatcher.Drain(reverse: true);
        Assert.Equal(Stamp(2), Assert.Single(main.Performance.History).Timestamp);
        monitor.Emit(3, Snapshot(Sample(3))); monitor.Generation++;
        dispatcher.Drain(); Assert.Single(main.Performance.History);
        main.ShowPerformanceCommand.Execute(null);
        Assert.True(main.IsPerformanceActive); Assert.False(main.IsPortsActive); Assert.False(main.IsProcessesActive);
        main.StopAsync().GetAwaiter().GetResult();
        monitor.Emit(4, Snapshot(Sample(4))); dispatcher.Drain();
        Assert.Single(main.Performance.History);
    });
}
