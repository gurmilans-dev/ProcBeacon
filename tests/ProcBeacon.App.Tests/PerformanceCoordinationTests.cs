using System.IO;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Collectors;
using ProcBeacon.Core.Models;
using static ProcBeacon.App.Tests.SystemPerformanceSamplerTests;

namespace ProcBeacon.App.Tests;

public sealed class PerformanceCoordinationTests
{
    [Fact]
    public async Task PerformanceEveryCycleInspectionEveryTwoSecondsAndExplicitRefreshForcesBoth()
    {
        var clock = new Clock(); var ports = new Ports(); var processes = new Processes(); var performance = new Performance();
        var scanner = new PortScanService(ports, processes, performance, clock);
        var first = await scanner.CollectAsync(default);
        clock.Seconds = 1;
        var second = await scanner.CollectAsync(default);
        Assert.Same(first.Processes, second.Processes);
        Assert.Equal(1, ports.Reads); Assert.Equal(1, processes.Reads); Assert.Equal(2, performance.Reads);
        clock.Seconds = 2;
        var third = await scanner.CollectAsync(default);
        Assert.NotSame(first.Processes, third.Processes); Assert.Equal(2, ports.Reads);
        scanner.RequestFullRefresh();
        await scanner.CollectAsync(default);
        Assert.Equal(3, ports.Reads); Assert.Equal(3, processes.Reads); Assert.Equal(4, performance.Reads);
    }

    [Fact]
    public async Task NativePerformanceFailureProducesExplicitGapsWithoutDiscardingOtherViewsAndRecovers()
    {
        var performance = new Performance { Failure = new IOException("fixture PDH error") };
        var scanner = new PortScanService(new Ports(), new Processes(), performance);
        var failed = await scanner.CollectAsync(default);
        Assert.NotNull(failed.Processes);
        Assert.Null(failed.Performance!.Cpu.Value);
        Assert.Equal(MetricStatus.Error, failed.Performance.Cpu.Status);
        Assert.Equal(MetricStatus.Error, failed.Performance.Sample.NetworkStatus);
        Assert.Single(failed.Performance.Sample.Issues);
        performance.Failure = null;
        var recovered = await scanner.CollectAsync(default);
        Assert.Equal(25d, recovered.Performance!.Cpu.Value);
    }

    [Fact]
    public async Task CancellationDoesNotConsumeARequestedInspectionRefresh()
    {
        var ports = new Ports(); var performance = new Performance();
        var scanner = new PortScanService(ports, new Processes(), performance);
        await scanner.CollectAsync(default);
        scanner.RequestFullRefresh();
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scanner.CollectAsync(cancel.Token));
        await scanner.CollectAsync(default);
        Assert.Equal(2, ports.Reads);
    }

    private sealed class Clock : TimeProvider
    {
        internal double Seconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => (long)(Seconds * 1000);
    }
    private sealed class Ports : IPortCollector
    {
        internal int Reads;
        public Task<CollectionResult<NetworkEndpoint>> CollectAsync(EndpointFilter? filter = null, CancellationToken cancellationToken = default)
        { Reads++; cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(new CollectionResult<NetworkEndpoint>([], [], DateTimeOffset.UtcNow)); }
    }
    private sealed class Processes : IProcessCollector
    {
        internal int Reads;
        public Task<CollectionResult<ProcessSnapshot>> CollectAsync(int? processId = null, CancellationToken cancellationToken = default)
        { Reads++; cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(new CollectionResult<ProcessSnapshot>([], [], DateTimeOffset.UtcNow)); }
    }
    private sealed class Performance : ISystemPerformanceCollector
    {
        internal int Reads; internal Exception? Failure;
        public Task<SystemPerformanceSample> CollectAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested(); Reads++; if (Failure is not null) throw Failure;
            var sample = Sample(Reads);
            return Task.FromResult(new SystemPerformanceSample(sample.CapturedAt, System.Diagnostics.Stopwatch.GetTimestamp(),
                sample.Cpu, sample.Memory, sample.Disks, sample.Network, sample.Hardware, sample.Issues));
        }
    }
}
