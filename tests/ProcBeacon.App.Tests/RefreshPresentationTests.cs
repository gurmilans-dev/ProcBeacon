using System.Collections.Specialized;
using System.ComponentModel;
using System.Net.NetworkInformation;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.Tests;

public sealed class RefreshPresentationTests
{
    [Fact]
    public Task RepeatedSnapshotsDoNotResetTheViewOrUnchangedIssues() => Sta.Run(() =>
    {
        var monitor = new TestMonitor();
        var vm = new MainViewModel(monitor, new TestDispatcher());
        var entry = Samples.Entry();
        var issue = new CollectionIssue("Tcp/IPv4.State", CollectionIssueKind.InformationUnavailable, "native state 0");
        monitor.Emit(1, new([entry], [issue], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        int resets = 0, issuesNotifications = 0;
        vm.Ports.CollectionChanged += (_, e) => { if (e.Action == NotifyCollectionChangedAction.Reset) resets++; };
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.Issues)) issuesNotifications++; };
        for (int sequence = 2; sequence <= 100; sequence++)
            monitor.Emit(sequence, new([entry with { Process = entry.Process! with { WorkingSetBytes = sequence } }],
                [issue with { }], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        Assert.Equal(0, resets);
        Assert.Equal(0, issuesNotifications);
        Assert.Same(issue, Assert.Single(vm.Issues));
        Assert.Equal(8080, Assert.Single(vm.Ports.Cast<PortRowViewModel>()).LocalPort);
    });

    [Fact]
    public void RowNotificationsDescribeVisibleChangesWithoutInvalidatingEveryCell()
    {
        var entry = Samples.Entry();
        var row = new PortRowViewModel(entry);
        var properties = new List<string?>();
        row.PropertyChanged += (_, e) => properties.Add(e.PropertyName);
        row.Update(entry with { Process = entry.Process! with { WorkingSetBytes = 987654 } });
        Assert.Empty(properties);
        row.Update(entry with { Endpoint = entry.Endpoint with { State = TcpState.Unknown } });
        Assert.Contains(nameof(row.StateText), properties);
        Assert.Contains(nameof(row.StateDescription), properties);
        Assert.Contains(nameof(row.HasStateAnomaly), properties);
        Assert.DoesNotContain(nameof(row.LocalPort), properties);
        Assert.DoesNotContain(nameof(row.ProcessId), properties);
        Assert.DoesNotContain(string.Empty, properties);
    }

    [Fact]
    public Task ChangedProcessNamesStillUpdateFilterMembershipAndSorting() => Sta.Run(() =>
    {
        var monitor = new TestMonitor();
        var vm = new MainViewModel(monitor, new TestDispatcher());
        var first = Samples.Entry(100, name: "alpha");
        var second = Samples.Entry(200, name: "zulu");
        monitor.Emit(1, new([first, second], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        vm.SearchText = "zulu";
        var renamed = first with { Process = first.Process! with { Name = "zulu-new" } };
        monitor.Emit(2, new([renamed, second], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        Assert.Equal(2, vm.Ports.Cast<object>().Count());
        vm.SearchText = string.Empty;
        vm.Ports.SortDescriptions.Clear();
        vm.Ports.SortDescriptions.Add(new(nameof(PortRowViewModel.ProcessName), ListSortDirection.Ascending));
        Assert.Equal(200, vm.Ports.Cast<PortRowViewModel>().First().LocalPort);
        monitor.Emit(3, new([first, second], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        Assert.Equal(100, vm.Ports.Cast<PortRowViewModel>().First().LocalPort);
        Assert.Equal(0, monitor.Refreshes);
    });

    [Fact]
    public Task ChangedTcpStatesStillUpdateTheSelectedStateSort() => Sta.Run(() =>
    {
        var monitor = new TestMonitor();
        var vm = new MainViewModel(monitor, new TestDispatcher());
        var first = Samples.Entry(100, state: TcpState.Established);
        var second = Samples.Entry(200, state: TcpState.Listen);
        monitor.Emit(1, new([first, second], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        vm.Ports.SortDescriptions.Clear();
        vm.Ports.SortDescriptions.Add(new(nameof(PortRowViewModel.StateText), ListSortDirection.Ascending));
        Assert.Equal(100, vm.Ports.Cast<PortRowViewModel>().First().LocalPort);
        monitor.Emit(2, new([first with { Endpoint = first.Endpoint with { State = TcpState.Unknown } }, second],
            [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        Assert.Equal(200, vm.Ports.Cast<PortRowViewModel>().First().LocalPort);
        Assert.Equal("Unknown", vm.Ports.Cast<PortRowViewModel>().Last().StateText);
    });
}
