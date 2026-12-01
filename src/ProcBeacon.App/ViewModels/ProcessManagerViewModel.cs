using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.App.ViewModels;

/// <summary>Child presentation only: the shell owns the single monitor and dispatcher subscription.</summary>
public sealed class ProcessManagerViewModel : ObservableObject
{
    private readonly ObservableCollection<ProcessRowViewModel> _rows = [];
    private readonly IProcessActions _actions;
    private CancellationTokenSource _lifetime = new();
    private ProcessRowViewModel? _selected;
    private string _search = string.Empty, _notice = string.Empty, _actionStatus = string.Empty, _runtimeFilter = "Tutti";
    private PortSnapshot? _ports;
    private WorkspaceProjection? _projection;
    private long _generation, _sequence, _workspaceRevision;
    private bool _networkFailed;
    private int _inspectorTab;
    private ProcessInventory? _snapshot;
    private IReadOnlyList<CollectionIssue> _issues = [];
    private string? _error;
    private MonitorState _state;
    private bool _issuesExpanded;
    private bool _detailsExpanded;
    private bool _compactLayout;
    private bool _actionsStopped;

    public ProcessManagerViewModel(IPortMonitor monitor, IProcessActions actions, Action<ProcessRowViewModel> showPorts)
    {
        _actions = actions;
        Processes = new ListCollectionView(_rows) { Filter = value => MatchesAll((ProcessRowViewModel)value) };
        Processes.SortDescriptions.Add(new(nameof(ProcessRowViewModel.Name), ListSortDirection.Ascending));
        RefreshCommand = new RelayCommand(monitor.Refresh);
        ToggleMonitoringCommand = new RelayCommand(() => { if (IsPaused) monitor.Refresh(); else monitor.Pause(); });
        ClearSearchCommand = new RelayCommand(() => { RuntimeFilter = "Tutti"; SearchText = string.Empty; });
        ToggleInspectorCommand = new RelayCommand(() => DetailsExpanded = !DetailsExpanded);
        ShowPortsCommand = new RelayCommand(() => showPorts(SelectedRow!), () => SelectedRow is not null);
        CopyPidCommand = new RelayCommand(() => Copy(SelectedRow!.ProcessId.ToString(CultureInfo.InvariantCulture)), () => SelectedRow is not null);
        CopyNameCommand = new RelayCommand(() => Copy(SelectedRow!.Name!), () => !string.IsNullOrEmpty(SelectedRow?.Name));
        CopyPathCommand = new RelayCommand(() => Copy(SelectedRow!.ExecutablePath!), () => !string.IsNullOrEmpty(SelectedRow?.ExecutablePath));
        OpenFolderCommand = new AsyncRelayCommand(OpenFolderAsync,
            () => ExecutablePathPolicy.NormalizeLocalExecutable(SelectedRow?.ExecutablePath) is not null);
    }

