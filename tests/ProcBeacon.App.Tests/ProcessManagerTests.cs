using System.ComponentModel;
using System.Net.NetworkInformation;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.Tests;

public sealed class ProcessManagerTests
{
    internal static PortSnapshot Snapshot(IEnumerable<ProcessSnapshot> processes, bool partial = false,
        double? cpu = 25, string? error = null)
    {
        var items = processes.ToArray();
        CollectionIssue[] issues = partial ? [new("Process.ExecutablePath", CollectionIssueKind.AccessDenied, "denied", 42, 5),
            new("Tcp/IPv4.State", CollectionIssueKind.InformationUnavailable, "Fixture QA: native state 0.", NativeErrorCode: 0)] : [];
        var inventory = new ProcessInventory(items.Select(p => new ProcessReading(p, new(cpu, cpu is null ? "Primo campione" : "CPU macchina"))),
            issues, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, error);
        return new(items.Select(p => Samples.Entry(pid: p.ProcessId, state: partial ? TcpState.Unknown : TcpState.Established) with { Process = p }),
            issues, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, inventory, !partial);
    }

    [Theory]
    [InlineData(null, "n/d")]
    [InlineData(-1L, "n/d")]
    [InlineData(0L, "MiB")]
    [InlineData(1048576L, "MiB")]
    [InlineData(1073741824L, "GiB")]
    public void WorkingSetFormattingUsesExplicitUnitsWithoutTurningMissingIntoZero(long? bytes, string unit) =>
        Assert.Contains(unit, ProcessDisplay.Memory(bytes));

