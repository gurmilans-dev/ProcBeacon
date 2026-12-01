using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Diagnostics;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.App.ViewModels;

public sealed record ConflictEndpointRow(PortEntry Entry, WorkspaceProcessRow? Context, EndpointObservation? Observation, DateTimeOffset SnapshotAt, bool Previous, bool Partial)
{
    public PortRowViewModel Port { get; } = new(Entry);
    public string Workspace => Context?.Workspace ?? "Sconosciuto";
    public string Service => Context?.Service ?? "Non identificato";
    public string Attribution => Context?.Kind ?? "Sconosciuta";
    public string Evidence => Context is null ? "Contesto P0 non disponibile o non confrontabile con questo snapshot." : Context.Reason + Environment.NewLine + Context.Evidence;
    public string Identity => Entry.Process?.Identity is { } id ? $"PID {id.ProcessId} · creazione {id.CreatedAt.ToLocalTime():O}" : "Creazione non disponibile; PID solo consultivo.";
    public string Quality => $"Snapshot {SnapshotAt.ToLocalTime():HH:mm:ss.fff}" + (Previous ? " · dati precedenti" : "") + (Partial ? " · rete parziale" : "");
    public string ObservedSince => Observation is null ? "n/d" : $"{Observation.First.ToLocalTime():HH:mm:ss.fff}" + (Observation.Continuous ? "" : " · continuità non verificata");
    public string Details => $"Snapshot {SnapshotAt.ToLocalTime():O}" + (Previous ? " · dati precedenti" : "") + (Partial ? " · rete parziale" : "") +
        $"\n{Port.Protocol} · {Port.Family} · locale {Port.LocalEndpointText} · remoto {Port.RemoteEndpointText}\n{Port.StateDescription}\n{Identity}\nPrima osservazione: {ObservedSince}\nPercorso: {Entry.Process?.ExecutablePath ?? "n/d"}\n{Workspace} · {Service} · {Attribution}\n{Evidence}";
}

