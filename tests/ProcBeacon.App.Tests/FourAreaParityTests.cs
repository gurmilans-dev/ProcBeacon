using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Threading;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Workspaces;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.Tests;
public sealed class FourAreaParityTests
{
    [Fact]
    public Task WorkspaceServiceProcessEndpointAndSearchKeepTheSameIdentityAcrossFourAreas() => Sta.Run(() =>
    {
        var provider = new WorkspaceCoordinatorTests.Provider { Handler = (p, _) => Task.FromResult(p.ProcessId >= 4
            ? WorkspaceProcessContext.Missing(p.Identity!.Value, WorkspaceContextStatus.AccessDenied, "Fixture context unavailable")
            : WorkspaceCoordinatorTests.Provider.Available(p) with { Claims = [new(p.ProcessId == 1 ? WorkspaceCoordinatorTests.Atlas.Id : WorkspaceCoordinatorTests.Notes.Id, p.ProcessId == 1 ? WorkspaceCoordinatorTests.Atlas.Services[0].Id : null, "server.cjs")] }) };
        var store = new MemoryWorkspaceStore(); store.SaveAsync(WorkspaceCoordinatorTests.Config(), default).GetAwaiter().GetResult();
        var workspaces = new WorkspaceViewModel(new(provider, provider, provider), store, new WpfUiDispatcher(Dispatcher.CurrentDispatcher));
        var monitor = new TestMonitor(); var vm = new MainViewModel(monitor, new TestDispatcher(), new ProcessMigrationTests.Actions(), workspaces: workspaces, globalSearch: new GlobalSearchNavigationTests.InlineSearch());
        try
        {
            vm.Start(); workspaces.StartAsync().GetAwaiter().GetResult();
            var snapshot = WorkspaceCoordinatorTests.Snapshot(Enumerable.Range(1, 5).Select(i => WorkspaceCoordinatorTests.Process(i)).ToArray());
            monitor.Emit(1, new(snapshot.Entries, [new("Tcp.State", CollectionIssueKind.InformationUnavailable, "Fixture: stato nativo 0 conservato come Unknown")], snapshot.CapturedAt, snapshot.CompletedAt, snapshot.Processes, false), MonitorState.Partial);
            Until(() => workspaces.Processes.Cast<WorkspaceProcessRow>().Count() == 5 && workspaces.Processes.Cast<WorkspaceProcessRow>().Count(r => r.Association.Kind == WorkspaceAssociationKind.Inferred) == 3);
            Assert.All(vm.Processes.ObservedProcesses, row => Assert.Equal("node", row.Name));
            Assert.Equal(5, vm.Processes.ObservedProcesses.Select(row => row.Identity).Distinct().Count());
            vm.ShowWorkspacesCommand.Execute(null); workspaces.SelectedWorkspace = workspaces.Catalog.Single(w => w.Id == WorkspaceCoordinatorTests.Atlas.Id);
            workspaces.SelectedServiceFilter = WorkspaceCoordinatorTests.Atlas.Services[0].Id;
            var observed = Assert.Single(workspaces.Processes.Cast<WorkspaceProcessRow>()); workspaces.SelectedProcess = observed;
            Assert.Equal(WorkspaceCoordinatorTests.Process().Identity, observed.Identity);
            workspaces.ShowProcessCommand.Execute(null); Assert.True(vm.IsProcessesActive); Assert.Equal(observed.Identity, vm.Processes.SelectedRow?.Identity);
            Assert.Equal("Atlas / API", vm.Processes.SelectedRow?.WorkspaceService);
            vm.Processes.ShowPortsCommand.Execute(null); Assert.True(vm.IsPortsActive); vm.SelectedRow = Assert.Single(vm.Ports.Cast<PortRowViewModel>());
            Assert.Equal(observed.Identity, vm.SelectedRow.ObservedProcess?.Identity); Assert.Contains("Unknown", vm.SelectedRow.StateText); Assert.True(vm.IsPartial);
            Assert.True(vm.PortDiagnostics.OpenWorkspaceCommand.CanExecute(null)); vm.PortDiagnostics.OpenWorkspaceCommand.Execute(null);
            Assert.True(vm.IsWorkspacesActive); Assert.Equal(observed.Identity, workspaces.SelectedProcess?.Identity);
            vm.GlobalSearch.Open(); vm.GlobalSearch.Query = "node Atlas";
            Assert.Equal(observed.Identity, Assert.Single(vm.GlobalSearch.Results).Target.Identity); vm.GlobalSearch.OpenSelectedCommand.Execute(null);
            Assert.True(vm.IsProcessesActive); Assert.Equal(observed.Identity, vm.Processes.SelectedRow?.Identity);
            vm.SearchBackCommand.Execute(null); Assert.True(vm.IsWorkspacesActive); Assert.Equal(observed.Identity, workspaces.SelectedProcess?.Identity);
            workspaces.ShowUnknownCommand.Execute(null); Assert.Equal(2, workspaces.Processes.Cast<WorkspaceProcessRow>().Count());
            Assert.All(workspaces.Processes.Cast<WorkspaceProcessRow>(), r => Assert.Equal(WorkspaceAssociationKind.Unknown, r.Association.Kind));
            vm.ShowMemoryResourcesCommand.Execute(null); vm.ShowResourceProcessesCommand.Execute(null);
            Assert.True(vm.IsProcessesActive); Assert.Empty(vm.Processes.SearchText); Assert.Equal("Tutti", vm.Processes.RuntimeFilter);
            var sort = Assert.Single(vm.Processes.Processes.SortDescriptions); Assert.Equal(nameof(ProcessRowViewModel.WorkingSetBytes), sort.PropertyName); Assert.Equal(ListSortDirection.Descending, sort.Direction);
            // B10: the same retained observations must keep their age/quality in every
            // destination; a failed source must not become fresh global-search results.
            string endpointsTime = vm.LastUpdatedText, inventoryTime = vm.Processes.LastUpdatedText;
            monitor.Emit(2, null, MonitorState.Error, "B10 fixture: raccolta non riuscita");
            Assert.True(vm.HasError); Assert.True(vm.IsPartial); Assert.Equal(endpointsTime, vm.LastUpdatedText);
            Assert.Equal(inventoryTime, vm.Processes.LastUpdatedText); Assert.True(vm.Processes.HasError);
            Assert.Contains("precedenti", vm.Processes.QualitySummary); Assert.Contains("precedenti", vm.PortDiagnostics.Summary);
            Assert.Contains("Errore", vm.Summary.Status);
            Assert.All(vm.Ports.Cast<PortRowViewModel>(), row => Assert.Equal("Unknown", row.StateText));
            Assert.All(workspaces.Processes.Cast<WorkspaceProcessRow>(), row => Assert.Equal(WorkspaceAssociationKind.Unknown, row.Association.Kind));
            vm.GlobalSearch.Open(); vm.GlobalSearch.Query = "port:3001";
            var lookup = Assert.Single(vm.GlobalSearch.Results);
            Assert.Equal(SearchTargetKind.LocalPort, lookup.Target.Kind);
            Assert.Contains("non disponibili", lookup.Detail); Assert.Null(lookup.Target.Identity);
            vm.GlobalSearch.Query = "pid:1";
            Assert.Empty(vm.GlobalSearch.Results); Assert.Contains("Errore", vm.GlobalSearch.SourceSummary);
            Assert.False(vm.GlobalSearch.OpenSelectedCommand.CanExecute(null));
            Assert.Equal(1, monitor.Starts); Assert.Equal(0, monitor.Refreshes);
        }
        finally { vm.StopAsync().GetAwaiter().GetResult(); }
    });
    private static void Until(Func<bool> condition)
    {
        var deadline = Stopwatch.StartNew();
        while (!condition()) { Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); if (deadline.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("Fixture P0 readiness"); Thread.Yield(); }
    }
}
