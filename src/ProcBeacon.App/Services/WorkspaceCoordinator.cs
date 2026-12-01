using ProcBeacon.App.Models;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.App.Services;

public sealed record WorkspaceObservedProcess(ProcessReading Reading, PortAssociation Endpoints, WorkspaceAssociation Association);
public sealed record WorkspaceProjection(long Revision, long BaseGeneration, long BaseSequence,
    WorkspaceConfiguration Configuration, IReadOnlyList<WorkspaceRoot> Roots, IReadOnlyList<WorkspaceObservedProcess> Processes,
    DateTimeOffset? CapturedAt, bool Partial, bool Previous, bool Limited, bool Busy);

/// <summary>Snapshot-triggered enrichment. No timer, monitor subscription or process enumeration.</summary>
public sealed class WorkspaceCoordinator(IWorkspaceContextReader reader, IWorkspacePathResolver resolver,
    IWorkspaceIdentityVerifier verifier, TimeProvider? clock = null)
{
    public const int CacheLimit = 256, BatchLimit = 8;
    private readonly object _gate = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Dictionary<ProcessIdentity, WorkspaceProcessContext> _cache = [];
    private readonly Dictionary<ProcessIdentity, ManualWorkspaceAssociation> _manual = [];
    private readonly Dictionary<(int Pid, long Microsecond), (ProcessIdentity Identity, bool Collision)> _history = [];
    private readonly Queue<(int Pid, long Microsecond)> _historyOrder = [];
    private CancellationTokenSource _request = new();
    private Task _worker = Task.CompletedTask;
    private bool _pending, _running, _stopped, _paused;
    private long _epoch, _revision;
    private MonitorUpdate? _base;
    private WorkspaceConfiguration _config = WorkspaceConfiguration.Empty;
    private IReadOnlyList<WorkspaceRoot> _roots = [];
    private DateTimeOffset _rootsAt = DateTimeOffset.MinValue;
    public event EventHandler<WorkspaceProjection>? Changed;
    public long Revision { get { lock (_gate) return _revision; } }
    public int CachedContexts { get { lock (_gate) return _cache.Count; } }
    public int ManualBindings { get { lock (_gate) return _manual.Count; } }

    public void Configure(WorkspaceConfiguration configuration)
    {
        if (WorkspaceRules.Validate(configuration) is { } error) throw new ArgumentException(error, nameof(configuration));
        lock (_gate)
        {
            _config = configuration; InvalidateLocked(); _cache.Clear(); _manual.Clear(); _roots = []; _rootsAt = DateTimeOffset.MinValue;
            PublishLocked(); ScheduleLocked();
        }
    }
    public void Observe(MonitorUpdate update)
    {
        lock (_gate)
        {
            if (_stopped) return;
            if (_base is { } previous && (update.Generation < previous.Generation || update.Sequence <= previous.Sequence)) return;
            bool wasPaused = _paused;
            _paused = update.State is MonitorState.Paused or MonitorState.Stopped or MonitorState.Error;
            if (_paused) InvalidateLocked();
            if (update.Snapshot is { Processes: { } inventory } && inventory.Error is null)
            {
                var live = inventory.Entries.Where(p => p.Process.Identity.HasValue).Select(p => p.Process.Identity!.Value).ToHashSet();
                foreach (var identity in _cache.Keys.Where(k => !live.Contains(k)).ToArray()) _cache.Remove(identity);
                foreach (var identity in _manual.Keys.Where(k => !live.Contains(k)).ToArray()) _manual.Remove(identity);
                foreach (var process in inventory.Entries.Where(p => IsCandidate(p.Process)).OrderBy(p => p.Process.ProcessId).Take(CacheLimit)) TrackLocked(process.Process.Identity);
            }
            // Scanning is a status update; retain the previous base snapshot until its replacement.
            bool changed = update.Snapshot is not null && !ReferenceEquals(update.Snapshot.Processes, _base?.Snapshot?.Processes);
            _base = update.Snapshot is null ? update with { Snapshot = _base?.Snapshot } : update;
            if (changed || wasPaused != _paused || _paused) PublishLocked();
            ScheduleLocked();
        }
    }
    private void TrackLocked(ProcessIdentity? identity)
    {
        if (identity is not { } value) return;
        var key = (value.ProcessId, value.CreatedAt.UtcTicks / 10);
        if (_history.TryGetValue(key, out var old)) _history[key] = (old.Identity, old.Collision || old.Identity != value);
        else
        {
            _history.Add(key, (value, false)); _historyOrder.Enqueue(key);
            if (_historyOrder.Count > 512) _history.Remove(_historyOrder.Dequeue());
        }
    }
    private bool CollisionLocked(ProcessIdentity identity) => _history.TryGetValue((identity.ProcessId, identity.CreatedAt.UtcTicks / 10), out var row) && row.Collision;
    private static bool IsCandidate(ProcessSnapshot process) => process.Identity.HasValue &&
        (string.Equals(process.Name, "node", StringComparison.OrdinalIgnoreCase) || string.Equals(process.Name, "node.exe", StringComparison.OrdinalIgnoreCase));
    private void InvalidateLocked() { ++_epoch; _request.Cancel(); _request.Dispose(); _request = new(); _pending = false; }
    private void ScheduleLocked()
    {
        if (_stopped || _paused || _base?.Snapshot?.Processes is null || _config.Workspaces.Count == 0) return;
        bool rootsDue = _clock.GetUtcNow() - _rootsAt >= TimeSpan.FromSeconds(30);
        bool contextDue = _config.ContextEnabled && _base.Snapshot.Processes.Entries.Select(p => p.Process)
            .Where(IsCandidate).OrderBy(p => p.ProcessId).Take(CacheLimit)
            .Any(p => !_manual.ContainsKey(p.Identity!.Value) && !CollisionLocked(p.Identity.Value) &&
                (!_cache.TryGetValue(p.Identity.Value, out var cached) || _clock.GetUtcNow() - cached.CapturedAt >= TimeSpan.FromSeconds(30)));
        if (!rootsDue && !contextDue) return;
        _pending = true;
        if (_running) return;
        _running = true; _worker = Task.Run(PumpAsync);
    }
    private async Task PumpAsync()
    {
        while (true)
        {
            WorkspaceConfiguration config; MonitorUpdate basis; long epoch; CancellationToken token;
            lock (_gate)
            {
                if (!_pending || _stopped || _paused) { _running = false; if (!_stopped) PublishLocked(); return; }
                _pending = false; config = _config; basis = _base!; epoch = _epoch; token = _request.Token;
            }
            try
            {
                IReadOnlyList<WorkspaceRoot> roots; DateTimeOffset rootsAt;
                lock (_gate) { roots = _roots; rootsAt = _rootsAt; }
                bool resolved = _clock.GetUtcNow() - rootsAt >= TimeSpan.FromSeconds(30);
                if (resolved)
                    roots = resolver.Resolve(config, token);
                ProcessSnapshot[] candidates;
                lock (_gate)
                {
                    if (epoch != _epoch || _stopped || _paused) continue;
                    _roots = roots; if (resolved) _rootsAt = _clock.GetUtcNow();
                    candidates = config.ContextEnabled ? basis.Snapshot!.Processes!.Entries.Select(p => p.Process)
                        .Where(IsCandidate).OrderBy(p => p.ProcessId).Take(CacheLimit)
                        .Where(p => !_manual.ContainsKey(p.Identity!.Value) && !CollisionLocked(p.Identity.Value))
                        .Where(p => !_cache.TryGetValue(p.Identity!.Value, out var cached) || _clock.GetUtcNow() - cached.CapturedAt >= TimeSpan.FromSeconds(30))
                        .OrderBy(p => _cache.TryGetValue(p.Identity!.Value, out var cached) ? cached.CapturedAt : DateTimeOffset.MinValue)
                        .Take(BatchLimit).ToArray() : [];
                    PublishLocked();
                }
                foreach (var process in candidates)
                {
                    token.ThrowIfCancellationRequested();
                    WorkspaceProcessContext context;
                    try { context = await reader.ReadAsync(process, roots, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { throw; }
                    catch { context = WorkspaceProcessContext.Missing(process.Identity!.Value, WorkspaceContextStatus.Unavailable, "ContextUnavailable"); }
                    token.ThrowIfCancellationRequested();
                    lock (_gate)
                    {
                        // Current generation, configuration and exact incarnation are all required.
                        if (epoch != _epoch || _paused || _stopped || _base?.Generation != basis.Generation || context.Identity != process.Identity) continue;
                        if (_base.Snapshot?.Processes?.Entries.Any(p => p.Process.Identity == context.Identity) != true) continue;
                        if (_manual.ContainsKey(context.Identity)) continue;
                        if (_cache.Count >= CacheLimit && !_cache.ContainsKey(context.Identity))
                            _cache.Remove(_cache.OrderBy(p => p.Value.CapturedAt).First().Key);
                        _cache[context.Identity] = context with { CapturedAt = _clock.GetUtcNow() };
                    }
                }
                lock (_gate) { if (epoch == _epoch && !_stopped) PublishLocked(); }
            }
            catch (OperationCanceledException) { }
            catch
            {
                // Reader/provider/path errors never propagate raw exception text into UI or logs.
                lock (_gate) { if (epoch == _epoch && !_stopped) PublishLocked(); }
            }
        }
    }
    public async Task<bool> AssociateAsync(ProcessIdentity identity, Guid workspaceId, Guid? serviceId, CancellationToken token)
    {
        long epoch;
        lock (_gate)
        {
            if (_stopped || _paused || _base?.Snapshot?.Processes?.Entries.Any(p => p.Process.Identity == identity) != true) return false;
            epoch = _epoch;
        }
        if (!await verifier.VerifyAsync(identity, token).ConfigureAwait(false)) return false;
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var workspace = _config.Workspaces.SingleOrDefault(w => w.Id == workspaceId);
            if (epoch != _epoch || _stopped || _paused || workspace is null || serviceId.HasValue && !workspace.Services.Any(s => s.Id == serviceId) ||
                _base?.Snapshot?.Processes?.Entries.Any(p => p.Process.Identity == identity) != true) return false;
            if (_manual.Count >= CacheLimit && !_manual.ContainsKey(identity)) return false;
            _manual[identity] = new(identity, workspaceId, serviceId); PublishLocked(); return true;
        }
    }
    public void RemoveAssociation(ProcessIdentity identity) { lock (_gate) { _manual.Remove(identity); PublishLocked(); ScheduleLocked(); } }
    private void PublishLocked()
    {
        var snapshot = _base?.Snapshot;
        var inventory = snapshot?.Processes;
        var rows = new List<WorkspaceObservedProcess>();
        var now = _clock.GetUtcNow();
        foreach (var reading in inventory?.Entries ?? [])
        {
            var process = reading.Process;
            WorkspaceAssociation association;
            if (process.Identity is { } identity)
            {
                WorkspaceProcessContext context = CollisionLocked(identity)
                    ? WorkspaceProcessContext.Missing(identity, WorkspaceContextStatus.Collision, "MicrosecondCollision")
                    : _cache.TryGetValue(identity, out var cached) && now - cached.CapturedAt < TimeSpan.FromSeconds(30) ? cached
                    : WorkspaceProcessContext.Missing(identity, _config.ContextEnabled ? WorkspaceContextStatus.Pending : WorkspaceContextStatus.Disabled,
                        !IsCandidate(process) ? "UnsupportedRuntime" : !_config.ContextEnabled ? "ContextDisabled" : _config.Workspaces.Count == 0 ? "NoRegisteredWorkspace" : "PendingOrExpired");
                association = WorkspaceRules.Attribute(context, _config, _manual.GetValueOrDefault(identity));
            }
            else association = new(WorkspaceAssociationKind.Unknown, null, null, "NativeIdentityMissing", [], []);
            rows.Add(new(reading, snapshot is null ? new([], false, false, "Endpoint non disponibili") :
                ProcessCorrelation.Associate(process, snapshot, snapshot.Entries.Where(e => e.Endpoint.OwnerProcessId == process.ProcessId)), association));
        }
        Changed?.Invoke(this, new(++_revision, _base?.Generation ?? 0, _base?.Sequence ?? 0, _config, _roots, rows.AsReadOnly(),
            inventory?.CapturedAt, inventory?.IsComplete != true || snapshot?.EndpointsComplete != true,
            _paused || inventory?.Error is not null, inventory?.Entries.Count(p => IsCandidate(p.Process)) > CacheLimit || rows.Any(r => r.Association.Reason == "PendingOrExpired"), _running));
    }
    public async Task StopAsync()
    {
        Task worker;
        lock (_gate) { _stopped = true; InvalidateLocked(); _cache.Clear(); _manual.Clear(); _history.Clear(); _historyOrder.Clear(); worker = _worker; }
        await worker.ConfigureAwait(false);
    }
    public void Resume() { lock (_gate) { _stopped = false; _paused = false; } }
}

public sealed class DisabledWorkspaceProvider : IWorkspaceContextReader, IWorkspacePathResolver, IWorkspaceIdentityVerifier
{
    public Task<WorkspaceProcessContext> ReadAsync(ProcessSnapshot process, IReadOnlyList<WorkspaceRoot> roots, CancellationToken token) =>
        Task.FromResult(WorkspaceProcessContext.Missing(process.Identity!.Value, WorkspaceContextStatus.Disabled, "ContextDisabled"));
    public IReadOnlyList<WorkspaceRoot> Resolve(WorkspaceConfiguration configuration, CancellationToken token) =>
        configuration.Workspaces.Select(w => new WorkspaceRoot(w, null, [], "DirectoryUnavailableOrUnsupported")).ToArray();
    public Task<bool> VerifyAsync(ProcessIdentity identity, CancellationToken token) => Task.FromResult(false);
}
