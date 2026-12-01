using System.Windows.Threading;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.App.Tests;
public sealed class ProcessMigrationTests
{
    internal sealed class Actions : IProcessActions
    {
        internal string? Copied, Folder;
        public void Copy(string text) => Copied = text;
        public Task OpenFolderAsync(string path, CancellationToken token) { Folder = path; return Task.CompletedTask; }
    }
    internal static WorkspaceProjection Projection(PortSnapshot snapshot, long revision = 1, long generation = 1, long sequence = 1, WorkspaceAssociationKind kind = WorkspaceAssociationKind.Inferred)
    {
        var association = new WorkspaceAssociation(kind, kind == WorkspaceAssociationKind.Unknown ? null : WorkspaceCoordinatorTests.Atlas.Id,
            kind == WorkspaceAssociationKind.Unknown ? null : WorkspaceCoordinatorTests.Atlas.Services[0].Id,
            "RegisteredServiceEntry", [], [new("RegisteredRootContainsEntry", "apps/api/server.cjs")]);
        return new(revision, generation, sequence, WorkspaceCoordinatorTests.Config(), [], snapshot.Processes!.Entries.Select(reading =>
            new WorkspaceObservedProcess(reading, ProcessCorrelation.Associate(reading.Process, snapshot, snapshot.Entries), association)).ToArray(), snapshot.Processes.CapturedAt, true, false, false, false);
    }
    [Fact] public Task ProcessContextRequiresCurrentInventoryGenerationAndExactIdentityAndNeverBecomesOwnership() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var vm = new ProcessManagerViewModel(monitor, new Actions(), _ => { });
        var process = WorkspaceCoordinatorTests.Process(42); var snapshot = WorkspaceCoordinatorTests.Snapshot(process);
        vm.Apply(new(1, 1, MonitorState.Partial, snapshot)); var row = Assert.Single(vm.Processes.Cast<ProcessRowViewModel>()); vm.SelectedRow = row;
        Assert.Equal("n/d", row.Attribution);
        vm.ApplyProjection(Projection(snapshot) with { BaseGeneration = 99 }); Assert.Equal("n/d", row.Attribution);
        vm.ApplyProjection(Projection(snapshot) with { CapturedAt = snapshot.Processes!.CapturedAt.AddTicks(1) }); Assert.Equal("n/d", row.Attribution);
        vm.ApplyProjection(Projection(snapshot, revision: 2)); Assert.Equal("Atlas", row.Workspace); Assert.Equal("API", row.Service); Assert.Equal("Inferito", row.Attribution);
        Assert.Contains("server.cjs", row.ContextDetails); Assert.Contains("non autorizza gestione", row.ContextDetails);
        vm.Apply(new(1, 2, MonitorState.Paused)); Assert.Equal("n/d", row.Attribution); Assert.Contains("precedenti", vm.QualitySummary);
        var replacement = WorkspaceCoordinatorTests.Snapshot(process with { CreatedAt = process.CreatedAt!.Value.AddTicks(1) });
        vm.Apply(new(1, 3, MonitorState.Partial, replacement)); Assert.Null(vm.SelectedRow);
        vm.ApplyProjection(Projection(snapshot, revision: 3, sequence: 3)); Assert.All(vm.Processes.Cast<ProcessRowViewModel>(), r => Assert.Equal("n/d", r.Attribution));
        vm.StopActionsAsync().GetAwaiter().GetResult();
    });
    [Fact] public Task RuntimeFilterUsesTheExistingClassifierWithoutReinterpretingSearchAndCopiesKeepObservedValues() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var actions = new Actions(); var vm = new MainViewModel(monitor, new TestDispatcher(), actions);
        var recognized = WorkspaceCoordinatorTests.Process(9); var hint = recognized with { ProcessId = 100, ExecutablePath = null };
        var unknown = recognized with { ProcessId = 200, Name = "fixture-worker", ExecutablePath = @"C:\Fixture\worker.exe" };
        monitor.Emit(1, ProcessManagerTests.Snapshot([recognized, hint, unknown]));
        var row = vm.Processes.Processes.Cast<ProcessRowViewModel>().Single(r => r.ProcessId == 9);
        Assert.Equal("Node.js", row.Runtime); Assert.Equal("Eseguibile riconosciuto", row.RuntimeConfidence);
        Assert.Equal("Indizio", vm.Processes.Processes.Cast<ProcessRowViewModel>().Single(r => r.ProcessId == 100).RuntimeConfidence);
        vm.Processes.RuntimeFilter = "Node.js"; Assert.Equal(2, vm.Processes.Processes.Cast<object>().Count());
        vm.Processes.SearchText = "pid:200"; Assert.True(vm.Processes.IsEmpty);
        vm.Processes.SelectFromPort(200, unknown.Identity); Assert.Equal("Tutti", vm.Processes.RuntimeFilter); Assert.Equal(200, vm.Processes.SelectedRow?.ProcessId);
        vm.Processes.ClearSearchCommand.Execute(null); vm.Processes.SelectedRow = row; vm.Processes.CopyPidCommand.Execute(null); Assert.Equal("9", actions.Copied);
        vm.Processes.CopyNameCommand.Execute(null); Assert.Equal("node", actions.Copied); vm.Processes.CopyPathCommand.Execute(null); Assert.Equal(recognized.ExecutablePath, actions.Copied);
        vm.Processes.OpenFolderCommand.ExecuteAsync(null).GetAwaiter().GetResult(); Assert.Equal(recognized.ExecutablePath, actions.Folder);
        Assert.Equal(0, monitor.Refreshes); vm.StopAsync().GetAwaiter().GetResult();
    });
    [Fact] public Task NavigationBetweenPortsProcessesAndWorkspacesPreservesTheIncarnationAndRejectsPidOnlySelection() => Sta.Run(() =>
    {
        var provider = new DisabledWorkspaceProvider(); var store = new MemoryWorkspaceStore(); store.SaveAsync(WorkspaceCoordinatorTests.Config(false), default).GetAwaiter().GetResult();
        var workspaces = new WorkspaceViewModel(new(provider, provider, provider), store, new WpfUiDispatcher(Dispatcher.CurrentDispatcher));
        var monitor = new TestMonitor(); var vm = new MainViewModel(monitor, new TestDispatcher(), new Actions(), workspaces: workspaces);
        vm.Start(); workspaces.StartAsync().GetAwaiter().GetResult(); var process = WorkspaceCoordinatorTests.Process(42);
        monitor.Emit(1, WorkspaceCoordinatorTests.Snapshot(process)); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        vm.SelectedRow = Assert.Single(vm.Ports.Cast<PortRowViewModel>()); vm.InspectProcessCommand.Execute(null);
        Assert.True(vm.IsProcessesActive); Assert.Equal("pid:42", vm.Processes.SearchText); Assert.Equal(process.Identity, vm.Processes.SelectedRow?.Identity);
        vm.Processes.ShowPortsCommand.Execute(null); Assert.True(vm.IsPortsActive); Assert.Equal("pid:42", vm.SearchText);
        vm.ShowProcessWorkspaceCommand.Execute(null); Assert.True(vm.IsWorkspacesActive); Assert.Equal(process.Identity, workspaces.SelectedProcess?.Identity);
        workspaces.ShowProcessCommand.Execute(null); Assert.True(vm.IsProcessesActive); Assert.Equal(process.Identity, vm.Processes.SelectedRow?.Identity);
        vm.Processes.SelectFromPort(42, null); Assert.Null(vm.Processes.SelectedRow); Assert.Contains("nessuna selezione", vm.Processes.Notice);
        vm.Processes.SearchText = "node"; Assert.Empty(vm.Processes.Notice);
        Assert.Equal(1, monitor.Starts); Assert.Equal(0, monitor.Refreshes); vm.StopAsync().GetAwaiter().GetResult();
    });
}
