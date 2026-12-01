using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Actions;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Sessions;
using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.App.ViewModels;
public interface ITaskDefinitionEditor { DevelopmentTask? Edit(DevelopmentTask? task, IReadOnlyList<WorkspaceRegistration> workspaces, Guid? selectedWorkspace); }
public interface ITaskLaunchConfirmation { Task<bool> ConfirmAsync(DevelopmentTask task, CancellationToken token); }
public sealed record WorkspaceTaskRow(DevelopmentTask Definition, string Workspace, bool Configured, ManagedSessionSnapshot? Latest)
{
    public Guid Id => Definition.Id;
    public string Name => Definition.Name;
    public string State => Latest?.State.ToString() ?? "Configurato";
    public string Origin => Latest is null ? "Configurato" : "Managed · solo processo iniziale";
    public int? Pid => Latest?.Identity?.ProcessId;
    public string Exit => Latest?.ExitCode?.ToString() ?? "—";
}
public sealed record WorkspaceSessionRow(ManagedSessionSnapshot Snapshot, string Workspace, bool Configured)
{
    public Guid SessionId => Snapshot.SessionId;
    public string Name => Snapshot.Definition.Name;
    public string State => Snapshot.State.ToString();
    public string Pid => Snapshot.Identity?.ProcessId.ToString() ?? "n/d";
    public DateTimeOffset Time => Snapshot.StartedAt ?? Snapshot.RequestedAt;
    public string Started => Time.ToLocalTime().ToString("HH:mm:ss");
    public string Exit => Snapshot.ExitCode?.ToString() ?? "—";
}
public sealed class WorkspaceSessionsViewModel : ObservableObject
{
    private readonly IManagedTaskService _service;
    private readonly ITaskRegistryStore _store;
    private readonly IUiDispatcher _dispatcher;
    private readonly ITaskDefinitionEditor? _editor;
    private readonly ITaskLaunchConfirmation? _consent;
    private readonly IProcessActionConfirmation? _forceConsent;
    private TaskRegistry _registry = TaskRegistry.Empty;
    private IReadOnlyList<WorkspaceRegistration> _workspaces = [];
    private Guid? _workspaceFilter;
    private WorkspaceTaskRow? _selected;
    private ManagedSessionSnapshot? _session;
    private PortRowViewModel? _endpoint;
    private PortSnapshot? _snapshot;
    private CancellationTokenSource _lifetime = new();
    private Task _initialization = Task.CompletedTask;
    private bool _loaded, _writable, _registryAvailable, _busy, _stopped, _rendering, _expanded, _taskExpanded, _paused, _networkPrevious;
    private int _inspectorTab, _outputStream;
    private int _queued;
    private long _sequence;
    private string _status = "Caricamento del registro task…", _output = "", _outputStatus = "Nessuna sessione selezionata.", _endpointStatus = "";
    private string _endpointSummary = "Endpoint in attesa";
    private string _outputSummary = "Nessuna sessione selezionata";
    private (Guid? Session, long Last, long Dropped, long Truncated, bool Incomplete)? _outputVersion;
    public WorkspaceSessionsViewModel(IManagedTaskService service, ITaskRegistryStore store, IUiDispatcher dispatcher,
        ITaskDefinitionEditor? editor = null, ITaskLaunchConfirmation? consent = null, IProcessActionConfirmation? forceConsent = null)
    {
        _service = service; _store = store; _dispatcher = dispatcher; _editor = editor; _consent = consent; _forceConsent = forceConsent;
        AddCommand = new AsyncRelayCommand(() => EditAsync(null), () => CanEdit && _workspaces.Count > 0 && _editor is not null);
        EditCommand = new AsyncRelayCommand(() => EditAsync(SelectedTask?.Definition), () => CanEdit && SelectedTask?.Configured == true && _editor is not null);
        RemoveCommand = new AsyncRelayCommand(RemoveAsync, () => CanEdit && SelectedTask?.Configured == true);
        StartCommand = new AsyncRelayCommand(StartAsync, () => !_busy && !_stopped && _loaded && _consent is not null && SelectedTask?.Configured == true && _workspaces.Any(w => w.Id == SelectedTask.Definition.WorkspaceId));
        ForceCommand = new AsyncRelayCommand(ForceAsync, () => !_busy && !_stopped && _forceConsent is not null && SelectedSession is { Active: true, Target: not null, State: ManagedSessionState.Running or ManagedSessionState.Unknown });
        ShowProcessCommand = new RelayCommand(() => { if (SelectedProcess is { } process) ProcessRequested?.Invoke(process); }, () => SelectedProcess is not null);
        ShowEndpointsCommand = new RelayCommand(() => { if (SelectedProcess is { } process) EndpointsRequested?.Invoke(process); }, () => SelectedProcess is not null);
        ShowWorkspaceCommand = new RelayCommand(() => { if (SelectedSession is { } session) WorkspaceRequested?.Invoke(session.Definition.WorkspaceId); }, () => SelectedSession is { } session && _workspaces.Any(w => w.Id == session.Definition.WorkspaceId));
        ShowTaskWorkspaceCommand = new RelayCommand(() => { if (SelectedTask is { } row) WorkspaceRequested?.Invoke(row.Definition.WorkspaceId); }, () => SelectedTask is { } row && _workspaces.Any(w => w.Id == row.Definition.WorkspaceId));
        OpenSessionCommand = new RelayCommand(() =>
        {
            if (SelectedTask?.Latest is { } latest && Sessions.FirstOrDefault(s => s.SessionId == latest.SessionId && s.Definition.Id == latest.Definition.Id) is { } session)
            { SelectedSession = session; InspectorExpanded = true; SessionsRequested?.Invoke(); }
        }, () => SelectedTask?.Latest is not null);
        ToggleTaskInspectorCommand = new RelayCommand(() => TaskInspectorExpanded = !TaskInspectorExpanded);
        ToggleInspectorCommand = new RelayCommand(() => InspectorExpanded = !InspectorExpanded);
        InspectPortCommand = new RelayCommand(() => { if (SelectedEndpoint is { } row) PortRequested?.Invoke(row.LocalPort); }, () => SelectedEndpoint is not null);
        ClearOutputCommand = new RelayCommand(() => { if (SelectedSession is { } session) { _service.ClearOutput(session.SessionId); OutputText = ""; _outputVersion = null; UpdateOutput(); } }, () => SelectedSession is not null);
        _service.Changed += OnServiceChanged;
    }
    public event Action<ProcessSnapshot>? ProcessRequested;
    public event Action<ProcessSnapshot>? EndpointsRequested;
    public event Action<Guid>? WorkspaceRequested;
    public event Action<int>? PortRequested;
    public event Action? InspectorOpened;
    public event Action? SessionsRequested;
    public event EventHandler? RowsUpdating;
    public event EventHandler? RowsUpdated;
    public ObservableCollection<WorkspaceTaskRow> Tasks { get; } = [];
    public ObservableCollection<WorkspaceTaskRow> ConfiguredTasks { get; } = [];
    public ObservableCollection<ManagedSessionSnapshot> Sessions { get; } = [];
    public ObservableCollection<WorkspaceSessionRow> SessionRows { get; } = [];
    public ObservableCollection<PortRowViewModel> Endpoints { get; } = [];
    public IAsyncRelayCommand AddCommand { get; }
    public IAsyncRelayCommand EditCommand { get; }
    public IAsyncRelayCommand RemoveCommand { get; }
    public IAsyncRelayCommand StartCommand { get; }
    public IAsyncRelayCommand ForceCommand { get; }
    public IRelayCommand ShowProcessCommand { get; }
    public IRelayCommand ShowEndpointsCommand { get; }
    public IRelayCommand ShowWorkspaceCommand { get; }
    public IRelayCommand ShowTaskWorkspaceCommand { get; }
    public IRelayCommand OpenSessionCommand { get; }
    public IRelayCommand ToggleTaskInspectorCommand { get; }
    public IRelayCommand ToggleInspectorCommand { get; }
    public IRelayCommand InspectPortCommand { get; }
    public IRelayCommand ClearOutputCommand { get; }
    public bool CanEdit => _loaded && _writable && !_busy && !_stopped;
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string OutputText { get => _output; private set => SetProperty(ref _output, value); }
    public string OutputStatus { get => _outputStatus; private set => SetProperty(ref _outputStatus, value); }
    public string OutputSummary { get => _outputSummary; private set => SetProperty(ref _outputSummary, value); }
    public string EndpointStatus { get => _endpointStatus; private set => SetProperty(ref _endpointStatus, value); }
    public string EndpointSummary { get => _endpointSummary; private set => SetProperty(ref _endpointSummary, value); }
    public bool InspectorExpanded { get => _expanded; set { if (SetProperty(ref _expanded, value) && value) InspectorOpened?.Invoke(); } }
    public bool TaskInspectorExpanded { get => _taskExpanded; set => SetProperty(ref _taskExpanded, value); }
    public int InspectorTab { get => _inspectorTab; set { if (SetProperty(ref _inspectorTab, value)) { OnPropertyChanged(nameof(IsOutputTab)); OnPropertyChanged(nameof(UsesWideInspector)); } } }
    public bool IsOutputTab => InspectorTab == 1;
    public bool UsesWideInspector => InspectorTab is 1 or 2;
    public static IReadOnlyList<string> OutputStreams { get; } = ["stdout + stderr", "stdout", "stderr"];
    public int OutputStream { get => _outputStream; set { if (SetProperty(ref _outputStream, value)) { _outputVersion = null; UpdateOutput(true); } } }
    public string TaskCount => $"{ConfiguredTasks.Count} {(ConfiguredTasks.Count == 1 ? "task configurato" : "task configurati")} · avvio sempre esplicito";
    public string SessionCount => $"{Sessions.Count} {(Sessions.Count == 1 ? "sessione conservata" : "sessioni conservate")} · solo processo iniziale";
    public bool IsTaskListEmpty => !ConfiguredTasks.Any();
    public string TaskEmptyText => _workspaces.Count == 0 ? "Registra un workspace per configurare task locali. Nessun avvio automatico." : "Nessun task configurato in questo contesto. Usa Nuovo task… per aggiungerne uno.";
    public bool IsSessionListEmpty => Sessions.Count == 0;
    public bool OperationPending => !_loaded || _busy;
    public string SessionWorkspace => SelectedSession is { } s ? _workspaces.FirstOrDefault(w => w.Id == s.Definition.WorkspaceId)?.Name ?? "Workspace non disponibile nel catalogo" : "Seleziona una sessione";
    public string SessionConfigurationStatus => SelectedSession is not { } s ? "Nessuna sessione selezionata" : !_registryAvailable
        ? "Registro task non disponibile · stato della definizione non verificato" : !_registry.Tasks.Any(t => t.Id == s.Definition.Id)
        ? "Definizione rimossa · sessione conservata" : "Configurazione congelata all'avvio";
    public string TaskConfigurationStatus => SelectedTask is not { } task ? "Seleziona un task configurato" : !_registryAvailable
        ? "Registro task non disponibile · configurazione non verificata" : task.Configured
        ? "Configurato · non prova un processo attivo" : "Definizione rimossa · consulta la sessione conservata";
    public string StartAvailability => SelectedTask is not { } task ? "Seleziona un task configurato." : !task.Configured
        ? _registryAvailable ? "Definizione rimossa: avvio non disponibile." : "Registro task non disponibile: avvio non disponibile." :
        !_workspaces.Any(w => w.Id == task.Definition.WorkspaceId) ? "Workspace non disponibile nel catalogo: avvio non disponibile." : "Nessun avvio automatico. La conferma mostra eseguibile e argomenti esatti.";
    public bool PauseOutput { get => _paused; set { if (SetProperty(ref _paused, value) && !value) { _outputVersion = null; UpdateOutput(); } } }
    public string SelectionDetails => SelectedSession is { } session
        ? $"Managed · sessione {session.SessionId}\n" + (session.Identity is { } identity ? $"PID {identity.ProcessId} · creazione {identity.CreatedAt.ToLocalTime():O}" : "Identità non disponibile") + $"\nRichiesta {session.RequestedAt.ToLocalTime():O} · avvio {session.StartedAt?.ToLocalTime():O} · uscita {session.ExitedAt?.ToLocalTime():O} · exit {session.ExitCode?.ToString() ?? "n/d"}\n{session.Notice}"
        : "Configurato: nessun processo gestito per questo task. I processi P0 rimangono soltanto Observed.";
    public string DefinitionPreview => SelectedTask is { } row ? Preview(row.Definition) : "Seleziona un task configurato o registra un workspace per aggiungerne uno.";
    public string SessionDefinitionPreview => SelectedSession is { } session ? Preview(session.Definition) : "Nessuna sessione selezionata.";
    private static string Preview(DevelopmentTask definition) => $"Eseguibile: {definition.Executable}\nWorking directory: {definition.WorkingDirectory}\nArgomenti (array JSON): {JsonSerializer.Serialize(definition.Arguments)}\nPiù istanze consentite: {(definition.AllowMultipleInstances ? "sì" : "no")}\n" +
        "Argomenti salvati localmente in chiaro: evita segreti. Stop ordinato non supportato; Termina agisce soltanto sul processo iniziale, dopo conferma.";
    public WorkspaceTaskRow? SelectedTask
    {
        get => _selected;
        set { if (_rendering) return; if (SetProperty(ref _selected, value)) { RebuildSessions(null); if (value is not null) TaskInspectorExpanded = InspectorExpanded = true; Raise(); } }
    }
    public ManagedSessionSnapshot? SelectedSession
    {
        get => _session;
        set
        {
            if (_rendering) return;
            if (SetProperty(ref _session, value))
            {
                SetProperty(ref _selected, Tasks.FirstOrDefault(t => t.Id == value?.Definition.Id), nameof(SelectedTask));
                OutputText = ""; _outputVersion = null; UpdateOutput(true); UpdateEndpoints();
                if (value is not null) InspectorExpanded = true;
                Raise();
            }
        }
    }
    public WorkspaceSessionRow? SelectedSessionRow
    {
        get => SessionRows.FirstOrDefault(r => r.SessionId == SelectedSession?.SessionId);
        set { if (!_rendering) SelectedSession = value?.Snapshot; }
    }
    public PortRowViewModel? SelectedEndpoint { get => _endpoint; set { if (SetProperty(ref _endpoint, value)) InspectPortCommand.NotifyCanExecuteChanged(); } }
    private ProcessSnapshot? SelectedProcess => SelectedSession is { Identity: { } identity } session
        ? new(identity.ProcessId, System.IO.Path.GetFileNameWithoutExtension(session.Definition.Executable), session.Definition.Executable, null, identity.CreatedAt) : null;
    public Task StartAsyncInitialization()
    {
        if (_stopped) { _stopped = false; _lifetime = new(); _service.Changed += OnServiceChanged; }
        if (!_loaded) _initialization = InitializeAsync(); return _initialization;
    }
    private async Task InitializeAsync()
    {
        try { var result = await _store.LoadAsync(_lifetime.Token); if (_stopped) return; _registry = result.Registry; _writable = _registryAvailable = result.CanWrite; _loaded = true; Status = result.Notice; Render(); }
        catch (OperationCanceledException) { }
        catch { if (!_stopped) { _loaded = true; _writable = false; Status = "Registro task non disponibile; nessun avvio automatico o sovrascrittura."; Raise(); } }
    }
    public void Configure(IReadOnlyList<WorkspaceRegistration> workspaces, Guid? selectedWorkspace)
    { _workspaces = workspaces; _workspaceFilter = selectedWorkspace; Render(); }
    public void Apply(MonitorUpdate update)
    {
        if (_stopped || update.Sequence <= _sequence) return; _sequence = update.Sequence;
        if (update.Snapshot is { NetworkError: null } snapshot) _snapshot = snapshot;
        _networkPrevious = update.State is MonitorState.Paused or MonitorState.Error or MonitorState.Stopped || update.Snapshot?.NetworkError is not null;
        UpdateEndpoints();
    }
    private void OnServiceChanged(object? sender, EventArgs args)
    {
        if (_stopped || Interlocked.Exchange(ref _queued, 1) != 0) return;
        _dispatcher.Post(() => { Interlocked.Exchange(ref _queued, 0); if (!_stopped) Render(); });
    }
    private void Render()
    {
        RowsUpdating?.Invoke(this, EventArgs.Empty);
        var snapshots = _service.Snapshot(); Guid? selected = SelectedTask?.Id, sessionId = SelectedSession?.SessionId;
        var definitions = _registry.Tasks.Concat(snapshots.Select(s => s.Definition).Where(d => !_registry.Tasks.Any(t => t.Id == d.Id))).DistinctBy(d => d.Id);
        var rows = definitions.Where(d => !_workspaceFilter.HasValue || d.WorkspaceId == _workspaceFilter).Select(d => new WorkspaceTaskRow(d,
            _workspaces.FirstOrDefault(w => w.Id == d.WorkspaceId)?.Name ?? "Workspace non disponibile nel catalogo", _registry.Tasks.Any(t => t.Id == d.Id), snapshots.FirstOrDefault(s => s.Definition.Id == d.Id))).ToArray();
        _rendering = true;
        for (int i = Tasks.Count - 1; i >= 0; i--) if (!rows.Any(r => r.Id == Tasks[i].Id)) Tasks.RemoveAt(i);
        for (int i = 0; i < rows.Length; i++)
        {
            if (i < Tasks.Count && Tasks[i] == rows[i]) continue;
            if (i < Tasks.Count && Tasks[i].Id == rows[i].Id) Tasks[i] = rows[i]; else Tasks.Insert(i, rows[i]);
        }
        while (Tasks.Count > rows.Length) Tasks.RemoveAt(Tasks.Count - 1);
        var configured = rows.Where(t => t.Configured).ToArray();
        for (int i = ConfiguredTasks.Count - 1; i >= 0; i--) if (!configured.Any(r => r.Id == ConfiguredTasks[i].Id)) ConfiguredTasks.RemoveAt(i);
        for (int i = 0; i < configured.Length; i++)
        {
            if (i < ConfiguredTasks.Count && ConfiguredTasks[i] == configured[i]) continue;
            if (i < ConfiguredTasks.Count && ConfiguredTasks[i].Id == configured[i].Id) ConfiguredTasks[i] = configured[i]; else ConfiguredTasks.Insert(i, configured[i]);
        }
        while (ConfiguredTasks.Count > configured.Length) ConfiguredTasks.RemoveAt(ConfiguredTasks.Count - 1);
        _rendering = false;
        SetProperty(ref _selected, Tasks.FirstOrDefault(t => t.Id == selected), nameof(SelectedTask));
        OnPropertyChanged(nameof(SelectedTask));
        RebuildSessions(sessionId); Raise(); RowsUpdated?.Invoke(this, EventArgs.Empty);
    }
    private void RebuildSessions(Guid? selected)
    {
        var rows = _service.Snapshot().Where(s => !_workspaceFilter.HasValue || s.Definition.WorkspaceId == _workspaceFilter).ToArray();
        _rendering = true;
        for (int i = Sessions.Count - 1; i >= 0; i--) if (!rows.Any(r => r.SessionId == Sessions[i].SessionId)) Sessions.RemoveAt(i);
        for (int i = 0; i < rows.Length; i++)
        {
            if (i < Sessions.Count && Sessions[i] == rows[i]) continue;
            if (i < Sessions.Count && Sessions[i].SessionId == rows[i].SessionId) Sessions[i] = rows[i]; else Sessions.Insert(i, rows[i]);
        }
        while (Sessions.Count > rows.Length) Sessions.RemoveAt(Sessions.Count - 1);
        var display = rows.Select(s => new WorkspaceSessionRow(s, _workspaces.FirstOrDefault(w => w.Id == s.Definition.WorkspaceId)?.Name ?? "Workspace non disponibile nel catalogo", _registry.Tasks.Any(t => t.Id == s.Definition.Id))).ToArray();
        for (int i = SessionRows.Count - 1; i >= 0; i--) if (!display.Any(r => r.SessionId == SessionRows[i].SessionId)) SessionRows.RemoveAt(i);
        for (int i = 0; i < display.Length; i++)
        {
            if (i < SessionRows.Count && SessionRows[i] == display[i]) continue;
            if (i < SessionRows.Count && SessionRows[i].SessionId == display[i].SessionId) SessionRows[i] = display[i]; else SessionRows.Insert(i, display[i]);
        }
        while (SessionRows.Count > display.Length) SessionRows.RemoveAt(SessionRows.Count - 1);
        _rendering = false;
        var next = rows.FirstOrDefault(s => s.SessionId == selected) ?? rows.FirstOrDefault(s => s.Definition.Id == SelectedTask?.Id);
        bool changed = _session?.SessionId != next?.SessionId;
        if (changed) { OutputText = ""; _outputVersion = null; }
        SetProperty(ref _session, next, nameof(SelectedSession)); OnPropertyChanged(nameof(SelectedSession));
        UpdateOutput(changed); UpdateEndpoints();
    }
    private void UpdateOutput(bool force = false)
    {
        if (SelectedSession is not { } session) { OutputText = ""; OutputSummary = "Nessuna sessione selezionata"; OutputStatus = "Nessuna sessione selezionata."; return; }
        var output = _service.Output(session.SessionId);
        OutputSummary = $"Solo memoria · {output.Lines.Count} righe/frammenti · scartati {output.DroppedLines} · troncati {output.TruncatedLines}" + (output.Incomplete ? " · incompleto" : "");
        OutputStatus = OutputSummary + ". Può contenere segreti; nessun invio o salvataggio automatico.";
        var version = ((Guid?)session.SessionId, output.Lines.LastOrDefault()?.Sequence ?? 0, output.DroppedLines, output.TruncatedLines, output.Incomplete);
        if ((!force && PauseOutput) || _outputVersion == version) return;
        _outputVersion = version;
        OutputText = string.Join(Environment.NewLine, output.Lines.Where(l => OutputStream == 0 || (OutputStream == 1 ? l.Stream == TaskOutputStream.Stdout : l.Stream == TaskOutputStream.Stderr))
            .Select(l => $"{l.At.ToLocalTime():HH:mm:ss.fff} [{l.Stream}] " + (l.Truncated ? "[riga troncata] " : "") + (l.Partial ? "[frammento] " : "") + l.Text));
    }
    private void UpdateEndpoints()
    {
        var key = SelectedEndpoint?.Key; Endpoints.Clear();
        if (SelectedProcess is { } process && _snapshot is { } snapshot)
        {
            var result = ProcessCorrelation.Associate(process, snapshot, snapshot.Entries);
            foreach (var entry in result.Entries) Endpoints.Add(new(entry));
            EndpointStatus = (_networkPrevious ? "Dati precedenti: monitor rete sospeso o non disponibile. " : "") + $"Snapshot {snapshot.CompletedAt.ToLocalTime():HH:mm:ss}: {result.Description}";
            EndpointSummary = (_networkPrevious ? "Precedenti · " : "") + (result.Available ? result.Complete ? "Osservati" : "Dati parziali" : "Non disponibili") + $" · {result.Entries.Count} endpoint · {snapshot.CompletedAt.ToLocalTime():HH:mm:ss}";
        }
        else { EndpointSummary = "Endpoint non ancora osservati"; EndpointStatus = "Endpoint non ancora osservati: Running non significa server pronto."; }
        SelectedEndpoint = Endpoints.FirstOrDefault(e => e.Key == key);
    }
    private async Task EditAsync(DevelopmentTask? task)
    { if (_editor?.Edit(task, _workspaces, _workspaceFilter) is { } edited) await SaveAsync(new(1, _registry.Tasks.Where(t => t.Id != edited.Id).Append(edited).ToArray())); }
    private Task RemoveAsync() => SelectedTask is { } row ? SaveAsync(_registry with { Tasks = _registry.Tasks.Where(t => t.Id != row.Id).ToArray() }) : Task.CompletedTask;
    private async Task SaveAsync(TaskRegistry registry)
    {
        _busy = true; Raise();
        try { await _store.SaveAsync(registry, _lifetime.Token); if (_stopped) return; _registry = registry; Status = "Configurazione salvata. Nessun processo avviato o arrestato; nessun file di progetto modificato."; Render(); }
        catch (OperationCanceledException) { }
        catch { Status = "Salvataggio non riuscito: file conservato; verifica modifiche esterne o permessi."; }
        finally { _busy = false; Raise(); }
    }
    private async Task StartAsync()
    {
        if (SelectedTask is not { } row) return; var frozen = DevelopmentTaskRules.Freeze(row.Definition); _busy = true; Raise();
        try
        {
            if (_consent is null || !await _consent.ConfirmAsync(frozen, _lifetime.Token)) { Status = "Avvio non confermato."; return; }
            _lifetime.Token.ThrowIfCancellationRequested();
            var result = await _service.StartAsync(frozen, true, _lifetime.Token);
            Status = result.SessionId.HasValue ? "Avvio richiesto. Stato e identità saranno verificati sul processo creato." : "Avvio rifiutato: " + result.Code;
            Render(); if (result.SessionId is { } id)
            {
                SelectedSession = Sessions.FirstOrDefault(s => s.SessionId == id && s.Definition.Id == frozen.Id);
                if (SelectedSession is not null) { InspectorTab = 0; SessionsRequested?.Invoke(); }
            }
        }
        catch (OperationCanceledException) { }
        catch { Status = "Avvio non riuscito; nessun dettaglio sensibile registrato."; }
        finally { _busy = false; Raise(); }
    }
    private async Task ForceAsync()
    {
        if (SelectedSession is not { Target: { } target } session) return; _busy = true; Raise();
        try
        {
            var frozen = new ProcessActionTarget(target.Identity, session.Definition.Name, session.Definition.Executable);
            if (_forceConsent is null || !await _forceConsent.ConfirmAsync(frozen, ProcessControlKind.ForceTerminate, _lifetime.Token)) { Status = "Terminazione non confermata."; return; }
            var result = await _service.ForceTerminateAsync(target, true, _lifetime.Token);
            Status = $"{result.Outcome}: " + (result.ExitConfirmed ? "uscita confermata sul processo originale." : result.RequestIssued ? "richiesta inviata al solo processo iniziale; uscita non ancora confermata." : "nessuna richiesta inviata."); Render();
        }
        catch (OperationCanceledException) { }
        catch { Status = "Azione non riuscita; nessuna sostituzione automatica del target."; }
        finally { _busy = false; Raise(); }
    }
    private void Raise()
    {
        foreach (var command in new[] { AddCommand, EditCommand, RemoveCommand, StartCommand, ForceCommand }) command.NotifyCanExecuteChanged();
        foreach (var command in new[] { ShowProcessCommand, ShowEndpointsCommand, ShowWorkspaceCommand, ShowTaskWorkspaceCommand, OpenSessionCommand, InspectPortCommand, ClearOutputCommand }) command.NotifyCanExecuteChanged();
        foreach (string property in new[] { nameof(SelectionDetails), nameof(DefinitionPreview), nameof(SessionDefinitionPreview), nameof(ConfiguredTasks), nameof(SelectedSessionRow), nameof(TaskCount), nameof(SessionCount), nameof(SessionWorkspace), nameof(SessionConfigurationStatus), nameof(TaskConfigurationStatus), nameof(StartAvailability), nameof(IsTaskListEmpty), nameof(TaskEmptyText), nameof(IsSessionListEmpty), nameof(OperationPending) }) OnPropertyChanged(property);
    }
    public bool TryBeginClose() => _service.TryBeginClose();
    public async Task StopAsync()
    {
        if (!_service.TryBeginClose()) throw new InvalidOperationException("ActiveManagedSessions");
        _stopped = true; _lifetime.Cancel(); _service.Changed -= OnServiceChanged;
        await Task.WhenAll(_initialization, StartCommand.ExecutionTask ?? Task.CompletedTask, ForceCommand.ExecutionTask ?? Task.CompletedTask,
            AddCommand.ExecutionTask ?? Task.CompletedTask, EditCommand.ExecutionTask ?? Task.CompletedTask, RemoveCommand.ExecutionTask ?? Task.CompletedTask).ConfigureAwait(false);
        await _service.CloseAsync().ConfigureAwait(false); _lifetime.Dispose();
    }
}
public sealed class DisabledManagedTaskService : IManagedTaskService
{
    public event EventHandler? Changed { add { } remove { } }
    public IReadOnlyList<ManagedSessionSnapshot> Snapshot() => [];
    public TaskOutputSnapshot Output(Guid id) => new([], 0, 0, false);
    public void ClearOutput(Guid id) { }
    public Task<TaskLaunchResult> StartAsync(DevelopmentTask task, bool confirmed, CancellationToken token) => Task.FromResult(new TaskLaunchResult(null, "Disabled"));
    public Task<ProcessControlResult> ForceTerminateAsync(ManagedTarget target, bool confirmed, CancellationToken token) => Task.FromResult(new ProcessControlResult(ProcessControlOutcome.Blocked, "Disabled"));
    public bool TryBeginClose() => true;
    public Task CloseAsync() => Task.CompletedTask;
}
