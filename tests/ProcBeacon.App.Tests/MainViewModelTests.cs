using System.ComponentModel;
using System.Net.NetworkInformation;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.Tests;

public sealed class MainViewModelTests
{
    [Fact]
    public Task SharedSnapshotWithNetworkFailureKeepsTheLastUsablePortRows() => Sta.Run(() =>
    {
        var monitor = new TestMonitor();
        var vm = new MainViewModel(monitor, new TestDispatcher());
        monitor.Emit(1, Samples.Snapshot());
        monitor.Emit(2, new([], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, networkError: "network failed"));
        Assert.Equal("Errore", vm.StatusText);
        Assert.Contains("network failed", vm.StatusDescription);
        Assert.Single(vm.Ports.Cast<object>());
    });

    [Theory]
    [InlineData("8080", true)]
    [InlineData("443", true)]
    [InlineData("42", true)]
    [InlineData(" port:443 ", true)]
    [InlineData("pid:42", true)]
    [InlineData("DOTNET", true)]
    [InlineData("pid:8080", false)]
    [InlineData("port:42", false)]
    [InlineData("9000", false)]
    [InlineData("pid:no", false)]
    public void SearchUsesExactPortOrPidAndCaseInsensitiveProcessNames(string search, bool expected) =>
        Assert.Equal(expected, PortFilter.Matches(new(Samples.Entry()), search, ProtocolFilter.All, IpFamilyFilter.All));

