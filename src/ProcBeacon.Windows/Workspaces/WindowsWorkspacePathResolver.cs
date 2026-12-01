using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.Windows.Workspaces;

internal sealed record EntryPoint(string Status, string? AbsolutePath)
{
    public override string ToString() => $"EntryPoint({Status}, path omitted)";
}

public sealed class WindowsWorkspacePathResolver : IWorkspacePathResolver
{
    public IReadOnlyList<WorkspaceRoot> Resolve(WorkspaceConfiguration configuration, CancellationToken cancellationToken)
    {
        List<WorkspaceRoot> roots = [];
        foreach (var registration in configuration.Workspaces)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? root = Directory.Exists(registration.Directory) ? SafePath.Canonical(registration.Directory) : null;
            var services = registration.Services.Select(service =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = Path.Combine(registration.Directory, service.RelativeDirectory);
                string? final = Directory.Exists(path) ? SafePath.Canonical(path) : null;
                return new WorkspaceServiceRoot(service, root is not null && final is not null && SafePath.Contains(root, final) ? final : null);
            }).ToArray();
            roots.Add(new(registration, root, services, root is null ? "DirectoryUnavailableOrUnsupported" : services.Any(s => s.CanonicalDirectory is null) ? "ServiceDirectoryUnavailable" : "Available"));
        }
        return roots.AsReadOnly();
    }

    internal static IReadOnlyList<WorkspacePathClaim> Claims(string path, IReadOnlyList<WorkspaceRoot> roots)
    {
        string? canonical = SafePath.Canonical(path);
        if (canonical is null) return [];
        List<WorkspacePathClaim> claims = [];
        foreach (var root in roots.Where(r => r.CanonicalDirectory is not null && SafePath.Contains(r.CanonicalDirectory, canonical)))
        {
            string relative = Path.GetRelativePath(root.CanonicalDirectory!, canonical);
            if (!WorkspaceRules.IsRelativeService(relative)) continue;
            var services = root.Services.Where(s => s.CanonicalDirectory is not null && SafePath.Contains(s.CanonicalDirectory, canonical)).ToArray();
            if (services.Length == 0) claims.Add(new(root.Registration.Id, null, relative));
            else foreach (var service in services) claims.Add(new(root.Registration.Id, service.Service.Id, relative));
        }
        return claims.AsReadOnly();
    }
}
