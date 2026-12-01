namespace ProcBeacon.App.Services;

/// <summary>One worker and one wake signal per running session. No UI timer and no overlapping scans.</summary>
public sealed class PortMonitor(IPortScanService scanner, TimeSpan interval) : IPortMonitor
{
    private readonly object _gate = new();
    private readonly TimeSpan _interval = interval > TimeSpan.Zero ? interval
        : throw new ArgumentOutOfRangeException(nameof(interval));
    private Session? _session;
    private long _generation;
    private long _sequence;

    public event EventHandler<MonitorUpdate>? Updated;
    public long Generation { get { lock (_gate) return _generation; } }

    public void Start()
    {
        lock (_gate)
        {
            if (_session is not null) return;
            if (scanner is IRefreshableScanService refreshable) refreshable.RequestFullRefresh();
            _generation++;
            var session = new Session();
            _session = session;
            session.Worker = Task.Run(() => RunAsync(session));
        }
    }

    public void Refresh()
    {
        lock (_gate)
        {
            if (_session is not { Stopping: false } session) return;
            if (scanner is IRefreshableScanService refreshable) refreshable.RequestFullRefresh();
            _generation++;
            session.Paused = false;
            session.ActiveScan?.Cancel();
            Wake(session);
        }
    }

    public void Pause()
    {
        long generation;
        lock (_gate)
        {
            if (_session is not { Stopping: false } session) return;
            generation = ++_generation;
            session.Paused = true;
            session.ActiveScan?.Cancel();
            Wake(session);
        }
        Publish(generation, MonitorState.Paused);
    }

    public async Task StopAsync()
    {
        Session? session;
        long generation;
        lock (_gate)
        {
            session = _session;
            if (session is null) return;
            if (!session.Stopping)
            {
                session.Stopping = true;
                ++_generation;
                session.Lifetime.Cancel();
                session.ActiveScan?.Cancel();
                Wake(session);
            }
            generation = _generation;
        }
        await session.Worker.ConfigureAwait(false);
        lock (_gate)
        {
            if (!ReferenceEquals(_session, session)) return;
            _session = null;
            session.Signal.Dispose();
            session.Lifetime.Dispose();
        }
        Publish(generation, MonitorState.Stopped);
    }

    private async Task RunAsync(Session session)
    {
        bool first = true;
        try
        {
            while (true)
            {
                bool automatic = false;
                if (!first)
                {
                    TimeSpan delay;
                    lock (_gate) delay = session.Paused ? Timeout.InfiniteTimeSpan : _interval;
                    automatic = !await session.Signal.WaitAsync(delay, session.Lifetime.Token).ConfigureAwait(false);
                }
                first = false;
                CancellationTokenSource scan;
                long generation;
                lock (_gate)
                {
                    if (session.Stopping) return;
                    bool pending = session.Signal.CurrentCount > 0;
                    while (session.Signal.Wait(0)) { }
                    if (session.Paused) continue;
                    if (automatic && !pending) ++_generation;
                    generation = _generation;
                    scan = CancellationTokenSource.CreateLinkedTokenSource(session.Lifetime.Token);
                    session.ActiveScan = scan;
                }
                using (scan)
                {
                    Publish(generation, MonitorState.Scanning);
                    try
                    {
                        var snapshot = await scanner.CollectAsync(scan.Token).ConfigureAwait(false);
                        scan.Token.ThrowIfCancellationRequested();
                        Publish(generation, snapshot.IsComplete ? MonitorState.Complete : MonitorState.Partial, snapshot);
                    }
                    catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
                    catch (Exception exception)
                    {
                        Publish(generation, MonitorState.Error, error: exception.Message);
                    }
                    finally
                    {
                        lock (_gate)
                            if (ReferenceEquals(session.ActiveScan, scan)) session.ActiveScan = null;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (session.Lifetime.IsCancellationRequested) { }
    }

    private void Publish(long generation, MonitorState state, Models.PortSnapshot? snapshot = null, string? error = null)
    {
        MonitorUpdate update;
        lock (_gate)
        {
            if (generation != _generation) return;
            update = new(generation, ++_sequence, state, snapshot, error);
        }
        Updated?.Invoke(this, update);
    }

    private static void Wake(Session session)
    {
        if (session.Signal.CurrentCount == 0) session.Signal.Release();
    }

    private sealed class Session
    {
        internal CancellationTokenSource Lifetime { get; } = new();
        internal SemaphoreSlim Signal { get; } = new(0, 1);
        internal CancellationTokenSource? ActiveScan { get; set; }
        internal Task Worker { get; set; } = Task.CompletedTask;
        internal bool Paused { get; set; }
        internal bool Stopping { get; set; }
    }
}
