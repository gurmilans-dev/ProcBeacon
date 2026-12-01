using System.IO;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Collectors;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.Tests;

public sealed class PortScanServiceTests
{
    [Fact]
    public async Task JoinsOwnersAndKeepsNativeAndRelevantProcessIssues()
    {
        var nativeIssue = new CollectionIssue("Tcp/IPv4.State", CollectionIssueKind.InformationUnavailable, "state 0");
        var ownerIssue = new CollectionIssue("Process.Path", CollectionIssueKind.AccessDenied, "denied", 42, 5);
        var unrelated = ownerIssue with { ProcessId = 999 };
        var entry = Samples.Entry();
        var service = new PortScanService(new Ports(new([entry.Endpoint], [nativeIssue], DateTimeOffset.UtcNow)),
            new Processes(_ => Task.FromResult(new CollectionResult<ProcessSnapshot>([entry.Process!], [ownerIssue, unrelated], DateTimeOffset.UtcNow))));
        var snapshot = await service.CollectAsync(CancellationToken.None);
        Assert.Same(entry.Process, Assert.Single(snapshot.Entries).Process);
        Assert.False(snapshot.IsComplete);
        Assert.Equal(new[] { nativeIssue, ownerIssue }, snapshot.Issues);
    }

    [Fact]
    public async Task ProcessCollectorFailureKeepsNetworkRowsAsPartial()
    {
        var service = new PortScanService(new Ports(new([Samples.Entry().Endpoint], [], DateTimeOffset.UtcNow)),
            new Processes(_ => throw new IOException("process read failed")));
        var snapshot = await service.CollectAsync(CancellationToken.None);
        Assert.Null(Assert.Single(snapshot.Entries).Process);
        Assert.False(snapshot.IsComplete);
        Assert.Equal("process read failed", Assert.Single(snapshot.Issues).Message);
    }

    [Fact]
    public async Task AnOwnerThatExitedBetweenSnapshotsIsExplicitlyReported()
    {
        var service = new PortScanService(new Ports(new([Samples.Entry().Endpoint], [], DateTimeOffset.UtcNow)),
            new Processes(_ => Task.FromResult(new CollectionResult<ProcessSnapshot>([], [], DateTimeOffset.UtcNow))));
        var snapshot = await service.CollectAsync(CancellationToken.None);
        Assert.False(snapshot.IsComplete);
        Assert.Equal(CollectionIssueKind.ProcessUnavailable, Assert.Single(snapshot.Issues).Kind);
    }

    [Fact]
    public async Task ProcessCancellationIsNotTurnedIntoAnIssue()
    {
        var service = new PortScanService(new Ports(new([Samples.Entry().Endpoint], [], DateTimeOffset.UtcNow)),
            new Processes(token => throw new OperationCanceledException(token)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CollectAsync(CancellationToken.None));
    }

    [Fact]
    public async Task UnknownOwnersDoNotBecomeIdleAndInventoryStillIncludesProcessesWithoutPorts()
    {
        var service = new PortScanService(new Ports(new([Samples.Entry(pid: null).Endpoint], [], DateTimeOffset.UtcNow)),
            new Processes(_ => Task.FromResult(new CollectionResult<ProcessSnapshot>([Samples.Entry().Process!], [], DateTimeOffset.UtcNow))));
        var snapshot = await service.CollectAsync(CancellationToken.None);
        Assert.Null(Assert.Single(snapshot.Entries).Process);
        Assert.True(snapshot.IsComplete);
        Assert.Single(snapshot.Processes!.Entries);
    }

    private sealed class Ports(CollectionResult<NetworkEndpoint> result) : IPortCollector
    {
        public Task<CollectionResult<NetworkEndpoint>> CollectAsync(EndpointFilter? filter = null,
            CancellationToken cancellationToken = default) => Task.FromResult(result);
    }

    [Fact]
    public async Task AReusedPidCreatedAfterNetworkCaptureDoesNotIdentifyTheEarlierOwner()
    {
        var entry = Samples.Entry();
        var process = entry.Process! with { CreatedAt = DateTimeOffset.UtcNow.AddMinutes(1) };
        var service = new PortScanService(new Ports(new([entry.Endpoint], [], DateTimeOffset.UtcNow)),
            new Processes(_ => Task.FromResult(new CollectionResult<ProcessSnapshot>([process], [], DateTimeOffset.UtcNow))));
        var result = await service.CollectAsync(default);
        Assert.Null(Assert.Single(result.Entries).Process);
        Assert.Equal(42, Assert.Single(result.Entries).Endpoint.OwnerProcessId);
        Assert.Contains(result.Issues, issue => issue.Source == "Process.Identity");
        Assert.Contains(result.Processes!.Issues, issue => issue.Source == "Process.Identity");
    }

    [Fact]
    public async Task AGlobalEnumerationIssueIsAnInventoryErrorRatherThanAnEmptySuccessfulRefresh()
    {
        var service = new PortScanService(new Ports(new([], [], DateTimeOffset.UtcNow)),
            new Processes(_ => Task.FromResult(new CollectionResult<ProcessSnapshot>([],
                [new("Process.Enumerate", CollectionIssueKind.NativeError, "enumeration failed")], DateTimeOffset.UtcNow))));
        var snapshot = await service.CollectAsync(default);
        Assert.Equal("enumeration failed", snapshot.Processes!.Error);
        Assert.False(snapshot.Processes.IsComplete);
    }

    [Fact]
    public async Task NetworkFailureDoesNotDiscardTheProcessInventory()
    {
        var service = new PortScanService(new FailedPorts(),
            new Processes(_ => Task.FromResult(new CollectionResult<ProcessSnapshot>([Samples.Entry().Process!], [], DateTimeOffset.UtcNow))));
        var result = await service.CollectAsync(default);
        Assert.NotNull(result.NetworkError);
        Assert.False(result.EndpointsComplete);
        Assert.Single(result.Processes!.Entries);
        Assert.False(result.Processes.IsComplete);
    }

    private sealed class FailedPorts : IPortCollector
    {
        public Task<CollectionResult<NetworkEndpoint>> CollectAsync(EndpointFilter? filter = null,
            CancellationToken cancellationToken = default) => throw new IOException("network failed");
    }

    private sealed class Processes(Func<CancellationToken, Task<CollectionResult<ProcessSnapshot>>> collect) : IProcessCollector
    {
        public Task<CollectionResult<ProcessSnapshot>> CollectAsync(int? processId = null,
            CancellationToken cancellationToken = default) => collect(cancellationToken);
    }
}
