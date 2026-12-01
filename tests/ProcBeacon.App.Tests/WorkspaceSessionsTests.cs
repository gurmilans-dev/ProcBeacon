using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Actions;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Sessions;
using ProcBeacon.Core.Workspaces;
namespace ProcBeacon.App.Tests;
public sealed class WorkspaceSessionsTests
{
    internal sealed class Service : IManagedTaskService
    {
        internal readonly List<ManagedSessionSnapshot> Rows = [];
        internal readonly TaskOutputBuffer Buffer = new();
        internal readonly Dictionary<Guid, TaskOutputBuffer> Buffers = [];
        internal Guid? Cleared;
        internal Func<DevelopmentTask, TaskLaunchResult>? LaunchResult;
        internal DevelopmentTask? Started;
        internal ManagedTarget? Forced;
        internal bool Closing;
        public event EventHandler? Changed;
        public IReadOnlyList<ManagedSessionSnapshot> Snapshot() => Rows.ToArray();
        public TaskOutputSnapshot Output(Guid id) => (Buffers.TryGetValue(id, out var buffer) ? buffer : Buffer).Snapshot();
        public void ClearOutput(Guid id) { Cleared = id; (Buffers.TryGetValue(id, out var buffer) ? buffer : Buffer).Clear(); }
        public Task<TaskLaunchResult> StartAsync(DevelopmentTask task, bool confirmed, CancellationToken token) { if (Closing) return Task.FromResult(new TaskLaunchResult(null, "Closing")); Started = task; return Task.FromResult(LaunchResult?.Invoke(task) ?? new TaskLaunchResult(Guid.NewGuid(), "Starting")); }
        public Task<ProcessControlResult> ForceTerminateAsync(ManagedTarget target, bool confirmed, CancellationToken token) { Forced = target; return Task.FromResult(new ProcessControlResult(ProcessControlOutcome.Cancelled, "fixture")); }
        public bool TryBeginClose() { if (Rows.Any(s => s.Active)) return false; Closing = true; return true; }
        public Task CloseAsync() => Task.CompletedTask;
        internal void Emit() => Changed?.Invoke(this, EventArgs.Empty);
    }
    private sealed class Consent : ITaskLaunchConfirmation, IProcessActionConfirmation
    {
        internal TaskCompletionSource<bool>? Pending;
        public Task<bool> ConfirmAsync(DevelopmentTask task, CancellationToken token) => Pending?.Task ?? Task.FromResult(false);
        public Task<bool> ConfirmAsync(ProcessActionTarget task, ProcessControlKind kind, CancellationToken token) => Pending?.Task ?? Task.FromResult(false);
    }
    private sealed class Editor : ITaskDefinitionEditor
    {
        public DevelopmentTask? Edit(DevelopmentTask? task, IReadOnlyList<WorkspaceRegistration> workspaces, Guid? selectedWorkspace) => task is null
            ? TaskRegistryStoreTests.Definition with { WorkspaceId = workspaces[0].Id } : task with { Name = "Edited task" };
    }
    private sealed class Dispatcher : IUiDispatcher
    {
        internal readonly Queue<Action> Queue = new();
        public void Post(Action action) => Queue.Enqueue(action);
        internal void Drain() { while (Queue.TryDequeue(out var action)) action(); }
    }
    internal static ManagedSessionSnapshot Session(DevelopmentTask task, bool active = true) => new(Guid.NewGuid(), task, active ? ManagedSessionState.Running : ManagedSessionState.Exited,
        WorkspaceCoordinatorTests.Process().Identity, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, active ? null : DateTimeOffset.UtcNow, active ? null : 0, active, "Controlled fixture only");
    [Fact] public async Task AddEditAndRemovePersistStableDefinitionsWithoutLaunchingAnything()
    {
        var service = new Service(); var store = new MemoryTaskRegistryStore();
        var vm = new WorkspaceSessionsViewModel(service, store, new TestDispatcher(), new Editor()); await vm.StartAsyncInitialization(); vm.Configure([WorkspaceCoordinatorTests.Atlas], null);
        await vm.AddCommand.ExecuteAsync(null); vm.SelectedTask = Assert.Single(vm.Tasks); Guid id = vm.SelectedTask.Id;
        await vm.EditCommand.ExecuteAsync(null); Assert.Equal(id, Assert.Single(vm.Tasks).Id); Assert.Equal("Edited task", vm.Tasks[0].Name);
        Assert.Equal(id, Assert.Single((await store.LoadAsync(default)).Registry.Tasks).Id); Assert.Null(service.Started);
        await vm.RemoveCommand.ExecuteAsync(null); Assert.Empty(vm.Tasks); Assert.Null(service.Started); await vm.StopAsync();
    }
    [Fact] public async Task ConfigurationNeverStartsAndRemovalKeepsTheExistingManagedSession()
    {
        var service = new Service(); var task = TaskRegistryStoreTests.Definition; var session = Session(task); service.Rows.Add(session);
        var store = new MemoryTaskRegistryStore(); await store.SaveAsync(new(1, [task]), default);
        var vm = new WorkspaceSessionsViewModel(service, store, new TestDispatcher()); await vm.StartAsyncInitialization(); vm.Configure([WorkspaceCoordinatorTests.Atlas], null);
        vm.SelectedTask = Assert.Single(vm.Tasks); Assert.Null(service.Started); await vm.RemoveCommand.ExecuteAsync(null);
        Assert.False(Assert.Single(vm.Tasks).Configured); Assert.Equal(session.SessionId, Assert.Single(vm.Sessions).SessionId); Assert.False(vm.StartCommand.CanExecute(null));
        Assert.False(vm.TryBeginClose()); service.Rows[0] = session with { Active = false, State = ManagedSessionState.Exited }; service.Emit(); Assert.True(vm.TryBeginClose()); await vm.StopAsync();
    }
    [Fact] public async Task ConsentFreezesTheTaskAndForceTargetEvenIfSelectionChanges()
    {
        var service = new Service(); var task = TaskRegistryStoreTests.Definition; var other = task with { Id = Guid.NewGuid(), Name = "Worker" }; var session = Session(task); service.Rows.Add(session);
        var store = new MemoryTaskRegistryStore(); await store.SaveAsync(new(1, [task, other]), default); var consent = new Consent { Pending = new() };
        var vm = new WorkspaceSessionsViewModel(service, store, new TestDispatcher(), consent: consent, forceConsent: consent); await vm.StartAsyncInitialization(); vm.Configure([WorkspaceCoordinatorTests.Atlas], null);
        vm.SelectedTask = vm.Tasks.First(t => t.Id == task.Id); var launch = vm.StartCommand.ExecuteAsync(null); vm.SelectedTask = vm.Tasks.First(t => t.Id == other.Id); consent.Pending.SetResult(true); await launch;
        Assert.Equal(task.Id, service.Started?.Id);
        vm.SelectedTask = vm.Tasks.First(t => t.Id == task.Id); consent.Pending = new(); var force = vm.ForceCommand.ExecuteAsync(null); vm.SelectedTask = vm.Tasks.First(t => t.Id == other.Id); consent.Pending.SetResult(true); await force;
        Assert.Equal(session.Target, service.Forced);
        service.Rows.Clear(); await vm.StopAsync();
    }
    [Fact] public async Task AThousandOutputSignalsQueueOnlyOneUiUpdateAndDoNotExposeOutputInStatus()
    {
        var service = new Service(); var task = TaskRegistryStoreTests.Definition; service.Rows.Add(Session(task)); var dispatcher = new Dispatcher();
        var vm = new WorkspaceSessionsViewModel(service, new MemoryTaskRegistryStore(), dispatcher); await vm.StartAsyncInitialization(); vm.Configure([WorkspaceCoordinatorTests.Atlas], null); vm.SelectedTask = Assert.Single(vm.Tasks);
        for (int i = 0; i < 1000; i++) { service.Buffer.Append(TaskOutputStream.Stderr, "P2-CANARY-fixture-output"); service.Emit(); }
        Assert.Single(dispatcher.Queue); dispatcher.Drain(); Assert.Contains("P2-CANARY", vm.OutputText); Assert.DoesNotContain("P2-CANARY", vm.Status + vm.OutputStatus);
        vm.PauseOutput = true; string frozen = vm.OutputText; service.Buffer.Append(TaskOutputStream.Stdout, "new output"); service.Emit(); dispatcher.Drain(); Assert.Equal(frozen, vm.OutputText);
        vm.ClearOutputCommand.Execute(null); Assert.Empty(vm.OutputText); service.Rows.Clear(); await vm.StopAsync();
    }
    [Fact] public Task ManagedNavigationUsesTheSharedSnapshotWithoutRewritingP0OrStartingAnotherMonitor() => Sta.Run(() =>
    {
        var service = new Service(); var task = TaskRegistryStoreTests.Definition; var session = Session(task); service.Rows.Add(session);
        var dispatcher = new WpfUiDispatcher(System.Windows.Threading.Dispatcher.CurrentDispatcher);
        var tasks = new WorkspaceSessionsViewModel(service, new MemoryTaskRegistryStore(), dispatcher);
        var disabled = new DisabledWorkspaceProvider(); var store = new MemoryWorkspaceStore(); store.SaveAsync(WorkspaceCoordinatorTests.Config(false), default).GetAwaiter().GetResult();
        var workspace = new WorkspaceViewModel(new(disabled, disabled, disabled), store, dispatcher, sessions: tasks);
        var monitor = new TestMonitor(); var main = new MainViewModel(monitor, dispatcher, workspaces: workspace); main.Start(); workspace.StartAsync().GetAwaiter().GetResult();
        // Freeze this navigation fixture and marshal all callbacks to its STA.
        // Active enrichment is covered by coordinator tests and the real Windows probe.
        monitor.Emit(1, WorkspaceCoordinatorTests.Snapshot(WorkspaceCoordinatorTests.Process()), MonitorState.Paused);
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        tasks.SelectedTask = Assert.Single(tasks.Tasks); tasks.OpenSessionCommand.Execute(null); Assert.Equal(2, workspace.SelectedTab); Assert.Equal(session.SessionId, tasks.SelectedSessionRow?.SessionId);
        tasks.InspectorTab = 1; service.Buffer.Append(TaskOutputStream.Stdout, "B9 fixture session output"); service.Emit();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        Assert.Contains("B9 fixture session output", tasks.OutputText); Assert.Equal(session.SessionId, tasks.SelectedSession?.SessionId);
        tasks.ShowProcessCommand.Execute(null); Assert.True(main.IsProcessesActive); Assert.Equal(session.Identity, main.Processes.SelectedRow?.Identity);
        tasks.ShowEndpointsCommand.Execute(null); Assert.True(main.IsPortsActive); Assert.Single(main.Ports.Cast<object>());
        main.PortsInspectorTab = 1; tasks.SelectedEndpoint = Assert.Single(tasks.Endpoints); tasks.InspectPortCommand.Execute(null);
        Assert.True(main.IsPortsActive); Assert.True(main.PortsInspectorOpen); Assert.Equal(0, main.PortsInspectorTab); Assert.Equal("3001", main.PortDiagnostics.Query);
        tasks.ShowWorkspaceCommand.Execute(null); Assert.True(main.IsWorkspacesActive); Assert.Equal(0, workspace.SelectedTab); Assert.Equal(task.WorkspaceId, workspace.SelectedWorkspace?.Id);
        Assert.Equal(1, monitor.Starts); Assert.Equal(0, monitor.Refreshes); workspace.ShowAllCommand.Execute(null); Assert.Equal(WorkspaceAssociationKind.Unknown, workspace.Processes.Cast<WorkspaceProcessRow>().Single().Association.Kind);
        service.Rows.Clear(); main.StopAsync().GetAwaiter().GetResult();
    });
    [Fact] public async Task SessionSwitchWhilePausedPreservesTheOutputTabButNeverAnotherSessionsText()
    {
        var service = new Service(); var task = TaskRegistryStoreTests.Definition;
        var first = Session(task, false); var second = Session(task, false); service.Rows.AddRange([first, second]);
        service.Buffers[first.SessionId] = new(); service.Buffers[second.SessionId] = new();
        service.Buffers[first.SessionId].Append(TaskOutputStream.Stdout, "FIRST-ONLY");
        service.Buffers[second.SessionId].Append(TaskOutputStream.Stderr, "SECOND-ONLY", true, true);
        var vm = new WorkspaceSessionsViewModel(service, new MemoryTaskRegistryStore(), new TestDispatcher());
        await vm.StartAsyncInitialization(); vm.Configure([WorkspaceCoordinatorTests.Atlas], null);
        Assert.Equal(2, vm.SessionRows.Count); vm.SelectedSessionRow = vm.SessionRows[0]; vm.InspectorTab = 1; vm.PauseOutput = true;
        vm.SelectedSessionRow = vm.SessionRows[1];
        Assert.Equal(second.SessionId, vm.SelectedSession?.SessionId); Assert.Equal(1, vm.InspectorTab); Assert.True(vm.PauseOutput);
        Assert.DoesNotContain("FIRST-ONLY", vm.OutputText); Assert.Contains("SECOND-ONLY", vm.OutputText); Assert.Contains("[riga troncata]", vm.OutputText); Assert.Contains("[frammento]", vm.OutputText);
        service.Buffers[second.SessionId].Append(TaskOutputStream.Stdout, "AFTER-PAUSE"); service.Emit();
        Assert.DoesNotContain("AFTER-PAUSE", vm.OutputText); vm.PauseOutput = false; Assert.Contains("AFTER-PAUSE", vm.OutputText);
        vm.OutputStream = 2; Assert.DoesNotContain("AFTER-PAUSE", vm.OutputText); Assert.Contains("SECOND-ONLY", vm.OutputText);
        vm.ClearOutputCommand.Execute(null); Assert.Equal(second.SessionId, service.Cleared); Assert.Empty(vm.OutputText);
        Assert.Contains("FIRST-ONLY", service.Output(first.SessionId).Lines.Single().Text); Assert.Null(service.Forced); Assert.Null(service.Started);
        await vm.StopAsync();
    }
    [Fact] public async Task SessionKeepsFrozenDefinitionAndWorkspaceAfterEditRemovalAndRefresh()
    {
        var original = TaskRegistryStoreTests.Definition with { WorkspaceId = WorkspaceCoordinatorTests.Atlas.Id, Arguments = ["original.cjs"] };
        var edited = original with { WorkspaceId = WorkspaceCoordinatorTests.Notes.Id, Arguments = ["edited.cjs"] };
        var service = new Service(); var older = Session(original, false); var newer = Session(original, false); service.Rows.AddRange([newer, older]);
        var store = new MemoryTaskRegistryStore(); await store.SaveAsync(new(1, [edited]), default);
        var vm = new WorkspaceSessionsViewModel(service, store, new TestDispatcher()); await vm.StartAsyncInitialization();
        vm.Configure([WorkspaceCoordinatorTests.Atlas, WorkspaceCoordinatorTests.Notes], null); vm.SelectedSessionRow = vm.SessionRows.Single(r => r.SessionId == older.SessionId);
        Assert.Contains("original.cjs", vm.SessionDefinitionPreview); Assert.DoesNotContain("edited.cjs", vm.SessionDefinitionPreview); Assert.Contains("edited.cjs", vm.DefinitionPreview);
        Guid? navigated = null; vm.WorkspaceRequested += id => navigated = id; vm.ShowWorkspaceCommand.Execute(null); Assert.Equal(original.WorkspaceId, navigated);
        vm.ShowTaskWorkspaceCommand.Execute(null); Assert.Equal(edited.WorkspaceId, navigated);
        await vm.RemoveCommand.ExecuteAsync(null); Assert.Empty(vm.ConfiguredTasks); Assert.Equal(2, vm.SessionRows.Count); Assert.Equal(older.SessionId, vm.SelectedSessionRow?.SessionId);
        Assert.Contains("rimossa", vm.SessionConfigurationStatus); Assert.False(vm.StartCommand.CanExecute(null));
        service.Rows[1] = older with { Notice = "Refreshed same session" }; service.Emit(); Assert.Equal(older.SessionId, vm.SelectedSessionRow?.SessionId);
        vm.Configure([WorkspaceCoordinatorTests.Atlas], WorkspaceCoordinatorTests.Atlas.Id); Assert.Equal(2, vm.SessionRows.Count);
        vm.Configure([WorkspaceCoordinatorTests.Atlas], WorkspaceCoordinatorTests.Notes.Id); Assert.Empty(vm.SessionRows); Assert.Null(vm.SelectedSession); Assert.Empty(vm.OutputText);
        await vm.StopAsync();
    }
    [Fact] public async Task OrphanTaskRemainsConfiguredButUnknownSessionCannotAcquireATarget()
    {
        var service = new Service(); var task = TaskRegistryStoreTests.Definition;
        service.Rows.Add(Session(task) with { State = ManagedSessionState.Unknown, Identity = null });
        var store = new MemoryTaskRegistryStore(); await store.SaveAsync(new(1, [task]), default);
        var vm = new WorkspaceSessionsViewModel(service, store, new TestDispatcher(), consent: new Consent(), forceConsent: new Consent());
        await vm.StartAsyncInitialization(); vm.Configure([], null); vm.SelectedTask = Assert.Single(vm.ConfiguredTasks);
        Assert.False(vm.StartCommand.CanExecute(null)); Assert.Contains("Workspace non disponibile", vm.StartAvailability);
        Assert.False(vm.ShowWorkspaceCommand.CanExecute(null)); Assert.False(vm.ShowTaskWorkspaceCommand.CanExecute(null));
        vm.SelectedSessionRow = Assert.Single(vm.SessionRows); Assert.Equal("Unknown", vm.SelectedSessionRow.State); Assert.Equal("n/d", vm.SelectedSessionRow.Pid);
        Assert.False(vm.ForceCommand.CanExecute(null)); Assert.False(vm.ShowProcessCommand.CanExecute(null)); Assert.False(vm.TryBeginClose());
        service.Rows.Clear(); await vm.StopAsync();
    }
    [Fact] public async Task ConfirmedLaunchRoutesToTheReturnedSessionEvenWhenTheTaskSelectionChanged()
    {
        var task = TaskRegistryStoreTests.Definition; var other = task with { Id = Guid.NewGuid(), Name = "Other" };
        var service = new Service(); Guid? created = null;
        service.LaunchResult = frozen => { var session = Session(frozen, false); service.Rows.Add(session); created = session.SessionId; return new(session.SessionId, "Starting"); };
        var store = new MemoryTaskRegistryStore(); await store.SaveAsync(new(1, [task, other]), default); var consent = new Consent { Pending = new() };
        var vm = new WorkspaceSessionsViewModel(service, store, new TestDispatcher(), consent: consent);
        await vm.StartAsyncInitialization(); vm.Configure([WorkspaceCoordinatorTests.Atlas], null);
        Guid? routed = null; vm.SessionsRequested += () => routed = vm.SelectedSession?.SessionId;
        vm.SelectedTask = vm.Tasks.Single(t => t.Id == task.Id); var launch = vm.StartCommand.ExecuteAsync(null);
        vm.SelectedTask = vm.Tasks.Single(t => t.Id == other.Id); consent.Pending.SetResult(true); await launch;
        Assert.NotNull(created); Assert.Equal(created, routed); Assert.Equal(task.Id, vm.SelectedSession?.Definition.Id);
        Assert.Equal(task.Id, vm.SelectedTask?.Id); Assert.True(vm.InspectorExpanded); Assert.Equal(0, vm.InspectorTab);
        await vm.StopAsync();
    }
    private sealed class UnreadableRegistry : ITaskRegistryStore
    {
        public Task<TaskRegistryLoad> LoadAsync(CancellationToken token) => Task.FromResult(new TaskRegistryLoad(TaskRegistry.Empty, false, "Fixture unreadable registry"));
        public Task SaveAsync(TaskRegistry registry, CancellationToken token) => throw new InvalidOperationException();
    }
    [Fact] public async Task AnUnavailableRegistryDoesNotClaimThatARetainedSessionsDefinitionWasRemoved()
    {
        var service = new Service(); service.Rows.Add(Session(TaskRegistryStoreTests.Definition, false));
        var vm = new WorkspaceSessionsViewModel(service, new UnreadableRegistry(), new TestDispatcher());
        await vm.StartAsyncInitialization(); vm.Configure([WorkspaceCoordinatorTests.Atlas], null); vm.SelectedSessionRow = Assert.Single(vm.SessionRows);
        Assert.Contains("non verificato", vm.SessionConfigurationStatus); Assert.DoesNotContain("rimossa", vm.SessionConfigurationStatus);
        Assert.Contains("non verificata", vm.TaskConfigurationStatus);
        Assert.False(vm.StartCommand.CanExecute(null)); Assert.False(vm.CanEdit); Assert.NotNull(vm.SelectedSession);
        await vm.StopAsync();
    }
}
