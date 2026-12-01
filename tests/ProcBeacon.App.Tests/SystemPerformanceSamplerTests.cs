using System.Diagnostics;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.Tests;

public sealed class SystemPerformanceSamplerTests
{
    internal static long Stamp(double seconds) => (long)(seconds * Stopwatch.Frequency);
    internal static NetworkCounters Network(double seconds, ulong received = 100, ulong sent = 50, string id = "fixture-nic") =>
        new(id, "Fixture QA Ethernet", "Fixture QA adapter (not production)", "Ethernet", true, true,
            received, sent, Stamp(seconds), MetricStatus.Available, "Fixture QA counters");
    internal static SystemPerformanceSample Sample(double seconds, params NetworkCounters[] network) =>
        new(DateTimeOffset.UnixEpoch.AddSeconds(seconds), Stamp(seconds), MetricReading.Known(25, "Fixture CPU"),
            new(8UL * 1024 * 1024 * 1024, 2UL * 1024 * 1024 * 1024, MetricStatus.Available, "Fixture memory"),
            [new("0 Fixture QA", MetricReading.Known(1024, "read"), MetricReading.Known(2048, "write"), MetricReading.Known(10, "busy"))],
            network, new("Fixture QA CPU", 4, "Fixture QA Windows", "X64"), []);

    [Fact]
    public void FirstNetworkSampleIsMissingThenUsesActualElapsedTimeAndAllowsRealZero()
    {
        var sampler = new SystemPerformanceSampler();
        Assert.Equal(MetricStatus.FirstSample, Assert.Single(sampler.Sample(Sample(1, Network(1)), default).Network).ReceiveBytesPerSecond.Status);
        var next = Assert.Single(sampler.Sample(Sample(3.5, Network(3.5, 600, 50)), default).Network);
        Assert.Equal(200d, next.ReceiveBytesPerSecond.Value);
        Assert.Equal(0d, next.SendBytesPerSecond.Value);
    }
    [Theory]
    [InlineData(100UL, 50UL, 1)]
    [InlineData(100UL, 200UL, 0)]
    [InlineData(100UL, 200UL, -1)]
    [InlineData(100UL, 200UL, 0.01)]
    [InlineData(100UL, 200UL, 61)]
    public void CounterResetAndInvalidIntervalsAreNotZero(ulong before, ulong after, double seconds) =>
        Assert.Equal(MetricStatus.InvalidSample, SystemPerformanceSampler.CounterRate(before, after, TimeSpan.FromSeconds(seconds)).Status);

    [Fact]
    public void NewRemovedDisconnectedAndResetInterfacesGetFreshBaselines()
    {
        var sampler = new SystemPerformanceSampler();
        sampler.Sample(Sample(1, Network(1)), default);
        Assert.Null(Assert.Single(sampler.Sample(Sample(2, Network(2, 1, 1)), default).Network).ReceiveBytesPerSecond.Value);
        Assert.Equal(1d, Assert.Single(sampler.Sample(Sample(3, Network(3, 2, 2)), default).Network).ReceiveBytesPerSecond.Value);
        sampler.Sample(Sample(4, Network(4) with { IsUp = false, Status = MetricStatus.Disconnected }), default);
        Assert.Equal(MetricStatus.FirstSample, Assert.Single(sampler.Sample(Sample(5, Network(5)), default).Network).ReceiveBytesPerSecond.Status);
        sampler.Sample(Sample(6), default);
        Assert.Equal(MetricStatus.FirstSample, Assert.Single(sampler.Sample(Sample(7, Network(7)), default).Network).ReceiveBytesPerSecond.Status);
        Assert.Equal(MetricStatus.FirstSample, Assert.Single(sampler.Sample(Sample(8, Network(8, id: "new-guid")), default).Network).ReceiveBytesPerSecond.Status);
    }

