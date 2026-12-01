using System.Net;
using System.Net.NetworkInformation;
using System.Threading.Channels;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.App.Tests;

public sealed class WorkspaceCoordinatorTests
{
    internal static readonly WorkspaceRegistration Atlas = new(Guid.NewGuid(), "Atlas", @"C:\Fixture\Atlas", [new(Guid.NewGuid(), "API", @"apps\api"), new(Guid.NewGuid(), "Web", @"apps\web")]);
    internal static readonly WorkspaceRegistration Notes = new(Guid.NewGuid(), "Notes", @"C:\Fixture\Notes", []);
    internal static WorkspaceConfiguration Config(bool enabled = true) => new(1, enabled, [Atlas, Notes]);
    internal static ProcessSnapshot Process(int pid = 1, int ticks = 7) => new(pid, "node", @"C:\Runtime\node.exe", 1024, DateTimeOffset.UnixEpoch.AddTicks(1234560 + ticks));
    internal static PortSnapshot Snapshot(params ProcessSnapshot[] processes)
    {
        var captured = DateTimeOffset.UtcNow;
        var inventory = new ProcessInventory(processes.Select(p => new ProcessReading(p, new(1, "fixture"))), [], captured, captured);
        return new(processes.Select(p => new PortEntry(new(TransportProtocol.Tcp, IPAddress.Loopback, 3000 + p.ProcessId, null, null, TcpState.Unknown, p.ProcessId), p)), [], captured, captured, inventory, false);
    }
    internal sealed class Provider : IWorkspaceContextReader, IWorkspacePathResolver, IWorkspaceIdentityVerifier
    {
        internal Func<ProcessSnapshot, CancellationToken, Task<WorkspaceProcessContext>>? Handler;
        internal Func<ProcessIdentity, CancellationToken, Task<bool>>? IdentityHandler;
        internal int Calls, Active, MaxActive, Resolutions;
        internal static WorkspaceProcessContext Available(ProcessSnapshot process) => new(process.Identity!.Value, WorkspaceContextStatus.Available, "Available", "SameUtcMicrosecond", [new(Atlas.Id, Atlas.Services[0].Id, @"apps\api\server.cjs")], DateTimeOffset.UtcNow);
        public async Task<WorkspaceProcessContext> ReadAsync(ProcessSnapshot process, IReadOnlyList<WorkspaceRoot> roots, CancellationToken token)
        {
            Interlocked.Increment(ref Calls); int active = Interlocked.Increment(ref Active); MaxActive = Math.Max(MaxActive, active);
            try { return Handler is null ? Available(process) : await Handler(process, token); }
            finally { Interlocked.Decrement(ref Active); }
        }
        public IReadOnlyList<WorkspaceRoot> Resolve(WorkspaceConfiguration config, CancellationToken token)
        { Resolutions++; return config.Workspaces.Select(w => new WorkspaceRoot(w, w.Directory, [], "Available")).ToArray(); }
        public Task<bool> VerifyAsync(ProcessIdentity identity, CancellationToken token) => IdentityHandler?.Invoke(identity, token) ?? Task.FromResult(true);
    }
    internal sealed class Stream
    {
        private readonly Channel<WorkspaceProjection> _channel = Channel.CreateUnbounded<WorkspaceProjection>();
        internal Stream(WorkspaceCoordinator coordinator) => coordinator.Changed += (_, projection) => _channel.Writer.TryWrite(projection);
        internal async Task<WorkspaceProjection> Until(Func<WorkspaceProjection, bool> predicate)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (true) { var snapshot = await _channel.Reader.ReadAsync(timeout.Token); if (predicate(snapshot)) return snapshot; }
        }
    }
    [Fact] public async Task FiveNodeFlowKeepsTwoUnknownAndInvalidatesManualChoiceOnRestart()
    {
        var provider = new Provider { Handler = (process, _) => Task.FromResult(process.ProcessId >= 4
            ? WorkspaceProcessContext.Missing(process.Identity!.Value, process.ProcessId == 4 ? WorkspaceContextStatus.Unsupported : WorkspaceContextStatus.AccessDenied, process.ProcessId == 4 ? "RelativeOrUnsupportedEntry" : "WmiUnavailable")
            : Provider.Available(process) with { Claims = [new(process.ProcessId == 2 ? Notes.Id : Atlas.Id, process.ProcessId == 2 ? null : Atlas.Services[0].Id, "server.cjs")] }) };
        var coordinator = new WorkspaceCoordinator(provider, provider, provider); var stream = new Stream(coordinator); coordinator.Configure(Config());
        var processes = Enumerable.Range(1, 5).Select(pid => Process(pid)).ToArray();
        coordinator.Observe(new(1, 1, MonitorState.Partial, Snapshot(processes)));
        var observed = await stream.Until(p => !p.Busy && p.Processes.Count == 5 && p.Processes.Count(r => r.Association.Kind == WorkspaceAssociationKind.Inferred) == 3);
        Assert.Equal(2, observed.Processes.Count(p => p.Association.Kind == WorkspaceAssociationKind.Unknown));
        Assert.Equal(TcpState.Unknown, observed.Processes[0].Endpoints.Entries[0].Endpoint.State);
        Assert.False(observed.Processes[0].Endpoints.Complete);
        Assert.True(await coordinator.AssociateAsync(processes[3].Identity!.Value, Atlas.Id, Atlas.Services[1].Id, default));
        Assert.Equal(1, coordinator.ManualBindings);
        var replacement = processes[3] with { CreatedAt = processes[3].CreatedAt!.Value.AddSeconds(1) };
        processes[3] = replacement; coordinator.Observe(new(2, 2, MonitorState.Partial, Snapshot(processes)));
        var restarted = await stream.Until(p => !p.Busy && p.BaseGeneration == 2 && p.Processes.Any(r => r.Reading.Process.Identity == replacement.Identity && r.Association.Kind == WorkspaceAssociationKind.Unknown));
        Assert.Equal(0, coordinator.ManualBindings); Assert.Equal(2, restarted.Configuration.Workspaces.Count); await coordinator.StopAsync();
    }
    [Fact] public async Task NoConsentMeansNoMetadataQueriesAndNoTimer()
    {
        var provider = new Provider(); var coordinator = new WorkspaceCoordinator(provider, provider, provider); var stream = new Stream(coordinator);
        coordinator.Configure(Config(false)); coordinator.Observe(new(1, 1, MonitorState.Complete, Snapshot(Process())));
        var result = await stream.Until(p => !p.Busy && p.Processes.Count == 1 && p.Roots.Count == 2);
        Assert.Equal("ContextDisabled", result.Processes[0].Association.Reason); Assert.Equal(0, provider.Calls);
        Assert.Equal(1, provider.Resolutions); await coordinator.StopAsync();
    }
    [Fact] public async Task KnownSubMicrosecondCollisionRefusesInference()
    {
        var provider = new Provider(); var coordinator = new WorkspaceCoordinator(provider, provider, provider); var stream = new Stream(coordinator); coordinator.Configure(Config());
        coordinator.Observe(new(1, 1, MonitorState.Complete, Snapshot(Process())));
        await stream.Until(p => !p.Busy && p.Processes.Any(r => r.Association.Kind == WorkspaceAssociationKind.Inferred));
        coordinator.Observe(new(2, 2, MonitorState.Complete, Snapshot(Process(ticks: 8))));
        var result = await stream.Until(p => p.BaseGeneration == 2 && p.Processes.Any(r => r.Association.Reason == "MicrosecondCollision"));
        Assert.Equal(WorkspaceAssociationKind.Unknown, result.Processes[0].Association.Kind); Assert.Equal(1, provider.Calls); await coordinator.StopAsync();
    }
    [Fact] public async Task LateQueryCannotSurvivePauseAndCannotOverlapReplacementQuery()
    {
        var calls = Channel.CreateUnbounded<TaskCompletionSource<WorkspaceProcessContext>>();
        var provider = new Provider { Handler = async (process, _) => { var done = new TaskCompletionSource<WorkspaceProcessContext>(TaskCreationOptions.RunContinuationsAsynchronously); calls.Writer.TryWrite(done); return await done.Task; } };
        var coordinator = new WorkspaceCoordinator(provider, provider, provider); var stream = new Stream(coordinator); coordinator.Configure(Config());
        var process = Process(); coordinator.Observe(new(1, 1, MonitorState.Complete, Snapshot(process)));
        var first = await calls.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        coordinator.Observe(new(2, 2, MonitorState.Paused)); coordinator.Observe(new(3, 3, MonitorState.Complete, Snapshot(process)));
        Assert.Equal(1, provider.Calls); first.SetResult(Provider.Available(process));
        var second = await calls.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)); second.SetResult(Provider.Available(process));
        var result = await stream.Until(p => p.BaseGeneration == 3 && !p.Busy && p.Processes.Any(r => r.Association.Kind == WorkspaceAssociationKind.Inferred));
        Assert.False(result.Previous); Assert.Equal(1, provider.MaxActive); await coordinator.StopAsync();
    }
    [Fact] public async Task RevokeConsentDiscardsInFlightContext()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource<WorkspaceProcessContext>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new Provider { Handler = (process, _) => { entered.SetResult(); return done.Task; } };
        var coordinator = new WorkspaceCoordinator(provider, provider, provider); var stream = new Stream(coordinator); coordinator.Configure(Config());
        coordinator.Observe(new(1, 1, MonitorState.Complete, Snapshot(Process()))); await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        coordinator.Configure(Config(false)); done.SetResult(Provider.Available(Process()));
        var result = await stream.Until(p => !p.Busy && p.Processes.Count == 1 && !p.Configuration.ContextEnabled);
        Assert.Equal(WorkspaceAssociationKind.Unknown, result.Processes[0].Association.Kind); Assert.Equal(0, coordinator.CachedContexts); await coordinator.StopAsync();
    }
    [Fact] public async Task ManualTargetIsFrozenAndNativeValidationFailureIsNotAccepted()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var verified = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new Provider { IdentityHandler = (_, _) => { entered.SetResult(); return verified.Task; } };
        var coordinator = new WorkspaceCoordinator(provider, provider, provider); coordinator.Configure(Config(false));
        coordinator.Observe(new(1, 1, MonitorState.Complete, Snapshot(Process())));
        var pending = coordinator.AssociateAsync(Process().Identity!.Value, Atlas.Id, null, default); await entered.Task;
        coordinator.Observe(new(2, 2, MonitorState.Complete, Snapshot(Process() with { CreatedAt = DateTimeOffset.UtcNow })));
        verified.SetResult(true); Assert.False(await pending); Assert.Equal(0, coordinator.ManualBindings); await coordinator.StopAsync();
    }
    [Fact] public async Task CacheAndReadBudgetAreBoundedAndUnchangedSnapshotsDoNotRequery()
    {
        var provider = new Provider(); var coordinator = new WorkspaceCoordinator(provider, provider, provider); var stream = new Stream(coordinator); coordinator.Configure(Config());
        var snapshot = Snapshot(Enumerable.Range(1, 300).Select(pid => Process(pid)).ToArray());
        for (int sequence = 1; sequence <= 32; sequence++)
        {
            coordinator.Observe(new(sequence, sequence, MonitorState.Complete, snapshot));
            await stream.Until(p => !p.Busy && p.BaseGeneration == sequence && coordinator.CachedContexts >= sequence * 8);
        }
        coordinator.Observe(new(33, 33, MonitorState.Complete, snapshot));
        coordinator.Observe(new(34, 34, MonitorState.Complete, snapshot));
        Assert.Equal(256, coordinator.CachedContexts); Assert.Equal(256, provider.Calls); Assert.Equal(1, provider.MaxActive); Assert.Equal(1, provider.Resolutions);
        await coordinator.StopAsync();
    }
    [Fact] public async Task ContextProviderErrorsAreSanitizedPerProcess()
    {
        string canary = Guid.NewGuid().ToString("N"); var provider = new Provider { Handler = (_, _) => throw new InvalidOperationException(canary) };
        var coordinator = new WorkspaceCoordinator(provider, provider, provider); var stream = new Stream(coordinator); coordinator.Configure(Config()); coordinator.Observe(new(1,1,MonitorState.Complete,Snapshot(Process())));
        var result = await stream.Until(p => !p.Busy && p.Processes.Any(r => r.Association.Reason == "ContextUnavailable"));
        Assert.DoesNotContain(canary, System.Text.Json.JsonSerializer.Serialize(result.Processes.Select(r => r.Association))); await coordinator.StopAsync();
    }
    private sealed class Clock : TimeProvider
    { internal DateTimeOffset Now = DateTimeOffset.UtcNow; public override DateTimeOffset GetUtcNow() => Now; }
    [Fact] public async Task TtlRetriesOnlyAfterExpiryAndRefreshesRegisteredRootAvailability()
    {
        var provider = new Provider(); var clock = new Clock(); var coordinator = new WorkspaceCoordinator(provider,provider,provider,clock); var stream = new Stream(coordinator);
        coordinator.Configure(Config()); coordinator.Observe(new(1,1,MonitorState.Complete,Snapshot(Process())));
        await stream.Until(p=>!p.Busy && p.Processes.Any(r=>r.Association.Kind==WorkspaceAssociationKind.Inferred));
        clock.Now=clock.Now.AddSeconds(29); coordinator.Observe(new(2,2,MonitorState.Complete,Snapshot(Process())));
        Assert.Equal(1,provider.Calls); Assert.Equal(1,provider.Resolutions);
        clock.Now=clock.Now.AddSeconds(2); coordinator.Observe(new(3,3,MonitorState.Complete,Snapshot(Process())));
        await stream.Until(p=>!p.Busy && p.BaseGeneration==3 && provider.Calls==2);
        Assert.Equal(2,provider.Resolutions); await coordinator.StopAsync();
    }
}
