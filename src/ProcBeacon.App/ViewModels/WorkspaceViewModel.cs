using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.App.ViewModels;

public interface IWorkspaceEditor { WorkspaceRegistration? Edit(WorkspaceRegistration? registration); }
public sealed record WorkspaceCatalogRow(WorkspaceRegistration Registration, int ProcessCount, int EndpointCount, string Services, string Status)
{
    public Guid Id => Registration.Id;
    public string Name => Registration.Name;
    public string Directory => Registration.Directory;
    public string Summary => $"{ProcessCount} processi · {EndpointCount} endpoint osservati";
    public string Details => $"{Directory}\n{Summary}\n{Services}\n{Status}";
}
public sealed record WorkspaceServiceChoice(Guid? Id, string Name);

public sealed class WorkspaceProcessRow : ObservableObject
{
    private WorkspaceObservedProcess _value;
    private WorkspaceConfiguration _configuration;
    public WorkspaceProcessRow(WorkspaceObservedProcess value, WorkspaceConfiguration configuration) { _value = value; _configuration = configuration; }
    public ProcessSnapshot Process => _value.Reading.Process;
    public ProcessIdentity? Identity => Process.Identity;
    public int Pid => Process.ProcessId;
    public string Name => Process.Name ?? "n/d";
    public string Workspace => _configuration.Workspaces.FirstOrDefault(w => w.Id == Association.WorkspaceId)?.Name ?? "Non attribuito";
    public string Service => _configuration.Workspaces.FirstOrDefault(w => w.Id == Association.WorkspaceId)?.Services.FirstOrDefault(s => s.Id == Association.ServiceId)?.Name ?? "Non identificato";
    public string Cpu => _value.Reading.Cpu.Percent is { } cpu ? cpu.ToString("F1", CultureInfo.CurrentCulture) + " %" : "n/d";
    public double? CpuPercent => _value.Reading.Cpu.Percent;
    public long? WorkingSetBytes => Process.WorkingSetBytes;
    public string Memory => ProcessDisplay.Memory(Process.WorkingSetBytes);
    public WorkspaceAssociation Association => _value.Association;
    public string Kind => Association.Kind switch { WorkspaceAssociationKind.Inferred => "Inferito", WorkspaceAssociationKind.Explicit => "Esplicito", _ => "Unknown" };
    public string PathText => Process.ExecutablePath ?? "n/d";
    public string Reason => WorkspaceText.Reason(Association.Reason);
    public IReadOnlyList<PortRowViewModel> EndpointRows => _value.Endpoints.Entries.Select(e => new PortRowViewModel(e)).ToArray();
    public string Ports => !_value.Endpoints.Available ? "n/d" : string.Join(", ", _value.Endpoints.Entries.Select(e => e.Endpoint.LocalPort).Distinct().Order()) is { Length: > 0 } ports ? ports + (_value.Endpoints.Complete ? "" : " *") : _value.Endpoints.Complete ? "Nessuno osservato" : "Nessuno osservato *";
    public string EndpointDescription => _value.Endpoints.Description;
    public bool HasLocalPort(int port) => _value.Endpoints.Available && _value.Endpoints.Entries.Any(e => e.Endpoint.LocalPort == port);
    public string Evidence => string.Join(Environment.NewLine, Association.Evidence.Select(e => WorkspaceText.Evidence(e.Code) + (e.RelativeEntry is null ? "" : $": {e.RelativeEntry}")));
    public string EvidenceSummary => Association.Evidence.FirstOrDefault(e => e.RelativeEntry is not null) is { } entry
        ? $"Entry: {entry.RelativeEntry}"
        : Association.Evidence.FirstOrDefault() is { } evidence ? WorkspaceText.Evidence(evidence.Code) : "Nessuna evidenza disponibile.";
    public string EndpointQuality => !_value.Endpoints.Available ? "Endpoint non disponibili" : !_value.Endpoints.Complete ? "Endpoint · dati parziali" : "Endpoint osservati";
    public string EndpointHighlights => !_value.Endpoints.Available ? "n/d" : _value.Endpoints.Entries.Count == 0 ? "Nessuno osservato" :
        string.Join(Environment.NewLine, EndpointRows.Take(2).Select(e => $"{e.Protocol} · {e.LocalEndpointText} · {e.StateText}")) +
        (_value.Endpoints.Entries.Count > 2 ? $"\n+ {_value.Endpoints.Entries.Count - 2} nei dettagli" : "");
    public string Candidates => string.Join(", ", _configuration.Workspaces.Where(w => Association.Candidates.Contains(w.Id)).Select(w => w.Name));
    public string IdentityText => Identity is { } identity ? $"PID {Pid} · creazione {identity.CreatedAt.ToLocalTime():O} · attribuzione informativa, non autorizza gestione" : $"PID {Pid} · creazione non disponibile: associazione disabilitata";
    internal void Update(WorkspaceObservedProcess value, WorkspaceConfiguration configuration)
    {
        bool changed = _value.Reading.Process.Name != value.Reading.Process.Name || _value.Reading.Process.ExecutablePath != value.Reading.Process.ExecutablePath || _value.Reading.Cpu.Percent != value.Reading.Cpu.Percent ||
            _value.Reading.Process.WorkingSetBytes != value.Reading.Process.WorkingSetBytes ||
            _value.Association.Kind != value.Association.Kind || _value.Association.Reason != value.Association.Reason ||
            _value.Association.WorkspaceId != value.Association.WorkspaceId || _value.Association.ServiceId != value.Association.ServiceId ||
            !_value.Association.Evidence.SequenceEqual(value.Association.Evidence) || !_value.Endpoints.Entries.SequenceEqual(value.Endpoints.Entries) ||
            _value.Endpoints.Description != value.Endpoints.Description || !ReferenceEquals(_configuration, configuration);
        _value = value; _configuration = configuration;
        if (changed) OnPropertyChanged(string.Empty);
    }
}

