using System.Net;
using System.Net.NetworkInformation;
using System.Windows.Threading;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.Tests;

public sealed class GlobalSearchNavigationTests
{
    internal sealed class InlineSearch : IGlobalSearchService
    {
        internal GlobalSearchResponse? Override;
        public Task<GlobalSearchResponse> SearchAsync(GlobalSearchSource source, string query, CancellationToken token) =>
            Task.FromResult(Override ?? new GlobalSearchService().Search(source, query, token));
    }
    internal static MainViewModel Create(TestMonitor monitor, InlineSearch? search = null)
    {
        var provider = new DisabledWorkspaceProvider(); var store = new MemoryWorkspaceStore();
        store.SaveAsync(WorkspaceCoordinatorTests.Config(false), default).GetAwaiter().GetResult();
        var workspaces = new WorkspaceViewModel(new(provider, provider, provider), store, new WpfUiDispatcher(Dispatcher.CurrentDispatcher));
        var vm = new MainViewModel(monitor, new TestDispatcher(), new ProcessMigrationTests.Actions(), workspaces: workspaces, globalSearch: search ?? new());
        vm.Start(); workspaces.StartAsync().GetAwaiter().GetResult(); return vm;
    }
    internal static void Query(MainViewModel vm, string text)
    { vm.GlobalSearch.Open(); vm.GlobalSearch.Query = text; Assert.False(vm.GlobalSearch.IsSearching); }
    internal static void Open(MainViewModel vm, SearchTargetKind kind)
    { vm.GlobalSearch.Selected = Assert.Single(vm.GlobalSearch.Results, r => r.Target.Kind == kind); vm.GlobalSearch.OpenSelectedCommand.Execute(null); }

