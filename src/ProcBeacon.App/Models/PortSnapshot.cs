using ProcBeacon.Core.Models;

namespace ProcBeacon.App.Models;

public sealed record PortEntry(NetworkEndpoint Endpoint, ProcessSnapshot? Process);

public sealed class PortSnapshot(IEnumerable<PortEntry> entries, IEnumerable<CollectionIssue> issues,
    DateTimeOffset capturedAt, DateTimeOffset completedAt, ProcessInventory? processes = null,
    bool? endpointsComplete = null, string? networkError = null, PerformanceFrame? performance = null)
{
    public IReadOnlyList<PortEntry> Entries { get; } = Array.AsReadOnly(entries.ToArray());
    public IReadOnlyList<CollectionIssue> Issues { get; } = Array.AsReadOnly(issues.ToArray());
    public DateTimeOffset CapturedAt { get; } = capturedAt;
    public DateTimeOffset CompletedAt { get; } = completedAt;
    public bool IsComplete => NetworkError is null && Issues.Count == 0;
    public ProcessInventory? Processes { get; } = processes;
    public bool EndpointsComplete { get; } = endpointsComplete ?? !issues.Any();
    public string? NetworkError { get; } = networkError;
    public PerformanceFrame? Performance { get; } = performance;
}