public sealed class WorkspaceViewModel : ObservableObject
{
    private readonly WorkspaceCoordinator _coordinator;
    private readonly IWorkspaceStore _store;
    private readonly IWorkspaceEditor? _editor;
    private readonly IUiDispatcher _dispatcher;
    private readonly ObservableCollection<WorkspaceProcessRow> _rows = [];
    private CancellationTokenSource _lifetime = new();
    private Task _initialization = Task.CompletedTask;
    private WorkspaceConfiguration _configuration = WorkspaceConfiguration.Empty;
    private WorkspaceProjection? _projection;
    private WorkspaceCatalogRow? _selectedWorkspace;
    private WorkspaceRegistration? _associationTarget;
    private WorkspaceServiceChoice? _serviceTarget;
    private WorkspaceProcessRow? _selectedProcess;
    private string _search = "", _status = "", _collectionStatus = "In attesa del monitor condiviso.";
    private bool _loaded, _canWrite, _busy, _stopped, _unknownOnly, _nodeOnly = true;
    private bool _catalogExpanded = true, _detailsExpanded, _compact;
    private bool _started;
    private bool _updatingProjection;
    private int _selectedTab;
    private Guid? _serviceFilter;
    public WorkspaceViewModel(WorkspaceCoordinator coordinator, IWorkspaceStore store, IUiDispatcher dispatcher, IWorkspaceEditor? editor = null, WorkspaceSessionsViewModel? sessions = null)
    {
        _coordinator = coordinator; _store = store; _dispatcher = dispatcher; _editor = editor;
        Sessions = sessions ?? new(new DisabledManagedTaskService(), new MemoryTaskRegistryStore(), dispatcher);
        Sessions.InspectorOpened += () => { if (IsCompact) CatalogExpanded = false; };
        Sessions.SessionsRequested += () => SelectedTab = 2;
        Processes = new ListCollectionView(_rows) { Filter = item => Matches((WorkspaceProcessRow)item) };
        Processes.SortDescriptions.Add(new(nameof(WorkspaceProcessRow.Workspace), ListSortDirection.Ascending));
        RegisterCommand = new AsyncRelayCommand(() => EditAsync(null), () => CanEdit && _editor is not null);
        EditCommand = new AsyncRelayCommand(() => EditAsync(SelectedWorkspace?.Registration), () => CanEdit && SelectedWorkspace is not null && _editor is not null);
        RemoveCommand = new AsyncRelayCommand(RemoveAsync, () => CanEdit && SelectedWorkspace is not null);
        ToggleContextCommand = new AsyncRelayCommand(ToggleContextAsync, () => CanEdit);
        ShowAllCommand = new RelayCommand(() => { _unknownOnly = false; SelectedWorkspace = null; SelectedServiceFilter = null; SearchText = ""; RefreshFilter(); });
        ShowUnknownCommand = new RelayCommand(() => { _unknownOnly = true; SelectedWorkspace = null; SelectedServiceFilter = null; SearchText = ""; RefreshFilter(); });
        ToggleInspectorCommand = new RelayCommand(() => DetailsExpanded = !DetailsExpanded);
        SelectServiceFilterCommand = new RelayCommand<WorkspaceServiceChoice>(choice => SelectedServiceFilter = choice?.Id);
        AssociateCommand = new AsyncRelayCommand(AssociateAsync, () => !_busy && !_stopped && !(_projection?.Previous ?? true) && SelectedProcess?.Identity is not null && AssociationTarget is not null);
        ClearAssociationCommand = new RelayCommand(() => { if (SelectedProcess?.Identity is { } identity) _coordinator.RemoveAssociation(identity); }, () => SelectedProcess?.Association.Kind == WorkspaceAssociationKind.Explicit);
        ShowProcessCommand = new RelayCommand(() => { if (SelectedProcess is { } row) ProcessRequested?.Invoke(row.Process); }, () => SelectedProcess?.Identity is not null);
        ShowEndpointsCommand = new RelayCommand(() => { if (SelectedProcess is { } row) EndpointsRequested?.Invoke(row.Process); }, () => SelectedProcess?.Identity is not null);
        _coordinator.Changed += OnProjection;
    }
    public event Action<ProcessSnapshot>? ProcessRequested;
    public event EventHandler? RowsUpdating;
    public event EventHandler? RowsUpdated;
    public WorkspaceSessionsViewModel Sessions { get; }
    public int SelectedTab { get => _selectedTab; set { if (SetProperty(ref _selectedTab, value) && value > 0) { CatalogExpanded = false; DetailsExpanded = false; } } }
    public event Action<WorkspaceProjection>? ProjectionApplied;
    public event Action<ProcessSnapshot>? EndpointsRequested;
    public ObservableCollection<WorkspaceCatalogRow> Catalog { get; } = [];
    public ICollectionView Processes { get; }
    public IAsyncRelayCommand RegisterCommand { get; }
    public IAsyncRelayCommand EditCommand { get; }
    public IAsyncRelayCommand RemoveCommand { get; }
    public IAsyncRelayCommand ToggleContextCommand { get; }
    public IRelayCommand ShowAllCommand { get; }
    public IRelayCommand ShowUnknownCommand { get; }
    public IRelayCommand ToggleInspectorCommand { get; }
    public IRelayCommand<WorkspaceServiceChoice> SelectServiceFilterCommand { get; }
    public IAsyncRelayCommand AssociateCommand { get; }
    public IRelayCommand ClearAssociationCommand { get; }
    public IRelayCommand ShowProcessCommand { get; }
    public IRelayCommand ShowEndpointsCommand { get; }
    public bool ContextEnabled => _configuration.ContextEnabled;
    internal bool IsUnknownScope => _unknownOnly;
    public bool CanEdit => _loaded && _canWrite && !_busy && !_stopped;
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string CollectionStatus { get => _collectionStatus; private set => SetProperty(ref _collectionStatus, value); }
    public string CountText
    {
        get
        {
            int count = Processes.Cast<object>().Count();
            return $"{count:N0} {(count == 1 ? "processo visibile" : "processi visibili")} · {Catalog.Count:N0} {(Catalog.Count == 1 ? "workspace registrato" : "workspace registrati")}";
        }
    }
    public string CollectionSummary => _projection is not { } projection ? "Inventario in attesa" :
        (projection.Previous ? "Dati precedenti · " : "") + (projection.Partial ? "Parziale · " : "Osservato · ") +
        (projection.Limited ? "Contesto limitato · " : "") + $"Inventario {(projection.CapturedAt is { } captured ? captured.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture) : "n/d")}";
    public string EmptyText => Catalog.Count == 0 ? "Nessun workspace registrato. Registra una cartella; nessun progetto verrà avviato." : "Nessun processo osservato per questi filtri. Non implica che il progetto sia fermo.";
    public bool IsEmpty => Processes.IsEmpty;
    public bool IsCompact { get => _compact; set => SetProperty(ref _compact, value); }
    public bool CatalogExpanded { get => _catalogExpanded; set { if (SetProperty(ref _catalogExpanded, value) && value && IsCompact) DetailsExpanded = false; } }
    public bool DetailsExpanded { get => _detailsExpanded; set { if (SetProperty(ref _detailsExpanded, value) && value && IsCompact) CatalogExpanded = false; } }
    public string ScopeName => SelectedWorkspace?.Name ?? (_unknownOnly ? "Non attribuiti" : "Tutti i workspace");
    public string ScopePath => SelectedWorkspace?.Directory ?? "";
    public IReadOnlyList<WorkspaceServiceChoice> FilterServices => new[] { new WorkspaceServiceChoice(null, "Tutti i servizi") }
        .Concat(SelectedWorkspace?.Registration.Services.Select(service => new WorkspaceServiceChoice(service.Id, service.Name)) ?? []).ToArray();
    public int FilterServiceCount => (SelectedWorkspace?.Registration.Services.Count ?? 0) + 1;
    public Guid? SelectedServiceFilter
    {
        get => _serviceFilter;
        set
        {
            if (_updatingProjection) return;
            if (value is not null && SelectedWorkspace?.Registration.Services.Any(service => service.Id == value) != true) value = null;
            if (SetProperty(ref _serviceFilter, value)) RefreshFilter();
        }
    }
    public string FilterText => SelectedWorkspace is { } selected ? $"Workspace: {selected.Name}" +
        (SelectedServiceFilter is { } service ? " / " + selected.Registration.Services.FirstOrDefault(s => s.Id == service)?.Name : "") : _unknownOnly ? "Processi non attribuiti" : "Tutti i workspace e i processi non attribuiti";
    public string SearchText { get => _search; set { if (SetProperty(ref _search, value)) RefreshFilter(); } }
    public bool NodeOnly { get => _nodeOnly; set { if (SetProperty(ref _nodeOnly, value)) RefreshFilter(); } }
    public WorkspaceCatalogRow? SelectedWorkspace
    {
        get => _selectedWorkspace;
        set { if (_updatingProjection) return; if (SetProperty(ref _selectedWorkspace, value)) { if (value is not null) _unknownOnly = false; _serviceFilter = null; OnPropertyChanged(nameof(SelectedServiceFilter)); OnPropertyChanged(nameof(FilterServices)); OnPropertyChanged(nameof(FilterServiceCount)); Sessions.Configure(_configuration.Workspaces, value?.Id); RefreshFilter(); RaiseCommands(); } }
    }
    public WorkspaceProcessRow? SelectedProcess
    {
        get => _selectedProcess;
        set { if (_updatingProjection) return; if (SetProperty(ref _selectedProcess, value)) { if (value is not null) DetailsExpanded = true; RaiseCommands(); } }
    }
    public IReadOnlyList<WorkspaceRegistration> AssociationTargets => _configuration.Workspaces;
    public WorkspaceRegistration? AssociationTarget
    {
        get => _associationTarget;
        set { if (SetProperty(ref _associationTarget, value)) { ServiceTarget = null; OnPropertyChanged(nameof(ServiceChoices)); RaiseCommands(); } }
    }
    public IReadOnlyList<WorkspaceServiceChoice> ServiceChoices => new[] { new WorkspaceServiceChoice(null, "Solo workspace · servizio non identificato") }
        .Concat(AssociationTarget?.Services.Select(s => new WorkspaceServiceChoice(s.Id, s.Name)) ?? []).ToArray();
    public WorkspaceServiceChoice? ServiceTarget { get => _serviceTarget; set => SetProperty(ref _serviceTarget, value); }
    public Task StartAsync()
    {
        if (_started && !_stopped) return _initialization;
        _started = true;
        if (_stopped) { _lifetime = new(); _stopped = false; _coordinator.Resume(); _coordinator.Changed += OnProjection; }
        _initialization = Task.WhenAll(_loaded ? Task.CompletedTask : InitializeAsync(), Sessions.StartAsyncInitialization());
        return _initialization;
    }
    private async Task InitializeAsync()
    {
        try
        {
            var result = await _store.LoadAsync(_lifetime.Token);
            if (_stopped) return;
            _configuration = result.Configuration; _canWrite = result.CanWrite; _loaded = true; Status = result.Message ?? "Registrazioni locali. Nessuno script viene eseguito.";
            _coordinator.Configure(_configuration); OnPropertyChanged(nameof(ContextEnabled)); RaiseCommands();
        }
        catch (OperationCanceledException) { }
        catch { if (!_stopped) { _loaded = true; _canWrite = false; Status = "Configurazione non leggibile: file conservato, nessuna modifica consentita."; RaiseCommands(); } }
    }
    public void Apply(MonitorUpdate update) { Sessions.Apply(update); _coordinator.Observe(update); }
    private async Task EditAsync(WorkspaceRegistration? registration)
    { if (_editor?.Edit(registration) is { } edited) await SaveAsync(_configuration with { Workspaces = _configuration.Workspaces.Where(w => w.Id != edited.Id).Append(edited).ToArray() }); }
    private Task RemoveAsync() => SelectedWorkspace is { } selected ? SaveAsync(_configuration with { Workspaces = _configuration.Workspaces.Where(w => w.Id != selected.Id).ToArray() }) : Task.CompletedTask;
    private async Task ToggleContextAsync()
    {
        bool revoking = ContextEnabled;
        var configuration = _configuration with { ContextEnabled = !ContextEnabled };
        // Revocation takes effect before disk I/O, even if persisting it later fails.
        if (revoking) { _configuration = configuration; _coordinator.Configure(configuration); OnPropertyChanged(nameof(ContextEnabled)); }
        bool saved = await SaveAsync(configuration);
        if (revoking && !saved && !_stopped) Status = "Consenso revocato in questa sessione, ma salvataggio non riuscito. Verifica il consenso alla prossima apertura.";
    }
    private async Task<bool> SaveAsync(WorkspaceConfiguration configuration)
    {
        _busy = true; RaiseCommands();
        try
        {
            await _store.SaveAsync(configuration, _lifetime.Token);
            if (_stopped) return false;
            _configuration = configuration; _coordinator.Configure(configuration);
            OnPropertyChanged(nameof(ContextEnabled)); Status = "Registrazioni salvate. Nessun file di progetto modificato; associazioni di sessione rivalutate.";
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (InvalidOperationException error) { Status = error.Message; return false; }
        catch { Status = "Salvataggio non riuscito. Registrazioni precedenti conservate."; return false; }
        finally { _busy = false; OnPropertyChanged(nameof(ContextEnabled)); RaiseCommands(); }
    }
    private async Task AssociateAsync()
    {
        if (SelectedProcess?.Identity is not { } identity || AssociationTarget is not { } workspace) return;
        Guid? service = ServiceTarget?.Id; _busy = true; RaiseCommands();
        try
        {
            bool applied = await _coordinator.AssociateAsync(identity, workspace.Id, service, _lifetime.Token);
            if (!_stopped) Status = applied ? $"Associazione esplicita per PID {identity.ProcessId}, valida solo per questa incarnazione e sessione. Non autorizza azioni sul processo." : "Associazione rifiutata: identità non verificabile, uscita o dati cambiati. Nessuna scelta trasferita a un altro processo.";
        }
        catch (OperationCanceledException) { }
        catch { if (!_stopped) Status = "Identità non verificabile: associazione non applicata."; }
        finally { _busy = false; RaiseCommands(); }
    }
    private void OnProjection(object? sender, WorkspaceProjection projection) => _dispatcher.Post(() =>
    {
        if (_stopped || projection.Revision != _coordinator.Revision) return;
        _projection = projection; _configuration = projection.Configuration;
        Guid? selectedWorkspace = SelectedWorkspace?.Id;
        var selected = SelectedProcess?.Identity;
        RowsUpdating?.Invoke(this, EventArgs.Empty);
        _updatingProjection = true;
        var catalog = projection.Configuration.Workspaces.Select(w =>
        {
            var members = projection.Processes.Where(p => p.Association.WorkspaceId == w.Id).ToArray();
            return new WorkspaceCatalogRow(w, members.Length, members.Sum(p => p.Endpoints.Entries.Count),
                string.Join(", ", w.Services.Where(s => members.Any(p => p.Association.ServiceId == s.Id)).Select(s => s.Name)) is { Length: > 0 } services
                    ? services + $" · {w.Services.Count} registrati" : $"Non identificati · {w.Services.Count} registrati",
                WorkspaceText.Reason(projection.Roots.FirstOrDefault(r => r.Registration.Id == w.Id)?.Status ?? "PendingOrExpired"));
        }).ToArray();
        bool catalogChanged = !Catalog.SequenceEqual(catalog);
        if (catalogChanged) { Catalog.Clear(); foreach (var row in catalog) Catalog.Add(row); }
        _selectedWorkspace = Catalog.FirstOrDefault(w => w.Id == selectedWorkspace); OnPropertyChanged(nameof(SelectedWorkspace));
        if (catalogChanged) { OnPropertyChanged(nameof(FilterServices)); OnPropertyChanged(nameof(FilterServiceCount)); }
        if (_serviceFilter is not null && SelectedWorkspace?.Registration.Services.Any(service => service.Id == _serviceFilter) != true)
        { _serviceFilter = null; OnPropertyChanged(nameof(SelectedServiceFilter)); }
        var old = _rows.Where(r => r.Identity.HasValue).ToDictionary(r => r.Identity!.Value);
        bool refresh = catalogChanged && selectedWorkspace.HasValue;
        var next = projection.Processes.Select(value =>
        {
            if (value.Reading.Process.Identity is { } identity && old.TryGetValue(identity, out var row))
            {
                bool visible = Matches(row); string workspace = row.Workspace, service = row.Service, name = row.Name;
                double? cpu = row.CpuPercent; long? memory = row.WorkingSetBytes;
                row.Update(value, _configuration);
                refresh |= visible != Matches(row) || Processes.SortDescriptions.Any(sort => sort.PropertyName switch
                {
                    nameof(WorkspaceProcessRow.Workspace) => workspace != row.Workspace,
                    nameof(WorkspaceProcessRow.Service) => service != row.Service,
                    nameof(WorkspaceProcessRow.Name) => name != row.Name,
                    nameof(WorkspaceProcessRow.CpuPercent) => cpu != row.CpuPercent,
                    nameof(WorkspaceProcessRow.WorkingSetBytes) => memory != row.WorkingSetBytes,
                    _ => false
                });
                return row;
            }
            return new WorkspaceProcessRow(value, _configuration);
        }).ToArray();
        var retained = next.ToHashSet();
        for (int i = _rows.Count - 1; i >= 0; i--) if (!retained.Contains(_rows[i])) _rows.RemoveAt(i);
        for (int i = 0; i < next.Length; i++)
        {
            if (i < _rows.Count && ReferenceEquals(_rows[i], next[i])) continue;
            int oldIndex = _rows.IndexOf(next[i]); if (oldIndex >= 0) _rows.Move(oldIndex, i); else _rows.Insert(i, next[i]);
        }
        if (refresh) Processes.Refresh();
        _updatingProjection = false;
        if (catalogChanged) OnPropertyChanged(nameof(SelectedServiceFilter));
        SelectedProcess = selected is { } key ? _rows.FirstOrDefault(r => r.Identity == key && Matches(r)) : null;
        OnPropertyChanged(nameof(SelectedProcess));
        AssociationTarget = _configuration.Workspaces.FirstOrDefault(w => w.Id == AssociationTarget?.Id);
        OnPropertyChanged(nameof(AssociationTargets)); OnPropertyChanged(nameof(ServiceChoices));
        CollectionStatus = (projection.Previous ? "Sospeso o non disponibile · dati precedenti. " : "") +
            (projection.Partial ? "Inventario o rete parziali. " : "") + (projection.Limited ? "Contesto in attesa o copertura limitata. " : "") +
            $"Inventario {projection.CapturedAt?.ToLocalTime():HH:mm:ss} · associazioni informative; porte e processi non atomici.";
        NotifyViewState(); RaiseCommands();
        Sessions.Configure(_configuration.Workspaces, SelectedWorkspace?.Id);
        RowsUpdated?.Invoke(this, EventArgs.Empty);
        ProjectionApplied?.Invoke(projection);
    });
    private bool Matches(WorkspaceProcessRow row) =>
        (!NodeOnly || row.Name.Equals("node", StringComparison.OrdinalIgnoreCase) || row.Name.Equals("node.exe", StringComparison.OrdinalIgnoreCase) || row.Association.Kind != WorkspaceAssociationKind.Unknown) &&
        (SelectedWorkspace is null || row.Association.WorkspaceId == SelectedWorkspace.Id) && (!_unknownOnly || row.Association.Kind == WorkspaceAssociationKind.Unknown) &&
        (_serviceFilter is null || row.Association.ServiceId == _serviceFilter) &&
        MatchesSearch(row, SearchText);
    private static bool MatchesSearch(WorkspaceProcessRow row, string search)
    {
        string query = search.Trim();
        if (query.StartsWith("port:", StringComparison.OrdinalIgnoreCase)) return int.TryParse(query[5..], out int port) && port is >= 1 and <= 65535 && row.HasLocalPort(port);
        if (query.StartsWith("pid:", StringComparison.OrdinalIgnoreCase)) return int.TryParse(query[4..], out int pid) && row.Pid == pid;
        return query.Length == 0 || row.Pid.ToString(CultureInfo.InvariantCulture) == query ||
            row.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || row.Workspace.Contains(query, StringComparison.OrdinalIgnoreCase) || row.Service.Contains(query, StringComparison.OrdinalIgnoreCase);
    }
    public void SelectProcess(ProcessIdentity? identity)
    {
        SelectedTab = 0;
        ShowAllCommand.Execute(null); NodeOnly = false;
        if (identity is { } key) { SearchText = $"pid:{key.ProcessId}"; SelectedProcess = _rows.FirstOrDefault(r => r.Identity == key); }
        else SelectedProcess = null;
        if (SelectedProcess is null) Status = "Incarnazione non più presente o non verificabile: nessuna selezione per il solo PID.";
    }
    private void RefreshFilter()
    {
        Processes.Refresh(); if (SelectedProcess is { } selected && !Matches(selected)) SelectedProcess = null;
        NotifyViewState();
    }
    private void NotifyViewState() { foreach (string property in new[] { nameof(CountText), nameof(CollectionSummary), nameof(FilterText), nameof(ScopeName), nameof(ScopePath), nameof(EmptyText), nameof(IsEmpty) }) OnPropertyChanged(property); }
    private void RaiseCommands()
    {
        foreach (var command in new[] { RegisterCommand, EditCommand, RemoveCommand, ToggleContextCommand, AssociateCommand }) command.NotifyCanExecuteChanged();
        foreach (var command in new[] { ClearAssociationCommand, ShowProcessCommand, ShowEndpointsCommand }) command.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanEdit));
    }
    public async Task StopAsync()
    {
        if (_stopped) return;
        if (!Sessions.TryBeginClose()) throw new InvalidOperationException("ActiveManagedSessions");
        _stopped = true; _lifetime.Cancel(); _coordinator.Changed -= OnProjection;
        await Task.WhenAll(_initialization, _coordinator.StopAsync(), Sessions.StopAsync(), RegisterCommand.ExecutionTask ?? Task.CompletedTask,
            EditCommand.ExecutionTask ?? Task.CompletedTask, RemoveCommand.ExecutionTask ?? Task.CompletedTask,
            ToggleContextCommand.ExecutionTask ?? Task.CompletedTask, AssociateCommand.ExecutionTask ?? Task.CompletedTask).ConfigureAwait(false);
        _lifetime.Dispose();
    }
}