    [Theory]
    [InlineData("worker", true)]
    [InlineData("WORK", true)]
    [InlineData("42", true)]
    [InlineData(" pid:42 ", true)]
    [InlineData("4", false)]
    [InlineData("pid:worker", false)]
    [InlineData("missing", false)]
    public Task ProcessSearchUsesNamesOrExactNumericPids(string query, bool match) => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var vm = new MainViewModel(monitor, new TestDispatcher());
        monitor.Emit(1, Snapshot([ProcessCpuSamplerTests.Sample()]));
        vm.Processes.SearchText = query;
        Assert.Equal(match, !vm.Processes.IsEmpty);
        Assert.Equal(0, monitor.Refreshes);
    });

    [Fact]
    public Task SortingAndSelectionFollowTheSameIdentityAndUpdateCpuAndMemoryNumerically() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var vm = new MainViewModel(monitor, new TestDispatcher());
        var first = ProcessCpuSamplerTests.Sample(); var second = ProcessCpuSamplerTests.Sample(pid: 100) with { WorkingSetBytes = 99 };
        monitor.Emit(1, Snapshot([first, second]));
        var row = vm.Processes.Processes.Cast<ProcessRowViewModel>().Single(r => r.ProcessId == 42);
        vm.Processes.SelectedRow = row;
        vm.Processes.Processes.SortDescriptions.Clear();
        vm.Processes.Processes.SortDescriptions.Add(new(nameof(ProcessRowViewModel.WorkingSetBytes), ListSortDirection.Descending));
        Assert.Equal(42, vm.Processes.Processes.Cast<ProcessRowViewModel>().First().ProcessId);
        monitor.Emit(2, Snapshot([first with { WorkingSetBytes = 1 }, second], cpu: 50));
        Assert.Same(row, vm.Processes.SelectedRow);
        Assert.Equal(50d, row.CpuPercent);
        Assert.Equal(100, vm.Processes.Processes.Cast<ProcessRowViewModel>().First().ProcessId);
        monitor.Emit(3, Snapshot([first with { CreatedAt = first.CreatedAt!.Value.AddSeconds(1) }, second]));
        Assert.Null(vm.Processes.SelectedRow);
        Assert.DoesNotContain(row, vm.Processes.Processes.Cast<ProcessRowViewModel>());
    });

    [Fact]
    public Task WeakIdentityAndExitedRowsLoseSelectionInsteadOfReusingDetails() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var vm = new MainViewModel(monitor, new TestDispatcher());
        var unknown = ProcessCpuSamplerTests.Sample() with { CreatedAt = null, Name = null, ExecutablePath = null, WorkingSetBytes = null };
        monitor.Emit(1, Snapshot([unknown], partial: true, cpu: null));
        var row = Assert.Single(vm.Processes.Processes.Cast<ProcessRowViewModel>());
        vm.Processes.SelectedRow = row;
        Assert.Equal("n/d", row.CpuText); Assert.Equal("n/d", row.MemoryText);
        Assert.False(vm.Processes.CopyNameCommand.CanExecute(null));
        Assert.False(vm.Processes.CopyPathCommand.CanExecute(null));
        Assert.Contains("non verificabile", row.AvailabilityText);
        Assert.Contains(row.Issues, issue => issue.NativeErrorCode == 5);
        monitor.Emit(2, Snapshot([unknown], partial: true));
        Assert.Null(vm.Processes.SelectedRow);
        monitor.Emit(3, Snapshot([]));
        Assert.True(vm.Processes.IsEmpty);
    });

    [Fact]
    public Task NavigationDoesNotCreateSchedulersAndGuardsPortFiltersAgainstPidReuse() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var vm = new MainViewModel(monitor, new TestDispatcher()); vm.Start();
        var process = ProcessCpuSamplerTests.Sample();
        monitor.Emit(1, Snapshot([process]));
        vm.SelectedRow = Assert.Single(vm.Ports.Cast<PortRowViewModel>());
        vm.InspectProcessCommand.Execute(null);
        Assert.True(vm.IsProcessesActive); Assert.Equal(process.Identity, vm.Processes.SelectedRow!.Identity);
        vm.Processes.ShowPortsCommand.Execute(null);
        Assert.True(vm.IsPortsActive); Assert.Equal("pid:42", vm.SearchText);
        Assert.Single(vm.Ports.Cast<object>());
        for (int index = 0; index < 20; index++) { vm.ShowProcessesCommand.Execute(null); vm.ShowPortsCommand.Execute(null); }
        Assert.Equal(1, monitor.Starts); Assert.Equal(0, monitor.Refreshes);
        monitor.Emit(2, Snapshot([process with { CreatedAt = process.CreatedAt!.Value.AddSeconds(1) }]));
        Assert.Empty(vm.Ports.Cast<object>());
        vm.ClearFiltersCommand.Execute(null);
        Assert.Single(vm.Ports.Cast<object>());
        vm.Processes.ToggleMonitoringCommand.Execute(null);
        Assert.Equal(1, monitor.Pauses);
        monitor.Emit(3, state: MonitorState.Paused);
        Assert.True(vm.Processes.IsPaused); Assert.True(vm.IsPaused);
    });

    [Fact]
    public Task UnverifiedPortIdentityDoesNotAutomaticallySelectACurrentProcessWithTheSamePid() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var vm = new MainViewModel(monitor, new TestDispatcher());
        var snapshot = Snapshot([ProcessCpuSamplerTests.Sample()]);
        monitor.Emit(1, new(snapshot.Entries.Select(e => e with { Process = null }), [], snapshot.CapturedAt, snapshot.CompletedAt, snapshot.Processes));
        vm.SelectedRow = Assert.Single(vm.Ports.Cast<PortRowViewModel>());
        vm.InspectProcessCommand.Execute(null);
        Assert.Null(vm.Processes.SelectedRow);
        Assert.Contains("nessuna selezione", vm.Processes.Notice);
    });

    [Fact]
    public Task PartialEndpointsAndProcessFailuresPreserveReliabilityAndTheLastProcessSnapshot() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var vm = new MainViewModel(monitor, new TestDispatcher());
        monitor.Emit(1, Snapshot([ProcessCpuSamplerTests.Sample()], partial: true));
        var row = Assert.Single(vm.Processes.Processes.Cast<ProcessRowViewModel>());
        Assert.Equal("1 *", row.EndpointCountText);
        Assert.Contains("parziale", row.CorrelationDescription);
        Assert.Equal("Unknown", Assert.Single(row.EndpointRows).StateText);
        Assert.True(vm.Processes.IsPartial);
        monitor.Emit(2, Snapshot([], error: "collector failed"));
        Assert.Equal("Errore", vm.Processes.StatusText);
        Assert.Same(row, Assert.Single(vm.Processes.Processes.Cast<ProcessRowViewModel>()));
        monitor.Emit(3, Snapshot([ProcessCpuSamplerTests.Sample()]));
        Assert.False(vm.Processes.HasError);
    });

    [Fact]
    public Task QueuedStaleCallbacksAndUpdatesAfterStopCannotChangeEitherView() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var dispatcher = new TestDispatcher { Queue = true };
        var vm = new MainViewModel(monitor, dispatcher);
        monitor.Emit(1, Snapshot([ProcessCpuSamplerTests.Sample(pid: 1)]));
        monitor.Generation = 2;
        monitor.Emit(2, Snapshot([ProcessCpuSamplerTests.Sample(pid: 2)]));
        dispatcher.Drain(reverse: true);
        Assert.Equal(2, Assert.Single(vm.Processes.Processes.Cast<ProcessRowViewModel>()).ProcessId);
        monitor.Emit(3, Snapshot([ProcessCpuSamplerTests.Sample(pid: 3)]));
        vm.StopAsync().GetAwaiter().GetResult(); dispatcher.Drain();
        Assert.Equal(2, Assert.Single(vm.Processes.Processes.Cast<ProcessRowViewModel>()).ProcessId);
    });

    [Fact]
    public void ConflictingProcessIdentityDoesNotReceiveAnotherIncarnationsEndpoints()
    {
        var snapshot = Snapshot([ProcessCpuSamplerTests.Sample()]);
        var process = ProcessCpuSamplerTests.Sample(created: 1);
        var association = ProcessCorrelation.Associate(process, snapshot, snapshot.Entries);
        Assert.False(association.Available); Assert.Empty(association.Entries);
    }

    [Fact]
    public Task IndependentPanelsAndUnchangedSnapshotsDoNotResetTheProcessView() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var vm = new MainViewModel(monitor, new TestDispatcher());
        var snapshot = Snapshot([ProcessCpuSamplerTests.Sample()]);
        monitor.Emit(1, snapshot);
        vm.Processes.IsCompactLayout = true;
        vm.Processes.SelectedRow = Assert.Single(vm.Processes.Processes.Cast<ProcessRowViewModel>());
        vm.Processes.IssuesExpanded = true;
        Assert.True(vm.Processes.DetailsExpanded);
        vm.Processes.DetailsExpanded = true;
        Assert.True(vm.Processes.IssuesExpanded);
        int resets = 0;
        int presentationChanges = 0;
        vm.Processes.SelectedRow!.PropertyChanged += (_, args) => { if (args.PropertyName is nameof(ProcessRowViewModel.Runtime) or nameof(ProcessRowViewModel.WorkspaceService)) presentationChanges++; };
        vm.Processes.Processes.CollectionChanged += (_, args) => { if (args.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++; };
        monitor.Emit(2, snapshot);
        Assert.Equal(0, resets);
        Assert.Equal(0, presentationChanges);
    });

    [Fact]
    public Task CpuAndPidSortUseValuesRatherThanFormattedStrings() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var vm = new MainViewModel(monitor, new TestDispatcher());
        var snapshot = Snapshot([ProcessCpuSamplerTests.Sample(pid: 9), ProcessCpuSamplerTests.Sample(pid: 100)]);
        var inventory = new ProcessInventory(snapshot.Processes!.Entries.Select((entry, index) => entry with { Cpu = new(index == 0 ? 9 : 80, "measured") }), [], snapshot.CapturedAt, snapshot.CompletedAt);
        monitor.Emit(1, new(snapshot.Entries, [], snapshot.CapturedAt, snapshot.CompletedAt, inventory));
        vm.Processes.Processes.SortDescriptions.Clear();
        vm.Processes.Processes.SortDescriptions.Add(new(nameof(ProcessRowViewModel.CpuPercent), ListSortDirection.Descending));
        Assert.Equal(100, vm.Processes.Processes.Cast<ProcessRowViewModel>().First().ProcessId);
        vm.Processes.Processes.SortDescriptions.Clear();
        vm.Processes.Processes.SortDescriptions.Add(new(nameof(ProcessRowViewModel.ProcessId), ListSortDirection.Ascending));
        Assert.Equal(9, vm.Processes.Processes.Cast<ProcessRowViewModel>().First().ProcessId);
    });
}