    public event EventHandler? RowsUpdating;
    public event EventHandler? RowsUpdated;
    public ICollectionView Processes { get; }
    public IReadOnlyList<ProcessRowViewModel> ObservedProcesses => _rows;
    public DateTimeOffset? InventoryCapturedAt => _snapshot?.CapturedAt;
    public IRelayCommand RefreshCommand { get; }
    public IRelayCommand ToggleMonitoringCommand { get; }
    public IRelayCommand ClearSearchCommand { get; }
    public IRelayCommand ToggleInspectorCommand { get; }
    public IRelayCommand ShowPortsCommand { get; }
    public IRelayCommand CopyPidCommand { get; }
    public IRelayCommand CopyNameCommand { get; }
    public IRelayCommand CopyPathCommand { get; }
    public IAsyncRelayCommand OpenFolderCommand { get; }
    public string SearchText
    {
        get => _search;
        set { if (SetProperty(ref _search, value)) { Notice = string.Empty; RefreshFilter(); } }
    }
    public string RuntimeFilter { get => _runtimeFilter; set { if (value is not null && SetProperty(ref _runtimeFilter, value)) { Notice = string.Empty; RefreshFilter(); } } }
    public IReadOnlyList<string> RuntimeChoices => new[] { "Tutti" }.Concat(_rows.Select(r => r.Runtime).Distinct().Order()).Append(RuntimeFilter).Distinct().ToArray();
    public int InspectorTab { get => _inspectorTab; set { if (SetProperty(ref _inspectorTab, value)) OnPropertyChanged(nameof(WideInspector)); } }
    public bool WideInspector => InspectorTab is 1 or 2;
    private bool MatchesAll(ProcessRowViewModel row) => Matches(row, SearchText) && (RuntimeFilter == "Tutti" || row.Runtime == RuntimeFilter);
    private void RefreshFilter() { Processes.Refresh(); if (SelectedRow is { } row && !MatchesAll(row)) SelectedRow = null; RaiseCounts(); }
    public ProcessRowViewModel? SelectedRow
    {
        get => _selected;
        set { if (SetProperty(ref _selected, value)) { ActionStatus = Notice = string.Empty; if (value is not null) DetailsExpanded = true; OnPropertyChanged(nameof(HasSelection)); RefreshCommands(); } }
    }
    public bool HasSelection => SelectedRow is not null;
    public string Notice { get => _notice; set => SetProperty(ref _notice, value); }
    public string ActionStatus { get => _actionStatus; private set => SetProperty(ref _actionStatus, value); }
    public bool IssuesExpanded
    {
        get => _issuesExpanded;
        set => SetProperty(ref _issuesExpanded, value);
    }
    public bool DetailsExpanded
    {
        get => _detailsExpanded;
        set => SetProperty(ref _detailsExpanded, value);
    }
    public bool IsCompactLayout
    {
        get => _compactLayout;
        set => SetProperty(ref _compactLayout, value);
    }
    public IReadOnlyList<CollectionIssue> Issues => _issues;
    public bool HasIssues => Issues.Count > 0;
    public bool HasError => _error is not null;
    public bool IsPartial => _snapshot is { IsComplete: false } || HasIssues;
    public bool IsPaused => _state == MonitorState.Paused;
    public bool IsScanning => _state == MonitorState.Scanning;
    public bool IsEmpty => Processes.IsEmpty;
    public string CountText => $"{Processes.Cast<object>().Count():N0} di {_rows.Count:N0} processi";
    public string MonitoringButtonText => IsPaused ? "Riprendi" : "Sospendi";
    public string ActivityText => IsScanning ? "Raccolta in corso…" : IsPaused ? "Aggiornamento sospeso" : "Automatico · ogni 2 s";
    public string LastUpdatedText => _snapshot is null ? "Nessun aggiornamento" : $"Aggiornato alle {_snapshot.CompletedAt.ToLocalTime():HH:mm:ss}";
    public string StatusText => HasError ? "Errore" : _snapshot is null ? "In attesa" : IsPartial ? "Parziale" : "Completa";
    public string QualitySummary => $"Inventario: {StatusText}" + (_snapshot is not null && (HasError || IsPaused) ? " · dati precedenti" : "") + (_networkFailed ? " · rete non disponibile" : "") + $" · {LastUpdatedText}";
    public string StatusDescription => HasError ? $"{_error}. Ultimo snapshot valido conservato."
        : _snapshot is null ? "In attesa dei processi Windows."
        : HasIssues ? $"{Issues.Count} segnalazioni: informazioni o endpoint non interamente disponibili."
        : "Raccolta senza segnalazioni. CPU n/d senza baseline o dato valido; consulta i dettagli del processo.";
    public string EmptyText => _snapshot is null ? HasError ? "Nessuno snapshot disponibile. Riprova con Refresh." : "In attesa dei processi Windows…"
        : _rows.Count == 0 && IsPartial ? "Nessun processo disponibile: consulta le segnalazioni."
        : "Nessun processo corrisponde alla ricerca.";

