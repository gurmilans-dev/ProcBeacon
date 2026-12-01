using ProcBeacon.Core.Models;

namespace ProcBeacon.Core.Workspaces;

public sealed record WorkspaceService(Guid Id, string Name, string RelativeDirectory);
public sealed record WorkspaceRegistration(Guid Id, string Name, string Directory, IReadOnlyList<WorkspaceService> Services);
public sealed record WorkspaceConfiguration(int SchemaVersion, bool ContextEnabled, IReadOnlyList<WorkspaceRegistration> Workspaces)
{
    public const int CurrentSchema = 1;
    public static WorkspaceConfiguration Empty => new(CurrentSchema, false, []);
}
public sealed record WorkspaceServiceRoot(WorkspaceService Service, string? CanonicalDirectory);
public sealed record WorkspaceRoot(WorkspaceRegistration Registration, string? CanonicalDirectory,
    IReadOnlyList<WorkspaceServiceRoot> Services, string Status);
public enum WorkspaceContextStatus { Available, Disabled, Pending, Unavailable, AccessDenied, OtherAccount, Exited, IdentityChanged, Unsupported, Collision, Contradictory }
public sealed record WorkspacePathClaim(Guid WorkspaceId, Guid? ServiceId, string RelativeEntry);
// Only allowlisted metadata: no argv, image path or absolute entrypoint can escape the reader.
public sealed record WorkspaceProcessContext(ProcessIdentity Identity, WorkspaceContextStatus Status, string Reason,
    string TimestampComparison, IReadOnlyList<WorkspacePathClaim> Claims, DateTimeOffset CapturedAt)
{
    public static WorkspaceProcessContext Missing(ProcessIdentity identity, WorkspaceContextStatus status, string reason) =>
        new(identity, status, reason, "Unavailable", [], DateTimeOffset.UtcNow);
}
public enum WorkspaceAssociationKind { Unknown, Inferred, Explicit }
public sealed record WorkspaceEvidence(string Code, string? RelativeEntry = null);
public sealed record WorkspaceAssociation(WorkspaceAssociationKind Kind, Guid? WorkspaceId, Guid? ServiceId,
    string Reason, IReadOnlyList<Guid> Candidates, IReadOnlyList<WorkspaceEvidence> Evidence);
public sealed record ManualWorkspaceAssociation(ProcessIdentity Identity, Guid WorkspaceId, Guid? ServiceId);

public interface IWorkspaceContextReader
{
    Task<WorkspaceProcessContext> ReadAsync(ProcessSnapshot process, IReadOnlyList<WorkspaceRoot> roots, CancellationToken cancellationToken);
}
public interface IWorkspacePathResolver
{
    IReadOnlyList<WorkspaceRoot> Resolve(WorkspaceConfiguration configuration, CancellationToken cancellationToken);
}
public interface IWorkspaceIdentityVerifier
{
    Task<bool> VerifyAsync(ProcessIdentity identity, CancellationToken cancellationToken);
}
