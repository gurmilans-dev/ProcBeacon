using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading.Channels;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.Tests;

internal static class Samples
{
    internal static PortEntry Entry(int port = 8080, int? pid = 42, string? name = "dotnet",
        TransportProtocol protocol = TransportProtocol.Tcp, bool ipv6 = false, TcpState? state = TcpState.Established) =>
        new(new(protocol, ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback, port,
            protocol == TransportProtocol.Tcp ? IPAddress.Loopback : null,
            protocol == TransportProtocol.Tcp ? 443 : null,
            protocol == TransportProtocol.Tcp ? state : null, pid),
            pid.HasValue ? new(pid.Value, name, null, 1234, DateTimeOffset.UnixEpoch) : null);

    internal static PortSnapshot Snapshot(int port = 8080, params CollectionIssue[] issues) =>
        new([Entry(port)], issues, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
}

internal static class Sta
{
    internal static Task Run(Action action, TimeSpan? timeout = null)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception error) { completion.SetException(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return completion.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(10));
    }
}

internal sealed class TestDispatcher : IUiDispatcher
{
    internal bool Queue { get; set; }
    private readonly List<Action> _actions = [];
    public void Post(Action action) { if (Queue) _actions.Add(action); else action(); }
    internal void Drain(bool reverse = false)
    {
        var actions = _actions.ToArray();
        _actions.Clear();
        foreach (var action in reverse ? actions.Reverse() : actions) action();
    }
}

internal sealed class TestMonitor : IPortMonitor
{
    public event EventHandler<MonitorUpdate>? Updated;
    public long Generation { get; set; } = 1;
    internal int Starts { get; private set; }
    internal int Refreshes { get; private set; }
    internal int Pauses { get; private set; }
    public void Start() => Starts++;
    public void Refresh() => Refreshes++;
    public void Pause() => Pauses++;
    public Task StopAsync() => Task.CompletedTask;
    internal void Emit(long sequence, PortSnapshot? snapshot = null, MonitorState state = MonitorState.Complete, string? error = null) =>
        Updated?.Invoke(this, new(Generation, sequence, state, snapshot, error));
}

internal sealed class ControlledScanner(bool honorCancellation = true) : IPortScanService
{
    private readonly Channel<ScanCall> _calls = Channel.CreateUnbounded<ScanCall>();
    private int _active;
    private int _count;
    private int _maxActive;
    internal int Count => Volatile.Read(ref _count);
    internal int MaxActive => Volatile.Read(ref _maxActive);

    public async Task<PortSnapshot> CollectAsync(CancellationToken token)
    {
        int active = Interlocked.Increment(ref _active);
        Interlocked.Exchange(ref _maxActive, Math.Max(active, MaxActive));
        Interlocked.Increment(ref _count);
        var call = new ScanCall();
        using var registration = token.Register(() =>
        {
            call.Cancelled.TrySetResult();
            if (honorCancellation) call.Result.TrySetCanceled(token);
        });
        _calls.Writer.TryWrite(call);
        try { return await call.Result.Task.ConfigureAwait(false); }
        finally { Interlocked.Decrement(ref _active); }
    }

    internal Task<ScanCall> NextAsync() => _calls.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

    internal sealed class ScanCall
    {
        internal TaskCompletionSource<PortSnapshot> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

internal sealed class Updates
{
    private readonly Channel<MonitorUpdate> _updates = Channel.CreateUnbounded<MonitorUpdate>();
    internal ConcurrentQueue<MonitorUpdate> All { get; } = new();
    internal Updates(IPortMonitor monitor) => monitor.Updated += (_, update) =>
    {
        All.Enqueue(update);
        _updates.Writer.TryWrite(update);
    };
    internal async Task<MonitorUpdate> NextAsync(MonitorState state)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            var update = await _updates.Reader.ReadAsync(timeout.Token);
            if (update.State == state) return update;
        }
    }
}
