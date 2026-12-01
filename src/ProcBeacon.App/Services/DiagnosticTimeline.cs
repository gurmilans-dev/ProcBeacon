using ProcBeacon.App.Models;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.App.Services;

public enum DiagnosticConfidence { Observed, Uncertain, Gap }
public enum DiagnosticEventKind { EndpointObserved, EndpointNotObserved, TcpStateChanged, ProcessChanged, WorkspaceChanged, CollectionGap }
public sealed record DiagnosticEvent(long Id, DateTimeOffset At, long Generation, DiagnosticEventKind Kind,
    DiagnosticConfidence Confidence, int? Port, int? Pid, ProcessIdentity? Identity, string Detail)
{
    public string Time => At.ToLocalTime().ToString("HH:mm:ss.fff");
    public string Quality => Confidence switch { DiagnosticConfidence.Observed => "Osservato", DiagnosticConfidence.Uncertain => "Incerto", _ => "Intervallo non osservato" };
}
public readonly record struct DiagnosticEndpointKey(TransportProtocol Protocol, string LocalAddress, int Port, string? RemoteAddress, int? RemotePort, int? Pid, ProcessIdentity? Identity)
{
    public static DiagnosticEndpointKey From(PortEntry entry) => new(entry.Endpoint.Protocol, entry.Endpoint.LocalAddress.ToString(), entry.Endpoint.LocalPort,
        entry.Endpoint.RemoteAddress?.ToString(), entry.Endpoint.RemotePort, entry.Endpoint.OwnerProcessId, entry.Process?.Identity);
    public string Socket => $"{Protocol}|{LocalAddress}|{Port}|{RemoteAddress}|{RemotePort}";
}
public sealed record EndpointObservation(DateTimeOffset First, DateTimeOffset Last, bool Continuous);