    public void Apply(MonitorUpdate update)
    {
        _generation = update.Generation; _sequence = update.Sequence;
        _state = update.State;
        if (update.Snapshot is { } received) _networkFailed = received.NetworkError is not null;
        else if (update.State == MonitorState.Error) _networkFailed = true;
        if (update.Snapshot is { Processes: { } inventory } snapshot)
        {
            _issues = inventory.Issues;
            _error = inventory.Error;
            if (_error is null) ApplySnapshot(snapshot, inventory);
        }
        else if (update.State == MonitorState.Error) _error = update.Error ?? "Raccolta non riuscita";
        UpdateContexts();
        foreach (string property in new[] { nameof(Issues), nameof(HasIssues), nameof(HasError), nameof(IsPartial), nameof(IsPaused),
            nameof(IsScanning), nameof(ActivityText), nameof(MonitoringButtonText), nameof(LastUpdatedText), nameof(StatusText),
            nameof(StatusDescription), nameof(EmptyText), nameof(QualitySummary) }) OnPropertyChanged(property);
        RaiseCounts();
    }

    private void ApplySnapshot(PortSnapshot ports, ProcessInventory inventory)
    {
        RowsUpdating?.Invoke(this, EventArgs.Empty);
        var selected = SelectedRow;
        var existing = _rows.Where(row => row.Identity.HasValue).ToDictionary(row => row.Identity!.Value);
        var lookup = ports.Entries.ToLookup(entry => entry.Endpoint.OwnerProcessId);
        var next = new List<ProcessRowViewModel>(inventory.Entries.Count);
        bool refresh = false;
        foreach (var reading in inventory.Entries)
        {
            var association = ProcessCorrelation.Associate(reading.Process, ports, lookup[reading.Process.ProcessId]);
            var issues = inventory.Issues.Where(issue => issue.ProcessId is null || issue.ProcessId == reading.Process.ProcessId).ToArray();
            if (reading.Process.Identity is { } identity && existing.TryGetValue(identity, out var row))
            {
                bool visible = MatchesAll(row);
                var before = row.Process; var cpu = row.CpuPercent; var count = row.EndpointCount;
                row.Update(reading, association, issues);
                refresh |= visible != MatchesAll(row) || Processes.SortDescriptions.Any(sort => sort.PropertyName switch
                {
                    nameof(ProcessRowViewModel.Name) => before.Name != row.Name,
                    nameof(ProcessRowViewModel.CpuPercent) => cpu != row.CpuPercent,
                    nameof(ProcessRowViewModel.WorkingSetBytes) => before.WorkingSetBytes != row.WorkingSetBytes,
                    nameof(ProcessRowViewModel.EndpointCount) => count != row.EndpointCount,
                    nameof(ProcessRowViewModel.ExecutablePath) => before.ExecutablePath != row.ExecutablePath,
                    nameof(ProcessRowViewModel.Runtime) => before.Name != row.Name || before.ExecutablePath != row.ExecutablePath,
                    _ => false
                });
            }
            else row = new(reading, association, issues);
            next.Add(row);
        }
        var retained = next.ToHashSet();
        for (int index = _rows.Count - 1; index >= 0; index--) if (!retained.Contains(_rows[index])) _rows.RemoveAt(index);
        for (int index = 0; index < next.Count; index++)
        {
            if (index < _rows.Count && ReferenceEquals(_rows[index], next[index])) continue;
            int old = _rows.IndexOf(next[index]);
            if (old >= 0) _rows.Move(old, index); else _rows.Insert(index, next[index]);
        }
        if (refresh) Processes.Refresh();
        _snapshot = inventory;
        _ports = ports;
        SelectedRow = selected is not null && _rows.Contains(selected) && MatchesAll(selected) ? selected : null;
        OnPropertyChanged(nameof(RuntimeChoices));
        RefreshCommands();
        RowsUpdated?.Invoke(this, EventArgs.Empty);
    }

    public void SelectFromPort(int pid, ProcessIdentity? expected)
    {
        RuntimeFilter = "Tutti";
        SearchText = $"pid:{pid}";
        SelectedRow = expected is { } identity && identity.ProcessId == pid ? _rows.FirstOrDefault(row => row.Identity == identity) : null;
        Notice = SelectedRow is null ? "Identità del processo non verificabile o non più presente: nessuna selezione automatica per il solo PID."
            : "Processo individuato tramite PID e creazione osservati. Porte e processi non sono uno snapshot atomico.";
    }

