namespace ProcBeacon.Core.Models;

/// <summary>Working set is physical resident memory in bytes, not private/committed memory.</summary>
public sealed record ProcessSnapshot(
    int ProcessId,
    string? Name,
    string? ExecutablePath,
    long? WorkingSetBytes,
    DateTimeOffset? CreatedAt)
{
    /// <summary>Cumulative user + kernel CPU time, not a percentage.</summary>
    public TimeSpan? TotalProcessorTime { get; init; }
    /// <summary>Stopwatch.GetTimestamp() after reading TotalProcessorTime; null if unavailable.</summary>
    public long? CpuTimestamp { get; init; }
    public ProcessIdentity? Identity => CreatedAt is { } created ? new(ProcessId, created) : null;
}

/// <summary>An observed process identity; snapshots and endpoint ownership are not atomic.</summary>
public readonly record struct ProcessIdentity(int ProcessId, DateTimeOffset CreatedAt);
