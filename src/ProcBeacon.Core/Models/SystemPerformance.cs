namespace ProcBeacon.Core.Models;

public enum MetricStatus { Available, FirstSample, Unknown, Error, Unsupported, InvalidSample, Disconnected }

/// <summary>A missing metric is never encoded as zero. Units belong to the containing field.</summary>
public sealed record MetricReading(double? Value, MetricStatus Status, string Detail)
{
    public static MetricReading Known(double value, string detail) => double.IsFinite(value) && value >= 0
        ? new(value, MetricStatus.Available, detail) : Missing(MetricStatus.InvalidSample, "Valore numerico non valido. " + detail);
    public static MetricReading Missing(MetricStatus status, string detail) => new(null, status, detail);
}

public sealed record PhysicalMemory(ulong? TotalBytes, ulong? AvailableBytes, MetricStatus Status, string Detail)
{
    public ulong? UsedBytes => Status == MetricStatus.Available && TotalBytes is { } total && AvailableBytes is { } available && available <= total ? total - available : null;
    public MetricReading UsedPercent => UsedBytes is { } used && TotalBytes is > 0
        ? MetricReading.Known(100d * used / TotalBytes.Value, Detail) : MetricReading.Missing(Status == MetricStatus.Available ? MetricStatus.InvalidSample : Status, Detail);
}

public sealed record DiskActivity(string Instance, MetricReading ReadBytesPerSecond,
    MetricReading WriteBytesPerSecond, MetricReading BusyPercent);

public sealed record NetworkCounters(string Id, string Name, string Description, string InterfaceType,
    bool IsUp, bool DefaultCandidate, ulong? ReceivedBytes, ulong? SentBytes, long Timestamp,
    MetricStatus Status, string Detail);

public sealed record SystemHardware(string? ProcessorName, int? LogicalProcessors, string OperatingSystem, string Architecture);

/// <summary>CPU/disk rates are cooked by PDH; network totals are cumulative interface counters.</summary>
public sealed class SystemPerformanceSample(DateTimeOffset capturedAt, long timestamp, MetricReading cpu,
    PhysicalMemory memory, IEnumerable<DiskActivity> disks, IEnumerable<NetworkCounters> network,
    SystemHardware hardware, IEnumerable<CollectionIssue> issues, MetricStatus networkStatus = MetricStatus.Available)
{
    public DateTimeOffset CapturedAt { get; } = capturedAt;
    public long Timestamp { get; } = timestamp;
    public MetricReading Cpu { get; } = cpu;
    public PhysicalMemory Memory { get; } = memory;
    public IReadOnlyList<DiskActivity> Disks { get; } = Array.AsReadOnly(disks.ToArray());
    public IReadOnlyList<NetworkCounters> Network { get; } = Array.AsReadOnly(network.ToArray());
    public MetricStatus NetworkStatus { get; } = networkStatus;
    public SystemHardware Hardware { get; } = hardware;
    public IReadOnlyList<CollectionIssue> Issues { get; } = Array.AsReadOnly(issues.ToArray());
}