public sealed class PortDiagnosticsViewModel : ObservableObject
{
    private readonly ILocalEndpointProbe _probe;
    private readonly IProcessActions _actions;
    private readonly DiagnosticTimeline _timeline = new();
    private PortSnapshot? _snapshot;
    private WorkspaceProjection? _projection;
    private MonitorState _state;
    private long _sequence, _generation, _workspaceRevision;
    private bool _stopped, _running, _detailsExpanded, _timelineExpanded, _networkFailed, _rebuilding, _compact;
    private string _query = "3000", _address = "", _status = "", _probeAddress = "127.0.0.1", _probePort = "3000";
    private ProtocolFilter _protocol;
    private LocalProbeKind _kind;
    private string _result = "Nessuna verifica eseguita. HTTP/HTTPS invia HEAD / senza autenticazione; il body non viene letto.";
    private ConflictEndpointRow? _selected;
    private DiagnosticEvent? _selectedEvent;
    private CancellationTokenSource? _attempt;
    private long _probeVersion;
    public PortDiagnosticsViewModel(IPortMonitor monitor, IProcessActions actions, ILocalEndpointProbe probe,
        Action<int, ProcessIdentity?> openProcess, Action<int> openPort, Action<ProcessIdentity> openWorkspace)
    {
        _probe = probe; _actions = actions;
        RefreshCommand = new RelayCommand(monitor.Refresh);
        OpenProcessCommand = new RelayCommand(() => openProcess(Selected!.Entry.Endpoint.OwnerProcessId!.Value, Selected.Entry.Process?.Identity), () => Selected?.Entry.Endpoint.OwnerProcessId is not null);
        OpenPortsCommand = new RelayCommand(() => openPort(Selected!.Entry.Endpoint.LocalPort), () => Selected is not null);
        OpenWorkspaceCommand = new RelayCommand(() => openWorkspace(Selected!.Entry.Process!.Identity!.Value), () => Selected?.Context?.Association.WorkspaceId is not null && Selected.Entry.Process?.Identity is not null);
        CopyCommand = new RelayCommand(() => { try { _actions.Copy(Selected!.Details); Status = "Informazioni osservate copiate; nessuna command line inclusa."; } catch { Status = "Appunti non disponibili."; } }, () => Selected is not null);
        CopyPidCommand = new RelayCommand(() => Copy(Selected!.Port.ProcessIdText), () => Selected?.Port.ProcessId is not null);
        CopyPortCommand = new RelayCommand(() => Copy(Selected!.Port.LocalPort.ToString(CultureInfo.InvariantCulture)), () => Selected is not null);
        CopyAddressCommand = new RelayCommand(() => Copy(Selected!.Port.LocalAddress), () => Selected is not null);
        CopyPathCommand = new RelayCommand(() => Copy(Selected!.Entry.Process!.ExecutablePath!), () => Selected?.Entry.Process?.ExecutablePath is not null);
        UseSelectedProbeCommand = new RelayCommand(() =>
        {
            // Deliberately leave wildcard/other addresses to the explicit loopback choice.
            ProbePort = Selected!.Entry.Endpoint.LocalPort.ToString(CultureInfo.InvariantCulture);
            ProbeKind = LocalProbeKind.Tcp;
            if (Selected.Entry.Endpoint.LocalAddress.Equals(IPAddress.Loopback) || Selected.Entry.Endpoint.LocalAddress.Equals(IPAddress.IPv6Loopback))
                ProbeAddress = Selected.Entry.Endpoint.LocalAddress.ToString();
            Status = "Destinazione preparata. Scegli esplicitamente loopback e tipo prima di Verifica; nessuna prova dell'identità del rispondente.";
        }, () => Selected?.Entry.Endpoint.Protocol == TransportProtocol.Tcp && !_running);
        ProbeCommand = new AsyncRelayCommand(RunProbeAsync, () => !_stopped && !_running && Request?.IsValid == true);
        CancelProbeCommand = new RelayCommand(() => _attempt?.Cancel(), () => _running);
    }
    public ObservableCollection<ConflictEndpointRow> Endpoints { get; } = [];
    public ObservableCollection<DiagnosticEvent> Timeline { get; } = [];
    public IReadOnlyList<string> ProbeAddresses { get; } = ["127.0.0.1", "::1"];
    public IReadOnlyList<ProtocolFilter> Protocols { get; } = Enum.GetValues<ProtocolFilter>();
    public IReadOnlyList<LocalProbeKind> ProbeKinds { get; } = Enum.GetValues<LocalProbeKind>();
    public IRelayCommand RefreshCommand { get; }
    public IRelayCommand OpenProcessCommand { get; }
    public IRelayCommand OpenPortsCommand { get; }
    public IRelayCommand OpenWorkspaceCommand { get; }
    public IRelayCommand CopyCommand { get; }
    public IRelayCommand CopyPidCommand { get; }
    public IRelayCommand CopyPortCommand { get; }
    public IRelayCommand CopyAddressCommand { get; }
    public IRelayCommand CopyPathCommand { get; }
    public IRelayCommand UseSelectedProbeCommand { get; }
    public IAsyncRelayCommand ProbeCommand { get; }
    public IRelayCommand CancelProbeCommand { get; }
    public string Query { get => _query; set { if (SetProperty(ref _query, value)) Rebuild(); } }
    public ProtocolFilter Protocol { get => _protocol; set { if (SetProperty(ref _protocol, value)) Rebuild(); } }
    public string AddressFilter { get => _address; set { if (SetProperty(ref _address, value)) Rebuild(); } }
    public int? PortNumber => int.TryParse(Query.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is >= 1 and <= 65535 ? port : null;
    public ConflictEndpointRow? Selected { get => _selected; set { if (_rebuilding) return; if (SetProperty(ref _selected, value)) { if (value is not null) DetailsExpanded = true; RaiseCommands(); } } }
    public DiagnosticEvent? SelectedEvent { get => _selectedEvent; set => SetProperty(ref _selectedEvent, value); }
    // Presentation-only entry point: prepare lookup from an endpoint, never a probe.
    public void InspectEndpoint(PortRowViewModel row)
    {
        Protocol = ProtocolFilter.All; AddressFilter = "";
        Query = row.LocalPort.ToString(CultureInfo.InvariantCulture);
        var key = new DiagnosticEndpointKey(row.Endpoint.Protocol, row.LocalAddress, row.LocalPort,
            row.Endpoint.RemoteAddress?.ToString(), row.RemotePort, row.ProcessId, row.ObservedProcess?.Identity);
        Selected = Endpoints.FirstOrDefault(e => DiagnosticEndpointKey.From(e.Entry) == key);
    }
    private void Copy(string value)
    { try { _actions.Copy(value); Status = "Copiato negli appunti."; } catch { Status = "Appunti non disponibili."; } }
    public bool Compact { get => _compact; set { if (SetProperty(ref _compact, value)) { OnPropertyChanged(nameof(InspectorHeight)); OnPropertyChanged(nameof(TimelineHeight)); } } }
    public double InspectorHeight => Compact ? 120 : 210;
    public double TimelineHeight => Compact ? 90 : 135;
    public bool DetailsExpanded { get => _detailsExpanded; set { if (SetProperty(ref _detailsExpanded, value) && value && Compact) TimelineExpanded = false; } }
    public bool TimelineExpanded { get => _timelineExpanded; set { if (SetProperty(ref _timelineExpanded, value) && value && Compact) DetailsExpanded = false; } }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string Summary => PortNumber is null ? "Inserisci una porta da 1 a 65535."
        : !AddressValid ? "Indirizzo filtro non valido: usa un IP letterale, oppure lascia vuoto."
        : $"{Endpoints.Count} endpoint osservati sulla porta {PortNumber}. " + (_snapshot is null ? "In attesa dei dati. " : $"Snapshot {_snapshot.CompletedAt.ToLocalTime():HH:mm:ss.fff}. ") +
            (_networkFailed || _state is MonitorState.Paused or MonitorState.Error or MonitorState.Stopped ? "Dati precedenti; monitor sospeso o non disponibile. " : "") +
            (_snapshot?.EndpointsComplete != true ? "Rete parziale. " : "") +
            (!string.IsNullOrWhiteSpace(AddressFilter) ? "Filtro IP esatto; svuotalo per includere anche wildcard. " : "") + "L'assenza di righe non garantisce una porta libera.";
    public string TimelineNotice => "Ultimi 30 minuti · massimo 5.000 eventi e 2.048 endpoint. Campioni, non un registro OS; eventi brevi possono sfuggire. " + (_timeline.Limited ? "Copertura endpoint limitata." : "");
    public string ProbeAddress { get => _probeAddress; set { if (SetProperty(ref _probeAddress, value)) ProbeInputChanged(); } }
    public string ProbePort { get => _probePort; set { if (SetProperty(ref _probePort, value)) ProbeInputChanged(); } }
    public LocalProbeKind ProbeKind { get => _kind; set { if (SetProperty(ref _kind, value)) ProbeInputChanged(); } }
    public string ProbeResult { get => _result; private set => SetProperty(ref _result, value); }
    public bool CanEditProbe => !_running;
    private bool AddressValid => string.IsNullOrWhiteSpace(AddressFilter) || IPAddress.TryParse(AddressFilter.Trim(), out _);
    private LocalProbeRequest? Request => int.TryParse(ProbePort, NumberStyles.None, CultureInfo.InvariantCulture, out int port) ? new(ProbeAddress, port, ProbeKind, TimeSpan.FromSeconds(3)) : null;
    private void ProbeInputChanged()
    {
        ++_probeVersion; _attempt?.Cancel();
        ProbeResult = "Destinazione modificata: esegui una nuova verifica esplicita. HTTP/HTTPS usa HEAD /.";
        RaiseCommands();
    }
    public void Apply(MonitorUpdate update)
    {
        if (_stopped || update.Generation < _generation || update.Sequence <= _sequence) return;
        _generation = update.Generation; _sequence = update.Sequence; _state = update.State;
        _timeline.Observe(update);
        if (update.Snapshot is { } received) _networkFailed = received.NetworkError is not null;
        else if (update.State == MonitorState.Error) _networkFailed = true;
        if (update.Snapshot is { NetworkError: null } snapshot && (_snapshot is null || snapshot.CompletedAt >= _snapshot.CompletedAt)) _snapshot = snapshot;
        else if (update.Snapshot is { } rejected && _snapshot is not null && rejected.CompletedAt < _snapshot.CompletedAt) _networkFailed = true;
        if (update.State is MonitorState.Paused or MonitorState.Stopped) { ++_probeVersion; _attempt?.Cancel(); if (_running) ProbeResult = "Verifica annullata per pausa o arresto; esegui un nuovo tentativo esplicito."; }
        Rebuild();
    }
    public void ApplyProjection(WorkspaceProjection projection)
    {
        if (_stopped || projection.Revision <= _workspaceRevision || projection.BaseGeneration != _generation || projection.BaseSequence < _sequence) return;
        _workspaceRevision = projection.Revision; _projection = projection; _timeline.Workspaces(projection); Rebuild();
    }
    private void Rebuild()
    {
        var key = Selected is { } selected ? DiagnosticEndpointKey.From(selected.Entry) : (DiagnosticEndpointKey?)null;
        _rebuilding = true;
        Endpoints.Clear();
        if (PortNumber is { } port && AddressValid && _snapshot is { } snapshot)
        {
            IPAddress.TryParse(AddressFilter.Trim(), out var filter);
            var contexts = !_networkFailed && _state is not (MonitorState.Paused or MonitorState.Error or MonitorState.Stopped) && _projection is { Previous: false } projection && projection.BaseGeneration == _generation && projection.CapturedAt == snapshot.Processes?.CapturedAt
                ? projection.Processes.Where(p => p.Reading.Process.Identity.HasValue).ToDictionary(p => p.Reading.Process.Identity!.Value) : [];
            foreach (var entry in snapshot.Entries.Where(e => e.Endpoint.LocalPort == port &&
                (Protocol == ProtocolFilter.All || Protocol == ProtocolFilter.Tcp && e.Endpoint.Protocol == TransportProtocol.Tcp || Protocol == ProtocolFilter.Udp && e.Endpoint.Protocol == TransportProtocol.Udp) &&
                (filter is null || e.Endpoint.LocalAddress.Equals(filter))).Take(DiagnosticTimeline.EndpointLimit))
            {
                WorkspaceProcessRow? context = null;
                if (entry.Process?.Identity is { } identity && contexts.TryGetValue(identity, out var observed) &&
                    ProcessCorrelation.Associate(observed.Reading.Process, snapshot, [entry]).Available && entry.Endpoint.OwnerProcessId == identity.ProcessId)
                    context = new(observed, _projection!.Configuration);
                Endpoints.Add(new(entry, context, _timeline.Observation(entry), snapshot.CompletedAt,
                    _networkFailed || _state is MonitorState.Paused or MonitorState.Stopped or MonitorState.Error, !snapshot.EndpointsComplete));
            }
        }
        _rebuilding = false;
        SetProperty(ref _selected, key.HasValue ? Endpoints.FirstOrDefault(e => DiagnosticEndpointKey.From(e.Entry) == key) : null, nameof(Selected));
        // Only the inspected port plus global collection gaps; all state retained by the single reducer.
        var events = _timeline.Events.Where(e => e.Port == PortNumber || e.Kind == DiagnosticEventKind.CollectionGap).OrderByDescending(e => e.At).ThenByDescending(e => e.Id).ToArray();
        if (!Timeline.Select(e => e.Id).SequenceEqual(events.Select(e => e.Id))) { Timeline.Clear(); foreach (var item in events) Timeline.Add(item); }
        SelectedEvent = events.FirstOrDefault(e => e.Id == SelectedEvent?.Id);
        OnPropertyChanged(nameof(Summary)); OnPropertyChanged(nameof(TimelineNotice)); RaiseCommands();
    }
    private async Task RunProbeAsync()
    {
        if (Request is not { IsValid: true } request || _running || _stopped) return;
        long version = ++_probeVersion;
        _attempt = new(); _running = true; RaiseCommands();
        ProbeResult = $"Verifica {request.Kind} verso {request.Address}:{request.Port} in corso · timeout 3 s…";
        try
        {
            var result = await _probe.RunAsync(request, _attempt.Token);
            if (_stopped || version != _probeVersion) return;
            string outcome = result.Outcome switch
            {
                LocalProbeOutcome.Connected => "Connessione TCP riuscita", LocalProbeOutcome.HttpResponse => $"Risposta HTTP {result.StatusCode}",
                LocalProbeOutcome.RedirectNotFollowed => $"Risposta HTTP {result.StatusCode}; redirect non seguito", LocalProbeOutcome.Refused => "Connessione rifiutata",
                LocalProbeOutcome.Timeout => "Timeout", LocalProbeOutcome.Cancelled => "Verifica annullata", LocalProbeOutcome.TlsError => "Verifica TLS non riuscita; nessun bypass",
                LocalProbeOutcome.InvalidTarget => "Destinazione non consentita", LocalProbeOutcome.Busy => "Una verifica è già attiva", _ => "Errore di connessione o protocollo"
            };
            ProbeResult = $"{request.Kind} {request.Address}:{request.Port} · {result.StartedAt.ToLocalTime():HH:mm:ss.fff} · {outcome} · {result.Elapsed.TotalMilliseconds:F0} ms. " +
                "Esito del tentativo, non prova dell'identità del processo o della salute applicativa.";
        }
        catch (OperationCanceledException) { if (!_stopped && version == _probeVersion) ProbeResult = "Verifica annullata."; }
        catch { if (!_stopped && version == _probeVersion) ProbeResult = "Verifica non riuscita; nessun dettaglio sensibile registrato."; }
        finally { _running = false; _attempt.Dispose(); _attempt = null; RaiseCommands(); }
    }
    private void RaiseCommands()
    {
        foreach (var command in new[] { OpenProcessCommand, OpenPortsCommand, OpenWorkspaceCommand, CopyCommand, CopyPidCommand, CopyPortCommand, CopyAddressCommand, CopyPathCommand, UseSelectedProbeCommand, CancelProbeCommand }) command.NotifyCanExecuteChanged();
        ProbeCommand.NotifyCanExecuteChanged(); OnPropertyChanged(nameof(CanEditProbe));
    }
    public void Resume() => _stopped = false;
    public async Task StopAsync()
    {
        _stopped = true; _state = MonitorState.Stopped; _timeline.Interrupt(); ++_probeVersion; _attempt?.Cancel();
        if (ProbeCommand.ExecutionTask is { } task) await task.ConfigureAwait(false);
    }
}
