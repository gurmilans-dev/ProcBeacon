using ProcBeacon.Core.Models;

namespace ProcBeacon.App.Models;

public sealed record NetworkActivity(NetworkCounters Counters, MetricReading ReceiveBytesPerSecond, MetricReading SendBytesPerSecond);

public sealed class PerformanceFrame(SystemPerformanceSample sample, MetricReading cpu,
    IEnumerable<DiskActivity> disks, IEnumerable<NetworkActivity> network)
{
    public SystemPerformanceSample Sample { get; } = sample;
    public MetricReading Cpu { get; } = cpu;
    public IReadOnlyList<DiskActivity> Disks { get; } = Array.AsReadOnly(disks.ToArray());
    public IReadOnlyList<NetworkActivity> Network { get; } = Array.AsReadOnly(network.ToArray());
}

public sealed record PerformancePoint(long Timestamp, DateTimeOffset CapturedAt, double? Cpu, double? Memory,
    double? DiskRead, double? DiskWrite, double? Receive, double? Send, bool BreakBefore = false);
