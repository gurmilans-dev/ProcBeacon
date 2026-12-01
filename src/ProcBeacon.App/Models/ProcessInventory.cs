using ProcBeacon.Core.Models;

namespace ProcBeacon.App.Models;

public sealed record CpuUsage(double? Percent, string Description);
public sealed record ProcessReading(ProcessSnapshot Process, CpuUsage Cpu);

public sealed class ProcessInventory(IEnumerable<ProcessReading> entries, IEnumerable<CollectionIssue> issues,
    DateTimeOffset capturedAt, DateTimeOffset completedAt, string? error = null)
{
    public IReadOnlyList<ProcessReading> Entries { get; } = Array.AsReadOnly(entries.ToArray());
    public IReadOnlyList<CollectionIssue> Issues { get; } = Array.AsReadOnly(issues.ToArray());
    public DateTimeOffset CapturedAt { get; } = capturedAt;
    public DateTimeOffset CompletedAt { get; } = completedAt;
    public string? Error { get; } = error;
    public bool IsComplete => Error is null && Issues.Count == 0;
}