    [Fact]
    public void PhysicalMemoryPercentUsesTotalMinusAvailableAndNotWorkingSetOrCommit()
    {
        var sample = Sample(1);
        Assert.Equal(6UL * 1024 * 1024 * 1024, sample.Memory.UsedBytes);
        Assert.Equal(75d, sample.Memory.UsedPercent.Value);
        Assert.Null(new PhysicalMemory(10, 20, MetricStatus.Available, "bad").UsedBytes);
        Assert.Equal(MetricStatus.InvalidSample, new PhysicalMemory(0, 0, MetricStatus.Available, "bad").UsedPercent.Status);
        Assert.Null(new PhysicalMemory(null, null, MetricStatus.Error, "unreadable").UsedPercent.Value);
    }

    [Fact]
    public void BadTimestampOrMetricDoesNotBecomeAValidChartValue()
    {
        var sampler = new SystemPerformanceSampler();
        sampler.Sample(Sample(2), default);
        Assert.Equal(MetricStatus.InvalidSample, sampler.Sample(Sample(1), default).Cpu.Status);
        Assert.Equal(MetricStatus.InvalidSample, sampler.Sample(Sample(1.5), default).Cpu.Status);
        Assert.Equal(MetricStatus.Available, sampler.Sample(Sample(3), default).Cpu.Status);
        Assert.Equal(MetricStatus.InvalidSample, SystemPerformanceSampler.Validate(new(200, MetricStatus.Available, "bad"), true).Status);
        Assert.Equal(MetricStatus.InvalidSample, SystemPerformanceSampler.Validate(new(double.NaN, MetricStatus.Available, "bad")).Status);
        Assert.Null(SystemPerformanceSampler.Validate(new(0, MetricStatus.Unknown, "unavailable")).Value);
    }

    [Fact]
    public void AggregateRequiresAllSelectedSourcesAndDoesNotDoubleCountImplicitly()
    {
        Assert.Equal(30d, SystemPerformanceSampler.Sum([MetricReading.Known(10, "a"), MetricReading.Known(20, "b")], "selected").Value);
        Assert.Null(SystemPerformanceSampler.Sum([MetricReading.Known(10, "a"), MetricReading.Missing(MetricStatus.Error, "b")], "selected").Value);
        Assert.Null(SystemPerformanceSampler.Sum([], "none").Value);
    }

    [Fact]
    public void CancellationDoesNotCommitTheInterfaceBaselines()
    {
        var sampler = new SystemPerformanceSampler();
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => sampler.Sample(Sample(1, Network(1)), cancel.Token));
        Assert.Equal(MetricStatus.FirstSample, Assert.Single(sampler.Sample(Sample(2, Network(2)), default).Network).ReceiveBytesPerSecond.Status);
    }

    [Fact]
    public void HistoryIsBoundedByTimeAndCapacityAndKeepsGapsWithoutFakeZeros()
    {
        var history = new PerformanceHistory();
        for (int second = 0; second < 10000; second++)
            history.Add(new(Stamp(second), DateTimeOffset.UnixEpoch.AddSeconds(second), second % 2 == 0 ? 50 : null, 75, null, null, 0, null));
        Assert.Equal(PerformanceHistory.Capacity, history.Count);
        Assert.True(Stopwatch.GetElapsedTime(history[0].Timestamp, history[^1].Timestamp) <= TimeSpan.FromSeconds(120));
        Assert.Null(history[^1].Cpu);
        Assert.Equal(0d, history[^1].Receive);
        Assert.False(history.Add(history[^1]));
        history.ResetScope(disk: false);
        Assert.All(history, point => Assert.Null(point.Receive));
        Assert.Equal(75d, history[^1].Memory);
    }

    [Fact]
    public void SubsecondRefreshesCoalescePerSecondWithoutLosingTheWholeWindow()
    {
        var history = new PerformanceHistory();
        for (int index = 0; index <= 12000; index++)
        {
            double second = index / 100d;
            history.Add(new(Stamp(second), DateTimeOffset.UnixEpoch.AddSeconds(second), 0, 0, 0, 0, 0, 0));
        }
        Assert.Equal(121, history.Count);
        Assert.Equal(Stamp(120), history[^1].Timestamp);
        history.Add(new(Stamp(400), DateTimeOffset.UnixEpoch.AddSeconds(400), null, null, null, null, null, null));
        Assert.Single(history);
    }
}