public static class WorkspaceText
{
    public static string Reason(string code) => code switch
    {
        "Available" => "Cartella disponibile",
        "DirectoryUnavailableOrUnsupported" => "Cartella assente, non accessibile o collegamento non supportato",
        "ServiceDirectoryUnavailable" => "Uno o più servizi hanno una cartella non disponibile",
        "RegisteredServiceEntry" => "Script assoluto sotto la cartella del servizio registrato",
        "WorkspaceOnly" => "Workspace riconoscibile; servizio non identificato",
        "WorkspaceKnownServiceAmbiguous" => "Workspace riconoscibile; più servizi candidati",
        "ExplicitForThisIncarnation" => "Scelta esplicita dell'utente per questa incarnazione",
        "AmbiguousRoots" => "Più workspace candidati: nessuna scelta automatica",
        "RelativeOrUnsupportedEntry" => "Script relativo o percorso non supportato: cartella di avvio non verificabile",
        "ContextDisabled" => "Lettura del contesto non consentita",
        "NoRegisteredWorkspace" => "Registra una cartella per confrontare gli script",
        "NoRegisteredRoot" => "Nessuno script valido sotto una cartella registrata",
        "NoAvailableRoot" => "Nessuna cartella registrata disponibile",
        "PendingOrExpired" => "Contesto in attesa o scaduto; nessuna inferenza corrente",
        "UnsupportedRuntime" => "Riconoscimento automatico disponibile solo per Node",
        "NativeIdentityMissing" => "Creazione del processo non disponibile",
        "MicrosecondCollision" => "Identità discordanti nello stesso microsecondo: inferenza rifiutata",
        "AccountScopeUnavailable" => "Processo fuori dal proprio account o account non verificabile",
        "NativeUnavailable" => "Identità nativa non accessibile",
        "IdentityUnverifiable" or "NativeIdentityChanged" or "IdentityChangedOrExited" => "Identità cambiata o non verificabile",
        "Exited" => "Processo terminato durante la lettura",
        "MissingCommandLine" => "Metadati di avvio non disponibili",
        "WmiUnavailable" or "ContextUnavailable" or "NoWmiRow" => "Contesto del processo non disponibile",
        "UnsupportedOptionOrMode" or "UnsupportedEntryType" or "NoEntryPoint" or "InvalidCommandLine" or "ArgumentParsingFailed" => "Modalità di avvio Node non supportata",
        "ContradictoryEvidence" => "Evidenze discordanti: associazione automatica rifiutata",
        _ => "Dati insufficienti o non supportati per l'attribuzione"
    };
    public static string Evidence(string code) => code switch
    {
        "RegisteredRootContainsEntry" => "Script nella cartella registrata",
        "MicrosecondCompatibilityInformationalOnly" => "Timestamp WMI compatibile al microsecondo; correlazione informativa",
        "ExactWmiTimestampInformationalOnly" => "Timestamp WMI coincidente; correlazione informativa",
        "UserAssociationNotOwnership" => "Associazione dichiarata dall'utente; non proprietà o autorizzazione",
        "ConflictingContext" => "Il contesto osservato è discordante con la scelta manuale",
        _ => "Identità nativa esatta della sessione verificata per l'associazione"
    };
}
