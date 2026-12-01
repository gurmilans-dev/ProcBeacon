using System.Collections.Concurrent;
using System.Collections.Specialized;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.App.Tests;

public sealed class WorkspaceViewModelTests
{
    [Fact] public Task ServiceFilterSurvivesCatalogRefreshAndDoesNotCarryToAnotherWorkspace() => Sta.Run(() =>
    {
        var provider = new WorkspaceCoordinatorTests.Provider(); var dispatcher = new QueueDispatcher();
        var coordinator = new WorkspaceCoordinator(provider, provider, provider);
        var store = new MemoryWorkspaceStore(); store.SaveAsync(WorkspaceCoordinatorTests.Config(false), default).GetAwaiter().GetResult();
        var vm = new WorkspaceViewModel(coordinator, store, dispatcher); vm.StartAsync().GetAwaiter().GetResult();
        var api = WorkspaceCoordinatorTests.Process(1); var web = WorkspaceCoordinatorTests.Process(2); var notes = WorkspaceCoordinatorTests.Process(3);
        vm.Apply(new(1, 1, MonitorState.Complete, WorkspaceCoordinatorTests.Snapshot(api, web, notes))); dispatcher.Drain();
        coordinator.AssociateAsync(api.Identity!.Value, WorkspaceCoordinatorTests.Atlas.Id, WorkspaceCoordinatorTests.Atlas.Services[0].Id, default).GetAwaiter().GetResult();
        coordinator.AssociateAsync(web.Identity!.Value, WorkspaceCoordinatorTests.Atlas.Id, WorkspaceCoordinatorTests.Atlas.Services[1].Id, default).GetAwaiter().GetResult(); dispatcher.Drain();
        vm.SelectedWorkspace = vm.Catalog.Single(w => w.Id == WorkspaceCoordinatorTests.Atlas.Id);
        vm.SelectedServiceFilter = WorkspaceCoordinatorTests.Atlas.Services[0].Id;
        vm.SelectedProcess = Assert.Single(vm.Processes.Cast<WorkspaceProcessRow>());
        // Simulate two-way selectors clearing their selection while ItemsSource changes.
        vm.Catalog.CollectionChanged += (_, _) => vm.SelectedServiceFilter = null;
        coordinator.AssociateAsync(notes.Identity!.Value, WorkspaceCoordinatorTests.Notes.Id, null, default).GetAwaiter().GetResult(); dispatcher.Drain();
        Assert.Equal(WorkspaceCoordinatorTests.Atlas.Services[0].Id, vm.SelectedServiceFilter);
        Assert.Equal(api.Identity, Assert.Single(vm.Processes.Cast<WorkspaceProcessRow>()).Identity);
        Assert.Equal(api.Identity, vm.SelectedProcess?.Identity);
        Assert.Contains("1 processo visibile", vm.CountText);
        Assert.DoesNotContain("1 processi", vm.CountText);
        vm.ToggleInspectorCommand.Execute(null);
        vm.IsCompact = true; vm.IsCompact = false; Assert.False(vm.DetailsExpanded);
        vm.SelectedWorkspace = vm.Catalog.Single(w => w.Id == WorkspaceCoordinatorTests.Notes.Id);
        Assert.Null(vm.SelectedServiceFilter); Assert.Null(vm.SelectedProcess);
        vm.ShowUnknownCommand.Execute(null); Assert.Equal("Non attribuiti", vm.ScopeName);
        vm.StopAsync().GetAwaiter().GetResult();
    });
    [Fact] public Task PresentationSummaryPreservesUnknownPartialEndpointsAndFullEvidence() => Sta.Run(() =>
    {
        var provider = new WorkspaceCoordinatorTests.Provider(); var dispatcher = new QueueDispatcher();
        var store = new MemoryWorkspaceStore(); store.SaveAsync(WorkspaceCoordinatorTests.Config(false), default).GetAwaiter().GetResult();
        var coordinator = new WorkspaceCoordinator(provider, provider, provider);
        var vm = new WorkspaceViewModel(coordinator, store, dispatcher); vm.StartAsync().GetAwaiter().GetResult();
        vm.Apply(new(1, 1, MonitorState.Partial, WorkspaceCoordinatorTests.Snapshot(WorkspaceCoordinatorTests.Process()))); dispatcher.Drain();
        var row = Assert.Single(vm.Processes.Cast<WorkspaceProcessRow>());
        Assert.Equal("Unknown", row.Kind); Assert.Contains("Unknown", row.EndpointHighlights);
        Assert.Contains("parziali", row.EndpointQuality); Assert.Equal("Nessuna evidenza disponibile.", row.EvidenceSummary);
        Assert.Equal(0, provider.Calls); // Formatting never asks for more metadata.
        Assert.Contains("Inventario", vm.CollectionSummary);
        vm.StopAsync().GetAwaiter().GetResult();
    });
    private sealed class FailingStore : IWorkspaceStore
    {
        public Task<WorkspaceStoreResult> LoadAsync(CancellationToken token) => Task.FromResult(new WorkspaceStoreResult(WorkspaceCoordinatorTests.Config(), true));
        public Task SaveAsync(WorkspaceConfiguration configuration, CancellationToken token) => Task.FromException(new System.IO.IOException("PRIVATE-PATH-OMITTED"));
    }
    private sealed class QueueDispatcher : IUiDispatcher
    {
        private readonly ConcurrentQueue<Action> _queue = new();
        public void Post(Action action) => _queue.Enqueue(action);
        internal void Drain() { while (_queue.TryDequeue(out var action)) action(); }
    }
    [Fact] public Task NavigationAndManualAssociationReuseOneSharedMonitor() => Sta.Run(() =>
    {
        var provider = new WorkspaceCoordinatorTests.Provider(); var dispatcher = new QueueDispatcher();
        var coordinator = new WorkspaceCoordinator(provider, provider, provider); var store = new MemoryWorkspaceStore();
        store.SaveAsync(WorkspaceCoordinatorTests.Config(false), default).GetAwaiter().GetResult();
        var workspaces = new WorkspaceViewModel(coordinator, store, dispatcher); var monitor = new TestMonitor();
        var main = new MainViewModel(monitor, dispatcher, workspaces: workspaces); main.Start();
        var process = WorkspaceCoordinatorTests.Process();
        monitor.Emit(1, WorkspaceCoordinatorTests.Snapshot(process)); dispatcher.Drain();
        workspaces.SelectedProcess = Assert.Single(workspaces.Processes.Cast<WorkspaceProcessRow>());
        workspaces.AssociationTarget = workspaces.AssociationTargets[0];
        workspaces.ServiceTarget = workspaces.ServiceChoices.First(s => s.Id.HasValue);
        workspaces.AssociateCommand.ExecuteAsync(null).GetAwaiter().GetResult(); dispatcher.Drain();
        Assert.Equal(WorkspaceAssociationKind.Explicit, workspaces.SelectedProcess!.Association.Kind);
        Assert.Contains("questa incarnazione", workspaces.SelectedProcess.Reason);
        workspaces.ShowProcessCommand.Execute(null); Assert.True(main.IsProcessesActive); Assert.Equal(process.Identity, main.Processes.SelectedRow?.Identity);
        main.ShowProcessWorkspaceCommand.Execute(null); Assert.True(main.IsWorkspacesActive); Assert.Equal(process.Identity, workspaces.SelectedProcess?.Identity);
        workspaces.ShowEndpointsCommand.Execute(null); Assert.True(main.IsPortsActive); Assert.Single(main.Ports.Cast<object>());
        workspaces.SearchText = "port:3001"; Assert.Single(workspaces.Processes.Cast<object>());
        workspaces.SearchText = "port:65536"; Assert.Empty(workspaces.Processes.Cast<object>());
        workspaces.SearchText = "";
        main.SelectedRow = main.Ports.Cast<PortRowViewModel>().Single(); main.InspectProcessCommand.Execute(null);
        main.ShowProcessWorkspaceCommand.Execute(null); Assert.Equal(process.Identity, workspaces.SelectedProcess?.Identity);
        Assert.Equal(1, monitor.Starts); Assert.Equal(0, monitor.Refreshes); Assert.Equal(0, provider.Calls);
        main.StopAsync().GetAwaiter().GetResult();
    });
    [Fact] public Task RepeatedPresentationKeepsSelectionSearchAndDoesNotResetUnchangedView() => Sta.Run(() =>
    {
        var disabled = new DisabledWorkspaceProvider(); var dispatcher = new QueueDispatcher();
        var coordinator = new WorkspaceCoordinator(disabled, disabled, disabled);
        var vm = new WorkspaceViewModel(coordinator, new MemoryWorkspaceStore(), dispatcher); vm.StartAsync().GetAwaiter().GetResult();
        var process = WorkspaceCoordinatorTests.Process();
        vm.Apply(new(1, 1, MonitorState.Complete, WorkspaceCoordinatorTests.Snapshot(process))); dispatcher.Drain();
        var row = vm.Processes.Cast<WorkspaceProcessRow>().Single(); vm.SelectedProcess = row; vm.SearchText = "node";
        int resets = 0; vm.Processes.CollectionChanged += (_, e) => { if (e.Action == NotifyCollectionChangedAction.Reset) resets++; };
        for (int sequence = 2; sequence < 30; sequence++) { vm.Apply(new(sequence, sequence, MonitorState.Complete, WorkspaceCoordinatorTests.Snapshot(process))); dispatcher.Drain(); }
        Assert.Equal("node", vm.SearchText); Assert.Same(row, vm.SelectedProcess); Assert.Equal(0, resets);
        vm.StopAsync().GetAwaiter().GetResult();
    });
    [Fact] public Task StaleDispatcherProjectionCannotRestoreOldIncarnation() => Sta.Run(() =>
    {
        var disabled = new DisabledWorkspaceProvider(); var dispatcher = new QueueDispatcher(); var coordinator = new WorkspaceCoordinator(disabled, disabled, disabled);
        var vm = new WorkspaceViewModel(coordinator, new MemoryWorkspaceStore(), dispatcher); vm.StartAsync().GetAwaiter().GetResult();
        var old = WorkspaceCoordinatorTests.Process(); var fresh = old with { CreatedAt = old.CreatedAt!.Value.AddSeconds(1) };
        vm.Apply(new(1, 1, MonitorState.Complete, WorkspaceCoordinatorTests.Snapshot(old)));
        vm.Apply(new(2, 2, MonitorState.Complete, WorkspaceCoordinatorTests.Snapshot(fresh))); dispatcher.Drain();
        Assert.Equal(fresh.Identity, Assert.Single(vm.Processes.Cast<WorkspaceProcessRow>()).Identity);
        vm.SelectProcess(old.Identity); Assert.Null(vm.SelectedProcess); vm.StopAsync().GetAwaiter().GetResult();
    });
    [Fact] public Task RevocationRemainsEffectiveWhenPersistingConsentFails() => Sta.Run(() =>
    {
        var disabled = new DisabledWorkspaceProvider(); var dispatcher = new QueueDispatcher();
        var coordinator = new WorkspaceCoordinator(disabled, disabled, disabled); var vm = new WorkspaceViewModel(coordinator, new FailingStore(), dispatcher);
        vm.StartAsync().GetAwaiter().GetResult(); dispatcher.Drain(); Assert.True(vm.ContextEnabled);
        vm.ToggleContextCommand.ExecuteAsync(null).GetAwaiter().GetResult(); dispatcher.Drain();
        Assert.False(vm.ContextEnabled); Assert.Contains("revocato in questa sessione", vm.Status); Assert.DoesNotContain("PRIVATE-PATH", vm.Status);
        vm.StopAsync().GetAwaiter().GetResult(); vm.StopAsync().GetAwaiter().GetResult();
    });
    [Fact] public Task CatalogRefreshDoesNotClearTheWorkspaceFilterOrSelectedIncarnation() => Sta.Run(() =>
    {
        var provider = new WorkspaceCoordinatorTests.Provider(); var dispatcher = new QueueDispatcher(); var coordinator = new WorkspaceCoordinator(provider,provider,provider);
        var store = new MemoryWorkspaceStore(); store.SaveAsync(WorkspaceCoordinatorTests.Config(false),default).GetAwaiter().GetResult();
        var vm = new WorkspaceViewModel(coordinator,store,dispatcher); vm.StartAsync().GetAwaiter().GetResult();
        var a=WorkspaceCoordinatorTests.Process(1);var b=WorkspaceCoordinatorTests.Process(2);var c=WorkspaceCoordinatorTests.Process(3);
        vm.Apply(new(1,1,MonitorState.Complete,WorkspaceCoordinatorTests.Snapshot(a,b,c)));dispatcher.Drain();
        coordinator.AssociateAsync(a.Identity!.Value,WorkspaceCoordinatorTests.Atlas.Id,null,default).GetAwaiter().GetResult();
        coordinator.AssociateAsync(b.Identity!.Value,WorkspaceCoordinatorTests.Notes.Id,null,default).GetAwaiter().GetResult();dispatcher.Drain();
        vm.SelectedWorkspace=vm.Catalog.Single(w=>w.Id==WorkspaceCoordinatorTests.Atlas.Id); vm.SelectedProcess=vm.Processes.Cast<WorkspaceProcessRow>().Single();
        vm.Processes.SortDescriptions.Clear(); vm.Processes.SortDescriptions.Add(new(nameof(WorkspaceProcessRow.Pid),System.ComponentModel.ListSortDirection.Descending));
        // A bound DataGrid clears SelectedItem while its catalog source resets.
        vm.Catalog.CollectionChanged+=(_,_)=>{vm.SelectedWorkspace=null;vm.SelectedProcess=null;};
        coordinator.AssociateAsync(c.Identity!.Value,WorkspaceCoordinatorTests.Notes.Id,null,default).GetAwaiter().GetResult();dispatcher.Drain();
        Assert.Equal(WorkspaceCoordinatorTests.Atlas.Id,vm.SelectedWorkspace?.Id);Assert.Equal(a.Identity,vm.SelectedProcess?.Identity);
        Assert.Equal(a.Identity,Assert.Single(vm.Processes.Cast<WorkspaceProcessRow>()).Identity);vm.StopAsync().GetAwaiter().GetResult();
    });
}