    [Fact]
    public Task FiltersUseTheCurrentSnapshotWithoutRequestingANewScan() => Sta.Run(() =>
    {
        var monitor = new TestMonitor();
        var vm = new MainViewModel(monitor, new TestDispatcher());
        var entries = new[] { Samples.Entry(8080), Samples.Entry(5353, protocol: TransportProtocol.Udp, ipv6: true) };
        monitor.Emit(1, new(entries, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        vm.SelectedProtocol = ProtocolFilter.Udp;
        vm.SelectedFamily = IpFamilyFilter.Ipv6;
        Assert.Equal(5353, Assert.Single(vm.Ports.Cast<PortRowViewModel>()).LocalPort);
        vm.SearchText = "8080";
        Assert.True(vm.IsEmpty);
        vm.ClearFiltersCommand.Execute(null);
        Assert.Equal(2, vm.Ports.Cast<object>().Count());
        Assert.Equal(0, monitor.Refreshes);
    });

    [Fact]
    public Task PortAndPidSortingIsNumericAndUserSortingSurvivesRefresh() => Sta.Run(() =>
    {
        var monitor = new TestMonitor();
        var vm = new MainViewModel(monitor, new TestDispatcher());
        var entries = new[] { Samples.Entry(100, 100), Samples.Entry(9, 2), Samples.Entry(80, 10) };
        var snapshot = new PortSnapshot(entries, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        monitor.Emit(1, snapshot);
        Assert.Equal(new[] { 9, 80, 100 }, vm.Ports.Cast<PortRowViewModel>().Select(r => r.LocalPort));
        vm.Ports.SortDescriptions.Clear();
        vm.Ports.SortDescriptions.Add(new(nameof(PortRowViewModel.ProcessId), ListSortDirection.Descending));
        monitor.Emit(2, snapshot);
        Assert.Equal(new int?[] { 100, 10, 2 }, vm.Ports.Cast<PortRowViewModel>().Select(r => r.ProcessId));
    });

    [Fact]
    public Task PartialSnapshotRetainsIssuesAndUnknownIsNotListen() => Sta.Run(() =>
    {
        var monitor = new TestMonitor();
        var vm = new MainViewModel(monitor, new TestDispatcher());
        var issue = new CollectionIssue("Tcp/IPv4.State", CollectionIssueKind.InformationUnavailable, "native state 0");
        var entry = Samples.Entry(state: TcpState.Unknown);
        monitor.Emit(1, new([entry], [issue], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow), MonitorState.Partial);
        Assert.Equal("Parziale", vm.StatusText);
        Assert.True(vm.HasIssues);
        Assert.Same(issue, Assert.Single(vm.Issues));
        var row = Assert.Single(vm.Ports.Cast<PortRowViewModel>());
        Assert.Equal("Unknown", row.StateText);
        Assert.True(row.HasStateAnomaly);
        Assert.Contains("0", row.StateDescription);
    });

    [Fact]
    public Task QueuedObsoleteGenerationAndOutOfOrderUpdatesCannotOverwriteNewData() => Sta.Run(() =>
    {
        var monitor = new TestMonitor();
        var dispatcher = new TestDispatcher { Queue = true };
        var vm = new MainViewModel(monitor, dispatcher);
        monitor.Emit(1, Samples.Snapshot(1000));
        monitor.Generation = 2;
        monitor.Emit(2, state: MonitorState.Scanning);
        monitor.Emit(3, Samples.Snapshot(2000));
        dispatcher.Drain(reverse: true);
        Assert.Equal(2000, Assert.Single(vm.Ports.Cast<PortRowViewModel>()).LocalPort);
        Assert.False(vm.IsScanning);
    });

    [Fact]
    public Task ExistingRowsSelectionAndDuplicateEndpointsArePreserved() => Sta.Run(() =>
    {
        var monitor = new TestMonitor();
        var vm = new MainViewModel(monitor, new TestDispatcher());
        var entry = Samples.Entry();
        monitor.Emit(1, new([entry, entry], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        var original = vm.Ports.Cast<PortRowViewModel>().ToArray();
        vm.SelectedRow = original[1];
        var changed = entry with { Process = entry.Process! with { Name = "updated" } };
        monitor.Emit(2, new([changed, changed], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        Assert.Same(original[1], vm.SelectedRow);
        Assert.Equal("updated", vm.SelectedRow.ProcessName);
        Assert.Equal(original, vm.Ports.Cast<PortRowViewModel>());
    });

    [Fact]
    public Task ErrorsKeepThePreviousSnapshotAndAreVisibleUntilRecovery() => Sta.Run(() =>
    {
        var monitor = new TestMonitor();
        var vm = new MainViewModel(monitor, new TestDispatcher());
        monitor.Emit(1, Samples.Snapshot(8080));
        monitor.Emit(2, state: MonitorState.Error, error: "access failure");
        Assert.Equal("Errore", vm.StatusText);
        Assert.Contains("access failure", vm.StatusDescription);
        Assert.Equal(8080, Assert.Single(vm.Ports.Cast<PortRowViewModel>()).LocalPort);
        monitor.Emit(3, Samples.Snapshot(9000));
        Assert.False(vm.HasError);
        Assert.Equal("Completa", vm.StatusText);
    });

    [Fact]
    public Task StopDiscardsAlreadyQueuedDispatcherWork() => Sta.Run(() =>
    {
        var monitor = new TestMonitor();
        var dispatcher = new TestDispatcher { Queue = true };
        var vm = new MainViewModel(monitor, dispatcher);
        monitor.Emit(1, Samples.Snapshot());
        vm.StopAsync().GetAwaiter().GetResult();
        dispatcher.Drain();
        Assert.Empty(vm.Ports.Cast<object>());
    });

    [Fact]
    public void UnknownAbsentAndUnavailableAreDifferentPresentations()
    {
        var unknown = new PortRowViewModel(Samples.Entry(state: TcpState.Unknown));
        var udp = new PortRowViewModel(Samples.Entry(pid: null, protocol: TransportProtocol.Udp));
        var unavailable = new PortRowViewModel(Samples.Entry(state: null, name: null));
        Assert.Equal("Unknown", unknown.StateText);
        Assert.Equal("—", udp.StateText);
        Assert.Equal("—", udp.RemoteAddress);
        Assert.Equal("n/d", udp.ProcessIdText);
        Assert.Equal("n/d", unavailable.StateText);
        Assert.Equal("n/d", unavailable.ProcessNameText);
    }

    [Fact]
    public Task EmptyFailedCollectionIsNotPresentedAsAFilterWithoutResults() => Sta.Run(() =>
    {
        var monitor = new TestMonitor();
        var vm = new MainViewModel(monitor, new TestDispatcher());
        monitor.Emit(1, state: MonitorState.Error, error: "collection failed");
        Assert.Contains("Nessuno snapshot", vm.EmptyText);
        var issue = new CollectionIssue("Tcp/IPv4", CollectionIssueKind.AccessDenied, "denied");
        monitor.Emit(2, new([], [issue], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow), MonitorState.Partial);
        Assert.Contains("segnalazioni", vm.EmptyText);
        Assert.Equal("Parziale", vm.StatusText);
    });

    [Fact]
    public Task PausingKeepsThePartialSnapshotIndicatorAndItsIssues() => Sta.Run(() =>
    {
        var monitor = new TestMonitor();
        var vm = new MainViewModel(monitor, new TestDispatcher());
        var issue = new CollectionIssue("Tcp/IPv4.State", CollectionIssueKind.InformationUnavailable, "state 0");
        monitor.Emit(1, Samples.Snapshot(8080, issue), MonitorState.Partial);
        monitor.Emit(2, state: MonitorState.Paused);
        Assert.True(vm.IsPaused);
        Assert.Equal("Parziale", vm.StatusText);
        Assert.Single(vm.Issues);
        Assert.Equal("Riprendi", vm.MonitoringButtonText);
    });
}
