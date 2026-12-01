namespace ProcBeacon.Core.Models;

public enum CollectionIssueKind
{
    InformationUnavailable,
    AccessDenied,
    ProcessUnavailable,
    NativeError,
    InvalidData,
    Unsupported
}

public sealed record CollectionIssue(
    string Source,
    CollectionIssueKind Kind,
    string Message,
    int? ProcessId = null,
    int? NativeErrorCode = null);

/// <summary>Items remain usable when individual tables or process fields could not be read.</summary>
public sealed class CollectionResult<T>
{
    public CollectionResult(IEnumerable<T> items, IEnumerable<CollectionIssue> issues,
        DateTimeOffset capturedAt)
    {
        Items = Array.AsReadOnly(items.ToArray());
        Issues = Array.AsReadOnly(issues.ToArray());
        CapturedAt = capturedAt;
    }

    public IReadOnlyList<T> Items { get; }
    public IReadOnlyList<CollectionIssue> Issues { get; }
    public DateTimeOffset CapturedAt { get; }
    public bool IsComplete => Issues.Count == 0;
}