/// <summary>UI-thread snapshot reducer. Absence is comparable only across consecutive complete network inventories.</summary>
public sealed class DiagnosticTimeline
{
    public const int EventLimit = 5000, EndpointLimit = 2048;
    private readonly Queue<DiagnosticEvent> _events = new();
    private readonly Dictionary<DiagnosticEndpointKey, (PortEntry Entry, EndpointObservation Times)> _current = [];
    private readonly Dictionary<ProcessIdentity, (WorkspaceAssociationKind Kind, Guid? Workspace, Guid? Service, string Label)> _associations = [];
    private DateTimeOffset _lastSnapshot = DateTimeOffset.MinValue;
    private long _sequence, _generation, _eventId, _workspaceRevision;
    private DateTimeOffset _retentionAt = DateTimeOffset.MinValue;
    private bool _gap = true, _gapReported;
    public IReadOnlyList<DiagnosticEvent> Events { get { Trim(DateTimeOffset.UtcNow); return _events.ToArray(); } }
    public int TrackedEndpoints => _current.Count;
    public bool Limited { get; private set; }
    public EndpointObservation? Observation(PortEntry entry) => _current.GetValueOrDefault(DiagnosticEndpointKey.From(entry)).Times;
    public void Interrupt() => Gap(DateTimeOffset.UtcNow, "Sessione interrotta: nessun confronto con la sessione successiva.");
    public void Observe(MonitorUpdate update)
    {
        if (update.Sequence <= _sequence || update.Generation < _generation) return;
        _sequence = update.Sequence; _generation = update.Generation;
        if (update.State is MonitorState.Paused or MonitorState.Stopped or MonitorState.Error)
        { Gap(DateTimeOffset.UtcNow, "Pausa, arresto o errore: nessun confronto durante l'intervallo."); return; }
        if (update.Snapshot is not { } snapshot || snapshot.CompletedAt == _lastSnapshot) return;
        if (snapshot.CompletedAt <= _lastSnapshot || snapshot.CompletedAt < snapshot.CapturedAt)
        { Gap(DateTimeOffset.UtcNow, "Timestamp non confrontabili: nuova base richiesta."); return; }
        _lastSnapshot = snapshot.CompletedAt;
        if (snapshot.NetworkError is not null) { Gap(snapshot.CompletedAt, "Raccolta rete fallita; assenze non interpretabili."); return; }
        bool complete = snapshot.EndpointsComplete && snapshot.Entries.Count <= EndpointLimit;
        Limited = snapshot.Entries.Count > EndpointLimit;
        if (!complete) Gap(snapshot.CompletedAt, "Raccolta rete incompleta o oltre il limite; assenze non interpretabili.");
        var next = snapshot.Entries.Take(EndpointLimit).GroupBy(DiagnosticEndpointKey.From).ToDictionary(g => g.Key, g => g.First());
        var priorOwners = _current.Keys.Select(k => (k.Socket, k.Pid)).ToHashSet();
        var nextOwners = next.Keys.Select(k => (k.Socket, k.Pid)).ToHashSet();
        bool comparable = !_gap && complete;
        foreach (var pair in next)
        {
            bool known = _current.TryGetValue(pair.Key, out var old);
            if (!known)
                Add(snapshot.CompletedAt, DiagnosticEventKind.EndpointObserved, comparable && !priorOwners.Contains((pair.Key.Socket, pair.Key.Pid)) ? DiagnosticConfidence.Observed : DiagnosticConfidence.Uncertain,
                    pair.Key, comparable && !priorOwners.Contains((pair.Key.Socket, pair.Key.Pid)) ? "Endpoint comparso fra due letture complete." : "Endpoint osservato; identità o continuità non confrontabile.");
            else if (comparable && old.Entry.Endpoint.State != pair.Value.Endpoint.State)
                Add(snapshot.CompletedAt, DiagnosticEventKind.TcpStateChanged, DiagnosticConfidence.Observed, pair.Key,
                    $"Stato nativo TCP: {State(old.Entry.Endpoint)} → {State(pair.Value.Endpoint)}. Nessuno stato dedotto.");
        }
        if (comparable)
        {
            foreach (var old in _current.Where(p => !next.ContainsKey(p.Key) && !nextOwners.Contains((p.Key.Socket, p.Key.Pid))))
                Add(snapshot.CompletedAt, DiagnosticEventKind.EndpointNotObserved, DiagnosticConfidence.Observed, old.Key,
                    "Endpoint non più osservato nella lettura completa; non prova di uscita o crash.");
            var priorSockets = _current.GroupBy(p => p.Key.Socket).ToDictionary(g => g.Key, g => g.Select(p => p.Key).ToArray());
            foreach (var group in next.Keys.GroupBy(k => k.Socket))
                if (priorSockets.TryGetValue(group.Key, out var before) && before.Length == 1 && group.Count() == 1 && before[0] != group.First())
                {
                    var after = group.First();
                    bool exact = before[0].Identity.HasValue && after.Identity.HasValue;
                    Add(snapshot.CompletedAt, DiagnosticEventKind.ProcessChanged, exact ? DiagnosticConfidence.Observed : DiagnosticConfidence.Uncertain, after,
                        $"Associazione osservata cambiata: PID {before[0].Pid} → {after.Pid}; " +
                        (exact ? $"creazioni {before[0].Identity!.Value.CreatedAt:O} → {after.Identity!.Value.CreatedAt:O}. Causa non determinata." : "identità mancante; cambio non confermabile."));
                }
        }
        var retained = next.ToDictionary(p => p.Key, p => (p.Value,
            _current.TryGetValue(p.Key, out var prior) ? prior.Times with { Last = snapshot.CompletedAt, Continuous = prior.Times.Continuous && comparable }
                : new EndpointObservation(snapshot.CompletedAt, snapshot.CompletedAt, complete)));
        _current.Clear(); foreach (var pair in retained) _current[pair.Key] = pair.Value;
        _gap = !complete; if (complete) _gapReported = false;
        Trim(snapshot.CompletedAt);
    }
    public void Workspaces(WorkspaceProjection projection)
    {
        if (projection.Revision <= _workspaceRevision || projection.BaseGeneration != _generation || projection.BaseSequence < _sequence || projection.Previous) return;
        _workspaceRevision = projection.Revision;
        var active = _current.Keys.Where(k => k.Identity.HasValue).Select(k => k.Identity!.Value).ToHashSet();
        foreach (var key in _associations.Keys.Where(k => !active.Contains(k)).ToArray()) _associations.Remove(key);
        foreach (var row in projection.Processes.Where(p => p.Reading.Process.Identity is { } id && active.Contains(id)).Take(EndpointLimit))
        {
            var identity = row.Reading.Process.Identity!.Value;
            var workspace = projection.Configuration.Workspaces.FirstOrDefault(w => w.Id == row.Association.WorkspaceId);
            string label = (workspace?.Name ?? "Sconosciuto") + " / " + (workspace?.Services.FirstOrDefault(s => s.Id == row.Association.ServiceId)?.Name ?? "servizio non identificato");
            var value = (row.Association.Kind, row.Association.WorkspaceId, row.Association.ServiceId, label);
            if (!_associations.TryGetValue(identity, out var previous) || previous != value)
            {
                // Unknown is a useful change only when it replaces an earlier attribution.
                if (_associations.ContainsKey(identity) || row.Association.Kind != WorkspaceAssociationKind.Unknown)
                    foreach (var port in _current.Keys.Where(k => k.Identity == identity).Select(k => k.Port).Distinct())
                        Add(DateTimeOffset.UtcNow, DiagnosticEventKind.WorkspaceChanged, DiagnosticConfidence.Uncertain,
                            _current.Keys.First(k => k.Identity == identity && k.Port == port),
                            $"Attribuzione P0: {(previous.Label is null ? "nessuna precedente" : previous.Label)} → {label} ({row.Association.Kind}). Evidenza informativa, non proprietà.");
                _associations[identity] = value;
            }
        }
        Trim(DateTimeOffset.UtcNow);
    }
    private void Gap(DateTimeOffset at, string detail)
    {
        _gap = true;
        if (!_gapReported) { Add(at, DiagnosticEventKind.CollectionGap, DiagnosticConfidence.Gap, null, detail); _gapReported = true; }
        foreach (var key in _current.Keys.ToArray()) _current[key] = (_current[key].Entry, _current[key].Times with { Continuous = false });
        Trim(at);
    }
    private static string State(NetworkEndpoint endpoint) => endpoint.Protocol == TransportProtocol.Udp ? "—" : endpoint.State is { } state ? $"{state} ({(int)state})" : "n/d";
    private void Add(DateTimeOffset at, DiagnosticEventKind kind, DiagnosticConfidence quality, DiagnosticEndpointKey? key, string detail)
    {
        if (key is { } endpoint) detail = $"{endpoint.Protocol} {endpoint.LocalAddress}:{endpoint.Port} · " + detail;
        _events.Enqueue(new(++_eventId, at, _generation, kind, quality, key?.Port, key?.Pid, key?.Identity, detail));
        while (_events.Count > EventLimit) _events.Dequeue();
    }
    private void Trim(DateTimeOffset at)
    {
        if (at > _retentionAt) _retentionAt = at;
        while (_events.Count > EventLimit) _events.Dequeue();
        if (_events.Any(e => _retentionAt - e.At > TimeSpan.FromMinutes(30)))
        {
            var retained = _events.Where(e => _retentionAt - e.At <= TimeSpan.FromMinutes(30)).ToArray();
            _events.Clear(); foreach (var item in retained) _events.Enqueue(item);
        }
    }
}