    [Fact] public Task FiveNodesUseUnfilteredValidatedProjectContextAndReachOnlyTheSelectedIncarnationsEndpoints() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var vm = Create(monitor);
        try
        {
            var snapshot = WorkspaceCoordinatorTests.Snapshot(Enumerable.Range(1, 5).Select(pid => WorkspaceCoordinatorTests.Process(pid)).ToArray());
            monitor.Emit(1, snapshot); var projection = ProcessMigrationTests.Projection(snapshot, revision: 1000);
            projection = projection with { Processes = projection.Processes.Select((p, i) => i == 0 ? p : p with { Association = p.Association with { WorkspaceId = WorkspaceCoordinatorTests.Notes.Id, ServiceId = null } }).ToArray() };
            vm.Processes.ApplyProjection(projection); vm.Processes.SearchText = "no-match";
            Query(vm, "node"); Assert.Equal(5, vm.GlobalSearch.Results.Count);
            Assert.Equal(5, vm.GlobalSearch.Results.Select(r => r.Detail).Distinct().Count());
            vm.GlobalSearch.Query = "node Atlas"; var target = Assert.Single(vm.GlobalSearch.Results); Assert.Equal(1, target.Target.ProcessId);
            vm.GlobalSearch.OpenSelectedCommand.Execute(null); Assert.True(vm.IsProcessesActive); Assert.Equal(WorkspaceCoordinatorTests.Process().Identity, vm.Processes.SelectedRow?.Identity);
            Assert.Equal("pid:1", vm.Processes.SearchText); vm.Processes.ShowPortsCommand.Execute(null);
            Assert.True(vm.IsPortsActive); Assert.Equal(1, Assert.Single(vm.Ports.Cast<PortRowViewModel>()).ProcessId);
            Assert.Equal(1, monitor.Starts); Assert.Equal(0, monitor.Refreshes);
        }
        finally { vm.StopAsync().GetAwaiter().GetResult(); }
    });
    [Fact] public Task LocalPortIncludesAllLocalProtocolsAndFamiliesExcludesRemoteAndBackRestoresFiltersAndInspector() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var vm = Create(monitor);
        try
        {
            var p = WorkspaceCoordinatorTests.Process(5173); var at = DateTimeOffset.UtcNow;
            PortEntry[] entries = [new(new(TransportProtocol.Tcp, IPAddress.Loopback, 5173, IPAddress.Any, 0, TcpState.Unknown, p.ProcessId), p),
                new(new(TransportProtocol.Udp, IPAddress.IPv6Loopback, 5173, null, null, null, p.ProcessId), p),
                new(new(TransportProtocol.Tcp, IPAddress.Loopback, 9000, IPAddress.Loopback, 5173, TcpState.Established, p.ProcessId), p)];
            monitor.Emit(1, new(entries, [], at, at, new([new(p, new(1, "fixture"))], [], at, at), false));
            vm.SearchText = "9000"; vm.SelectedRow = Assert.Single(vm.Ports.Cast<PortRowViewModel>()); vm.PortsInspectorOpen = false;
            Query(vm, "5173"); Assert.Equal(2, vm.GlobalSearch.Results.Count); Open(vm, SearchTargetKind.LocalPort);
            Assert.True(vm.IsPortsActive); Assert.Equal(2, vm.Ports.Cast<PortRowViewModel>().Count()); Assert.Null(vm.SelectedRow); Assert.Null(vm.PortDiagnostics.Selected);
            Assert.False(vm.PortsInspectorOpen);
            Assert.Contains(vm.Ports.Cast<PortRowViewModel>(), r => r.Endpoint.State == TcpState.Unknown);
            Assert.Equal(2, vm.PortDiagnostics.Endpoints.Count); Assert.Contains("locale esatta", vm.NavigationNotice);
            vm.SearchBackCommand.Execute(null); Assert.Equal("9000", vm.SearchText); Assert.Equal(9000, vm.SelectedRow?.Endpoint.LocalPort); Assert.False(vm.PortsInspectorOpen); Assert.False(vm.HasSearchBack);
            vm.SearchText = "port:5173"; Assert.Equal(3, vm.Ports.Cast<PortRowViewModel>().Count()); // Existing local/remote syntax is preserved.
            Assert.Equal(0, monitor.Refreshes);
        }
        finally { vm.StopAsync().GetAwaiter().GetResult(); }
    });
    [Fact] public Task RegistrationGuidsAndSectionsRouteWithoutObservedProcessesAndBackRestoresUnknownScope() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var vm = Create(monitor);
        try
        {
            vm.ShowWorkspacesCommand.Execute(null); vm.Workspaces.ShowUnknownCommand.Execute(null); vm.Workspaces.SearchText = "node"; vm.Workspaces.NodeOnly = true; vm.Workspaces.DetailsExpanded = false;
            Query(vm, "Atlas API"); Open(vm, SearchTargetKind.Service);
            Assert.True(vm.IsWorkspacesActive); Assert.Equal(WorkspaceCoordinatorTests.Atlas.Id, vm.Workspaces.SelectedWorkspace?.Id);
            Assert.Equal(WorkspaceCoordinatorTests.Atlas.Services[0].Id, vm.Workspaces.SelectedServiceFilter); Assert.Null(vm.Workspaces.SelectedProcess);
            vm.SearchBackCommand.Execute(null); Assert.True(vm.Workspaces.IsUnknownScope); Assert.Equal("node", vm.Workspaces.SearchText); Assert.True(vm.Workspaces.NodeOnly); Assert.False(vm.Workspaces.DetailsExpanded);
            Query(vm, "Notes"); Open(vm, SearchTargetKind.Workspace); Assert.Equal(WorkspaceCoordinatorTests.Notes.Id, vm.Workspaces.SelectedWorkspace?.Id);
            foreach (var section in Enum.GetValues<SearchSection>())
            { Query(vm, ""); vm.GlobalSearch.Selected = Assert.Single(vm.GlobalSearch.Results, r => r.Target.Section == section); vm.GlobalSearch.OpenSelectedCommand.Execute(null); Assert.True(section switch { SearchSection.Workspaces => vm.IsWorkspacesActive, SearchSection.Ports => vm.IsPortsActive, SearchSection.Processes => vm.IsProcessesActive, _ => vm.IsPerformanceActive }); }
            Assert.Equal(0, monitor.Refreshes);
        }
        finally { vm.StopAsync().GetAwaiter().GetResult(); }
    });
    [Fact] public Task ActivationRevalidatesPidReuseExitedAndRemovedRegistrationsEvenIfSearchReturnsOldKeys() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var service = new InlineSearch(); var vm = Create(monitor, service);
        try
        {
            var p = WorkspaceCoordinatorTests.Process(42); monitor.Emit(1, WorkspaceCoordinatorTests.Snapshot(p)); Query(vm, "pid:42");
            var old = Assert.Single(vm.GlobalSearch.Results); service.Override = new([old], "fixture stale result");
            monitor.Emit(2, WorkspaceCoordinatorTests.Snapshot(p with { CreatedAt = p.CreatedAt!.Value.AddTicks(1) }));
            vm.GlobalSearch.Selected = old; vm.GlobalSearch.OpenSelectedCommand.Execute(null);
            Assert.True(vm.GlobalSearch.IsOpen); Assert.Contains("identità cambiata", vm.GlobalSearch.NavigationNotice); Assert.Null(vm.Processes.SelectedRow);
            monitor.Emit(3, WorkspaceCoordinatorTests.Snapshot()); vm.GlobalSearch.Selected = old; vm.GlobalSearch.OpenSelectedCommand.Execute(null); Assert.True(vm.GlobalSearch.IsOpen);
            service.Override = null; vm.GlobalSearch.CloseCommand.Execute(null); Query(vm, "Atlas");
            var registration = vm.GlobalSearch.Results.First(r => r.Target.Kind == SearchTargetKind.Workspace);
            // The current catalog changes while the fake search still returns its old registration.
            vm.Workspaces.Catalog.Remove(vm.Workspaces.Catalog.Single(w => w.Id == registration.Target.WorkspaceId));
            service.Override = new([registration], "fixture removed GUID"); vm.GlobalSearch.RefreshSource(); vm.GlobalSearch.Selected = registration; vm.GlobalSearch.OpenSelectedCommand.Execute(null);
            Assert.True(vm.GlobalSearch.IsOpen); Assert.Contains("non più disponibile", vm.GlobalSearch.NavigationNotice);
        }
        finally { vm.StopAsync().GetAwaiter().GetResult(); }
    });
    [Fact] public Task MissingIdentityNavigatesWithoutSelectionAndSnapshotRefreshNeverChoosesAReplacement() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var vm = Create(monitor);
        try
        {
            var p = WorkspaceCoordinatorTests.Process(42) with { CreatedAt = null }; monitor.Emit(1, WorkspaceCoordinatorTests.Snapshot(p));
            Query(vm, "pid:42"); vm.GlobalSearch.OpenSelectedCommand.Execute(null); Assert.True(vm.IsProcessesActive); Assert.Null(vm.Processes.SelectedRow); Assert.Contains("nessuna selezione", vm.Processes.Notice);
            Query(vm, "pid:42"); Assert.NotNull(vm.GlobalSearch.Selected);
            monitor.Emit(2, WorkspaceCoordinatorTests.Snapshot(p with { CreatedAt = DateTimeOffset.UtcNow }));
            Assert.Null(vm.GlobalSearch.Selected); Assert.Contains("non è più disponibile", vm.GlobalSearch.Status); Assert.False(vm.GlobalSearch.OpenSelectedCommand.CanExecute(null));
            monitor.Emit(1, WorkspaceCoordinatorTests.Snapshot(p)); Assert.Null(vm.GlobalSearch.Selected); // Late monitor callback rejected by the existing router.
            monitor.Emit(3, null, MonitorState.Error); Assert.Empty(vm.GlobalSearch.Results); Assert.Contains("sorgenti", vm.GlobalSearch.Status); Assert.Contains("Errore", vm.GlobalSearch.SourceSummary);
        }
        finally { vm.StopAsync().GetAwaiter().GetResult(); }
    });
    [Fact] public Task BackRevalidatesSourceIdentityAndPreservesFiltersWithoutSelectingAReusedPid() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var vm = Create(monitor);
        try
        {
            var p = WorkspaceCoordinatorTests.Process(42); monitor.Emit(1, WorkspaceCoordinatorTests.Snapshot(p));
            vm.Processes.SelectFromPort(42, p.Identity); vm.ShowProcessesCommand.Execute(null); vm.Processes.DetailsExpanded = false; vm.Processes.InspectorTab = 1;
            Query(vm, "System"); Open(vm, SearchTargetKind.Section); Assert.True(vm.IsPerformanceActive);
            monitor.Emit(2, WorkspaceCoordinatorTests.Snapshot(p with { CreatedAt = p.CreatedAt!.Value.AddTicks(1) }));
            vm.SearchBackCommand.Execute(null); Assert.True(vm.IsProcessesActive); Assert.Equal("pid:42", vm.Processes.SearchText); Assert.Null(vm.Processes.SelectedRow);
            Assert.Contains("non più presente", vm.Processes.Notice); Assert.False(vm.Processes.DetailsExpanded); Assert.Equal(1, vm.Processes.InspectorTab);
        }
        finally { vm.StopAsync().GetAwaiter().GetResult(); }
    });
}