    public void ApplyProjection(WorkspaceProjection projection)
    {
        if (_actionsStopped || projection.Revision <= _workspaceRevision || projection.BaseGeneration != _generation || projection.BaseSequence < _sequence) return;
        _workspaceRevision = projection.Revision; _projection = projection; UpdateContexts();
    }
    private void UpdateContexts()
    {
        // Same informational join as P1: current generation/inventory, exact native
        // identity and non-atomic endpoint correlation. Never grants action rights.
        var contexts = !_networkFailed && !HasError && _state is not (MonitorState.Paused or MonitorState.Error or MonitorState.Stopped) &&
            _ports is { } ports && _projection is { Previous: false } projection && projection.BaseGeneration == _generation && projection.CapturedAt == _snapshot?.CapturedAt
            ? projection.Processes.Where(p => p.Reading.Process.Identity.HasValue).ToDictionary(p => p.Reading.Process.Identity!.Value) : [];
        bool resort = false;
        foreach (var row in _rows)
        {
            var before = row.WorkspaceService;
            WorkspaceProcessRow? context = null;
            if (row.Identity is { } identity && contexts.TryGetValue(identity, out var observed) && _ports is { } snapshot &&
                ProcessCorrelation.Associate(observed.Reading.Process, snapshot, snapshot.Entries.Where(e => e.Endpoint.OwnerProcessId == identity.ProcessId)).Available)
                context = new(observed, _projection!.Configuration);
            row.ApplyContext(context);
            resort |= before != row.WorkspaceService;
        }
        if (resort && Processes.SortDescriptions.Any(s => s.PropertyName is nameof(ProcessRowViewModel.WorkspaceService) or nameof(ProcessRowViewModel.Workspace) or nameof(ProcessRowViewModel.Service) or nameof(ProcessRowViewModel.Attribution)))
        { RowsUpdating?.Invoke(this, EventArgs.Empty); Processes.Refresh(); RowsUpdated?.Invoke(this, EventArgs.Empty); }
    }

    public static bool Matches(ProcessRowViewModel row, string? search)
    {
        string query = search?.Trim() ?? string.Empty;
        if (query.Length == 0) return true;
        bool prefixed = query.StartsWith("pid:", StringComparison.OrdinalIgnoreCase);
        if (prefixed) query = query[4..].Trim();
        if (int.TryParse(query, NumberStyles.None, CultureInfo.InvariantCulture, out int pid)) return row.ProcessId == pid;
        return !prefixed && row.Name?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
    }

    public void ResumeActions()
    { if (_actionsStopped) { _lifetime = new(); _actionsStopped = false; } }
    public async Task StopActionsAsync()
    {
        if (!_actionsStopped) { _actionsStopped = true; _lifetime.Cancel(); }
        if (OpenFolderCommand.ExecutionTask is { } task) await task.ConfigureAwait(false);
        _lifetime.Dispose();
    }
    private void RaiseCounts() { OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(CountText)); }
    private void RefreshCommands()
    {
        foreach (var command in new[] { CopyPidCommand, CopyNameCommand, CopyPathCommand, ShowPortsCommand }) command.NotifyCanExecuteChanged();
        OpenFolderCommand.NotifyCanExecuteChanged();
    }
    private void Copy(string text)
    {
        try { _actions.Copy(text); ActionStatus = "Copiato negli appunti."; }
        catch (Exception error) { ActionStatus = $"Copia non riuscita: {error.Message}"; }
    }
    private async Task OpenFolderAsync()
    {
        string? path = SelectedRow?.ExecutablePath;
        if (path is null) return;
        try
        {
            await _actions.OpenFolderAsync(path, _lifetime.Token);
            if (!_actionsStopped) ActionStatus = "Cartella richiesta in Esplora file.";
        }
        catch (OperationCanceledException) when (_actionsStopped) { }
        catch (Exception error) { if (!_actionsStopped) ActionStatus = $"Apertura non riuscita: {error.Message}"; }
    }
}
