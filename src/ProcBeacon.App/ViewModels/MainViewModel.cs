using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Actions;
using ProcBeacon.Core.Diagnostics;
using ProcBeacon.Windows.Services;
using ProcBeacon.Windows.Diagnostics;

namespace ProcBeacon.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IPortMonitor _monitor;
    private readonly IUiDispatcher _dispatcher;
    private readonly ObservableCollection<PortRowViewModel> _rows = [];
    private string _searchText = string.Empty;
    private ProtocolFilter _protocol;
    private IpFamilyFilter _family;
    private PortRowViewModel? _selectedRow;
    private IReadOnlyList<CollectionIssue> _issues = Array.Empty<CollectionIssue>();
    private PortSnapshot? _snapshot;
    private MonitorState _state = MonitorState.Stopped;
    private string? _error;
    private long _lastSequence;
    private bool _stopped;
    private bool _issuesExpanded;
    private int _activePage;
    private ProcessIdentity? _identityFilter;
    private string _navigationNotice = string.Empty;
    private bool _portsInspectorOpen, _portsCompact, _syncingPortSelection, _updatingPorts;
    private int _portsInspectorTab;

    public MainViewModel(IPortMonitor monitor, IUiDispatcher dispatcher, IProcessActions? actions = null,
        IProcessControlService? processControl = null, IProcessActionConfirmation? confirmation = null, WorkspaceViewModel? workspaces = null,
        ILocalEndpointProbe? portProbe = null, IGlobalSearchService? globalSearch = null)
    {
        _monitor = monitor;
        _dispatcher = dispatcher;
        Ports = new ListCollectionView(_rows) { Filter = value => Matches((PortRowViewModel)value) };
        Ports.SortDescriptions.Add(new(nameof(PortRowViewModel.LocalPort), ListSortDirection.Ascending));
        RefreshCommand = new RelayCommand(_monitor.Refresh);
        ToggleMonitoringCommand = new RelayCommand(() => { if (IsPaused) _monitor.Refresh(); else _monitor.Pause(); });
        ClearFiltersCommand = new RelayCommand(() =>
        {
            _identityFilter = null;
            _localPortFilter = null;
            NavigationNotice = string.Empty;
            SearchText = string.Empty;
            SelectedProtocol = ProtocolFilter.All;
            SelectedFamily = IpFamilyFilter.All;
            RefreshFilter();
        });
        Processes = new(monitor, actions ?? new WindowsProcessActions(), ShowPortsForProcess);
        Performance = new(monitor);
        Summary = new(Performance, process => NavigateProcess(process.ProcessId, process.Identity));
        PortDiagnostics = new(monitor, actions ?? new WindowsProcessActions(), portProbe ?? new LocalEndpointProbe(),
            NavigateProcess, ShowPort, NavigateWorkspace);
        PortDiagnostics.PropertyChanged += OnPortDiagnosticsChanged;
        TogglePortsInspectorCommand = new RelayCommand(() => PortsInspectorOpen = !PortsInspectorOpen);
        LookupLocalPortCommand = new RelayCommand(() => { PortsInspectorTab = 0; PortsInspectorOpen = true; });
        PreparePortProbeCommand = new RelayCommand(() =>
        { PortDiagnostics.UseSelectedProbeCommand.Execute(null); PortsInspectorTab = 2; PortsInspectorOpen = true; }, () => PortDiagnostics.UseSelectedProbeCommand.CanExecute(null));
        SafeActions = new(monitor, processControl ?? new WindowsProcessControlService(), confirmation ?? new WpfProcessActionConfirmation(), () => Processes.SelectedRow?.Process);
        var disabled = new DisabledWorkspaceProvider();
        Workspaces = workspaces ?? new(new WorkspaceCoordinator(disabled, disabled, disabled), new MemoryWorkspaceStore(), dispatcher);
        Workspaces.ProcessRequested += process => NavigateProcess(process.ProcessId, process.Identity);
        Workspaces.EndpointsRequested += ShowEndpoints;
        Workspaces.Sessions.ProcessRequested += process => NavigateProcess(process.ProcessId, process.Identity);
        Workspaces.Sessions.EndpointsRequested += ShowEndpoints;
        Workspaces.Sessions.PortRequested += InspectLocalPort;
        Workspaces.Sessions.WorkspaceRequested += id => { Workspaces.SelectedTab = 0; Workspaces.SelectedWorkspace = Workspaces.Catalog.FirstOrDefault(w => w.Id == id); ActivePage = 5; };
        Workspaces.ProjectionApplied += PortDiagnostics.ApplyProjection;
        Workspaces.ProjectionApplied += Processes.ApplyProjection;
        Processes.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(ProcessManagerViewModel.SelectedRow)) SafeActions.SelectionChanged(); };
        ShowPortsCommand = new RelayCommand(() => IsProcessesActive = false);
        ShowProcessesCommand = new RelayCommand(() => IsProcessesActive = true);
        ShowPerformanceCommand = new RelayCommand(() => ActivePage = 2);
        ShowCpuResourcesCommand = new RelayCommand(() => { Performance.SelectedResource = 0; ActivePage = 2; });
        ShowMemoryResourcesCommand = new RelayCommand(() => { Performance.SelectedResource = 1; ActivePage = 2; });
        ShowResourceProcessesCommand = new RelayCommand(() =>
        {
            Processes.ClearSearchCommand.Execute(null); Processes.SelectedRow = null;
            Processes.Processes.SortDescriptions.Clear();
            Processes.Processes.SortDescriptions.Add(new(Performance.SelectedResource == 1 ? nameof(ProcessRowViewModel.WorkingSetBytes) : nameof(ProcessRowViewModel.CpuPercent), ListSortDirection.Descending));
            ActivePage = 1;
        });
        ShowWorkspacesCommand = new RelayCommand(() => ActivePage = 5);
        ShowProcessWorkspaceCommand = new RelayCommand(() =>
        { Workspaces.SelectProcess(Processes.SelectedRow?.Identity); ActivePage = 5; }, () => Processes.SelectedRow?.Identity is not null);
        Processes.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(ProcessManagerViewModel.SelectedRow)) ShowProcessWorkspaceCommand.NotifyCanExecuteChanged(); };
        InspectProcessCommand = new RelayCommand(() =>
        {
            if (SelectedRow?.ProcessId is not { } pid) return;
            Processes.SelectFromPort(pid, SelectedRow.ObservedProcess?.Identity);
            IsProcessesActive = true;
        }, () => SelectedRow?.ProcessId is not null);
        InitializeSearch(globalSearch ?? new GlobalSearchService());
        _monitor.Updated += OnMonitorUpdated;
    }

    public event EventHandler? RowsUpdating;
    public event EventHandler? RowsUpdated;
    public ICollectionView Ports { get; }
    public IRelayCommand RefreshCommand { get; }
    public IRelayCommand ToggleMonitoringCommand { get; }
    public IRelayCommand ClearFiltersCommand { get; }
    public ProcessManagerViewModel Processes { get; }
    public PerformanceViewModel Performance { get; }
    public SystemSummaryViewModel Summary { get; }
    public PortDiagnosticsViewModel PortDiagnostics { get; }
    public IRelayCommand TogglePortsInspectorCommand { get; }
    public IRelayCommand LookupLocalPortCommand { get; }
    public IRelayCommand PreparePortProbeCommand { get; }
    public bool PortsInspectorOpen { get => _portsInspectorOpen; set => SetProperty(ref _portsInspectorOpen, value); }
    public bool PortsCompact { get => _portsCompact; set => SetProperty(ref _portsCompact, value); }
    public int PortsInspectorTab { get => _portsInspectorTab; set { if (SetProperty(ref _portsInspectorTab, value)) OnPropertyChanged(nameof(PortsWideInspector)); } }
    public bool PortsWideInspector => PortsInspectorTab is 1 or 2;
    public SafeProcessActionsViewModel SafeActions { get; }
    public WorkspaceViewModel Workspaces { get; }
    public IRelayCommand ShowWorkspacesCommand { get; }
    public IRelayCommand ShowProcessWorkspaceCommand { get; }
    public IRelayCommand ShowPerformanceCommand { get; }
    public IRelayCommand ShowCpuResourcesCommand { get; }
    public IRelayCommand ShowMemoryResourcesCommand { get; }
    public IRelayCommand ShowResourceProcessesCommand { get; }
    public IRelayCommand ShowPortsCommand { get; }
    public IRelayCommand ShowProcessesCommand { get; }
    public IRelayCommand InspectProcessCommand { get; }
    public bool IsProcessesActive
    {
        get => ActivePage == 1;
        set => ActivePage = value ? 1 : 0;
    }
    private int ActivePage
    {
        get => _activePage;
        set { if (SetProperty(ref _activePage, value)) { OnPropertyChanged(nameof(IsPortsActive)); OnPropertyChanged(nameof(IsProcessesActive)); OnPropertyChanged(nameof(IsPerformanceActive)); OnPropertyChanged(nameof(IsWorkspacesActive)); OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(AreaTitle)); } }
    }
    public bool IsPortsActive => ActivePage == 0;
    public bool IsPerformanceActive => ActivePage == 2;
    public bool IsWorkspacesActive => ActivePage == 5;
    public string NavigationNotice { get => _navigationNotice; private set => SetProperty(ref _navigationNotice, value); }
    public string AreaTitle => IsWorkspacesActive ? "Workspaces" : IsPerformanceActive ? "System" : IsProcessesActive ? "Processes" : "Ports";
    public string MonitorActionText => IsPaused ? "Riprendi monitor" : "Pausa monitor";
    public string Title => IsWorkspacesActive ? "ProcBeacon · Workspaces" : IsPerformanceActive ? "ProcBeacon · System" : IsProcessesActive ? "ProcBeacon · Process Manager" : "ProcBeacon · Port Manager";
    public string SearchText
    {
        get => _searchText;
        set { if (SetProperty(ref _searchText, value)) { _identityFilter = null; _localPortFilter = null; NavigationNotice = string.Empty; RefreshFilter(); } }
    }
    public ProtocolFilter SelectedProtocol { get => _protocol; set { if (SetProperty(ref _protocol, value)) RefreshFilter(); } }
    public IpFamilyFilter SelectedFamily { get => _family; set { if (SetProperty(ref _family, value)) RefreshFilter(); } }
    public PortRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (!SetProperty(ref _selectedRow, value)) return;
            if (!_syncingPortSelection && !_updatingPorts)
            {
                _syncingPortSelection = true;
                try { if (value is null) PortDiagnostics.Selected = null; else { PortDiagnostics.InspectEndpoint(value); PortsInspectorOpen = true; } }
                finally { _syncingPortSelection = false; }
            }
            OnPropertyChanged(nameof(SelectionText)); InspectProcessCommand.NotifyCanExecuteChanged();
        }
    }
    public bool IssuesExpanded { get => _issuesExpanded; set => SetProperty(ref _issuesExpanded, value); }
    public IReadOnlyList<CollectionIssue> Issues => _issues;
    public bool HasIssues => Issues.Count > 0;
    public bool HasError => _error is not null;
    public bool IsPaused => _state == MonitorState.Paused;
    public bool IsScanning => _state == MonitorState.Scanning;
    public string MonitoringButtonText => IsPaused ? "Riprendi" : "Sospendi";
    public string ActivityText => IsScanning ? "Raccolta in corso…" : IsPaused ? "Aggiornamento sospeso" : "Automatico · ogni 2 s";
    public string StatusText => HasError ? "Errore" : _snapshot is null
        ? IsPaused ? "Sospeso" : "In attesa" : _snapshot.IsComplete ? "Completa" : "Parziale";
    public bool IsPartial => _snapshot is { IsComplete: false };
    public string StatusDescription => HasError
        ? $"Raccolta non riuscita: {_error}. " + (_snapshot is null ? "Nessuno snapshot disponibile; riprova con Refresh." : "I dati mostrati appartengono all'ultimo snapshot disponibile.")
        : _snapshot is null ? "La prima raccolta verrà visualizzata qui."
        : HasIssues ? $"{Issues.Count} segnalazioni: alcuni stati TCP o dettagli dei processi non sono disponibili. I dati restano consultabili."
        : "Tutte le tabelle richieste sono state lette senza segnalazioni.";
    public string LastUpdatedText => _snapshot is null ? "Nessun aggiornamento" : $"Aggiornato alle {_snapshot.CompletedAt.ToLocalTime():HH:mm:ss}";
    public string SnapshotTimeText => _snapshot is null ? "—" :
        $"Inizio {_snapshot.CapturedAt.ToLocalTime():HH:mm:ss} · durata {(_snapshot.CompletedAt - _snapshot.CapturedAt).TotalMilliseconds:F0} ms";
    public string CountText => $"{Ports.Cast<object>().Count():N0} di {_rows.Count:N0} endpoint";
    public bool IsEmpty => Ports.IsEmpty;
    public string EmptyText => _snapshot is null ? HasError ? "Nessuno snapshot disponibile. Riprova con Refresh." : "In attesa degli endpoint Windows…"
        : _rows.Count == 0 && !_snapshot.IsComplete ? "Nessun endpoint disponibile: consulta le segnalazioni della raccolta."
        : "Nessun endpoint corrisponde ai filtri correnti.";
    public string SelectionText => SelectedRow is null ? "Seleziona una riga per vedere il percorso del processo." :
        $"PID {SelectedRow.ProcessIdText} · {SelectedRow.ProcessNameText}  —  {SelectedRow.ProcessPath}";

    public void Start()
    {
        GlobalSearch.Resume();
        _ = Workspaces.StartAsync();
        Processes.ResumeActions();
        PortDiagnostics.Resume();
        SafeActions.ResumeActions();
        if (_stopped) { _monitor.Updated += OnMonitorUpdated; _stopped = false; }
        _monitor.Start();
    }

    public async Task StopAsync()
    {
        _stopped = true;
        _searchBack = null; RaiseSearchBack();
        _monitor.Updated -= OnMonitorUpdated;
        await Task.WhenAll(GlobalSearch.StopAsync(), Processes.StopActionsAsync(), PortDiagnostics.StopAsync(), SafeActions.StopAsync(), Workspaces.StopAsync(), _monitor.StopAsync()).ConfigureAwait(false);
    }

    private void OnMonitorUpdated(object? sender, MonitorUpdate update) => _dispatcher.Post(() =>
    {
        // A valid update may have become stale while queued on the dispatcher.
        if (_stopped || update.Generation != _monitor.Generation || update.Sequence <= _lastSequence) return;
        _lastSequence = update.Sequence;
        _state = update.State;
        _updatingPorts = true;
        try
        {
        PortDiagnostics.Apply(update);
        Processes.Apply(update);
        Workspaces.Apply(update);
        Performance.Apply(update);
        Summary.Apply(update);
        SafeActions.SelectionChanged();
        if (update.Snapshot is { NetworkError: null }) { ApplySnapshot(update.Snapshot); _error = null; }
        else if (update.Snapshot is not null) { _error = update.Snapshot.NetworkError; ApplyIssues(update.Snapshot.Issues); }
        else if (update.State == MonitorState.Error) _error = update.Error ?? "Errore non specificato";
        }
        finally { _updatingPorts = false; }
        SynchronizePortCandidate();
        RaiseStatusProperties();
        InspectProcessCommand.NotifyCanExecuteChanged();
        GlobalSearch.RefreshSource();
    });

    private void OnPortDiagnosticsChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(PortDiagnosticsViewModel.Selected) && !_syncingPortSelection && !_updatingPorts) SynchronizePortCandidate();
        PreparePortProbeCommand.NotifyCanExecuteChanged();
    }
    private void SynchronizePortCandidate()
    {
        _syncingPortSelection = true;
        try
        {
            var selected = PortDiagnostics.Selected;
            var key = selected is null ? (DiagnosticEndpointKey?)null : DiagnosticEndpointKey.From(selected.Entry);
            if (key.HasValue && SelectedRow is { } current && _rows.Contains(current) && Matches(current) && MatchesKey(current, key.Value)) return;
            SelectedRow = key.HasValue ? _rows.FirstOrDefault(row => Matches(row) &&
                MatchesKey(row, key.Value)) : null;
        }
        finally { _syncingPortSelection = false; }
    }
    private static bool MatchesKey(PortRowViewModel row, DiagnosticEndpointKey key) =>
        new DiagnosticEndpointKey(row.Endpoint.Protocol, row.LocalAddress, row.LocalPort, row.Endpoint.RemoteAddress?.ToString(), row.RemotePort, row.ProcessId, row.ObservedProcess?.Identity) == key;
    private void InspectLocalPort(int port)
    {
        PortDiagnostics.Query = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PortDiagnostics.Protocol = ProtocolFilter.All; PortDiagnostics.AddressFilter = "";
        LookupLocalPortCommand.Execute(null); ActivePage = 0;
    }

    private void ApplySnapshot(PortSnapshot snapshot)
    {
        RowsUpdating?.Invoke(this, EventArgs.Empty);
        var selected = SelectedRow;
        var pool = _rows.GroupBy(row => row.Key).ToDictionary(group => group.Key, group => new Queue<PortRowViewModel>(group));
        var next = new List<PortRowViewModel>(snapshot.Entries.Count);
        bool refreshView = false;
        // Apply source changes immediately: ListCollectionView cannot process incremental
        // CollectionChanged events while its currency is deferred. Layout still happens after this UI turn.
        {
            foreach (var entry in snapshot.Entries)
            {
                var key = new PortRowViewModel(entry).Key;
                PortRowViewModel row;
                if (pool.TryGetValue(key, out var matches) && matches.Count > 0)
                {
                    row = matches.Dequeue();
                    bool wasVisible = Matches(row);
                    string state = row.StateText, remote = row.RemoteAddress;
                    string? name = row.ProcessName;
                    row.Update(entry);
                    // Key fields cannot change on a retained row. These three displayed
                    // sort keys can, as can membership of the process-name filter.
                    refreshView |= wasVisible != Matches(row) || Ports.SortDescriptions.Any(sort => sort.PropertyName switch
                    {
                        nameof(PortRowViewModel.StateText) => state != row.StateText,
                        nameof(PortRowViewModel.RemoteAddress) => remote != row.RemoteAddress,
                        nameof(PortRowViewModel.ProcessName) => name != row.ProcessName,
                        _ => false
                    });
                }
                else row = new(entry);
                next.Add(row);
            }
            var retained = next.ToHashSet();
            for (int index = _rows.Count - 1; index >= 0; index--)
                if (!retained.Contains(_rows[index])) _rows.RemoveAt(index);
            for (int index = 0; index < next.Count; index++)
            {
                if (index < _rows.Count && ReferenceEquals(_rows[index], next[index])) continue;
                int oldIndex = _rows.IndexOf(next[index]);
                if (oldIndex >= 0) _rows.Move(oldIndex, index); else _rows.Insert(index, next[index]);
            }
            // Incremental additions/removals already update the collection view. A Reset
            // on every poll rebuilds DataGrid automation peers even for unchanged rows.
            if (refreshView) Ports.Refresh();
        }
        _snapshot = snapshot;
        ApplyIssues(snapshot.Issues);
        SelectedRow = selected is not null && _rows.Contains(selected) && Matches(selected) ? selected : null;
        OnPropertyChanged(nameof(SelectionText));
        RowsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyIssues(IReadOnlyList<CollectionIssue> issues)
    {
        if (_issues.SequenceEqual(issues)) return;
        _issues = issues;
        OnPropertyChanged(nameof(Issues)); OnPropertyChanged(nameof(HasIssues));
    }

    private void NavigateProcess(int pid, ProcessIdentity? expected)
    { Processes.SelectFromPort(pid, expected); ActivePage = 1; }
    private void NavigateWorkspace(ProcessIdentity identity)
    { Workspaces.SelectProcess(identity); ActivePage = 5; }

    private void ShowPort(int port)
    {
        ClearFiltersCommand.Execute(null);
        SearchText = $"port:{port}";
        ActivePage = 0;
    }

    private void ShowPortsForProcess(ProcessRowViewModel process) => ShowEndpoints(process.Process);

    private void ShowEndpoints(ProcessSnapshot process)
    {
        SearchText = $"pid:{process.ProcessId}";
        SelectedProtocol = ProtocolFilter.All;
        SelectedFamily = IpFamilyFilter.All;
        _identityFilter = process.Identity;
        NavigationNotice = process.Identity is null
            ? "Filtro sul solo PID: identità non verificabile; la corrispondenza può cambiare fra snapshot."
            : $"Filtro PID {process.ProcessId} e creazione {process.CreatedAt?.ToLocalTime():g}; nessuna attribuzione a un PID riutilizzato. Letture non atomiche.";
        RefreshFilter();
        IsProcessesActive = false;
    }

    private bool Matches(PortRowViewModel row) =>
        (!_localPortFilter.HasValue || row.LocalPort == _localPortFilter) &&
        (!_identityFilter.HasValue || row.ObservedProcess?.Identity == _identityFilter) &&
        PortFilter.Matches(row, SearchText, SelectedProtocol, SelectedFamily);
    private void RefreshFilter()
    {
        Ports.Refresh();
        if (SelectedRow is not null && !Matches(SelectedRow)) SelectedRow = null;
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void RaiseStatusProperties()
    {
        foreach (string property in new[] { nameof(HasError), nameof(IsPaused),
            nameof(IsScanning), nameof(MonitoringButtonText), nameof(MonitorActionText), nameof(ActivityText), nameof(StatusText),
            nameof(StatusDescription), nameof(IsPartial), nameof(LastUpdatedText), nameof(SnapshotTimeText),
            nameof(CountText), nameof(IsEmpty), nameof(EmptyText) }) OnPropertyChanged(property);
    }
}
