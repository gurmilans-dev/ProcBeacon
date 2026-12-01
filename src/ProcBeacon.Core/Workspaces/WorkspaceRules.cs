namespace ProcBeacon.Core.Workspaces;

public static class WorkspaceRules
{
    public const int MaximumWorkspaces = 32, MaximumServices = 32;
    public static bool IsLocalDirectory(string? path) => path is { Length: > 3 and <= 1024 } &&
        char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' &&
        !path[2..].Contains(':') && !path.Any(char.IsControl) && !path.Contains('"') &&
        !path.Contains('/') && !path.Contains('*') && !path.Contains('?') &&
        !path[3..].Split('\\').Any(p => p is "." or ".." || p.EndsWith('.') || p.EndsWith(' '));
    public static bool IsRelativeService(string? path) => path is { Length: > 0 and <= 512 } &&
        !path.Any(char.IsControl) && !path.Contains(':') && !path.Contains('/') && !path.Contains('"') &&
        !path.Contains('*') && !path.Contains('?') && path.Split('\\').All(p => p.Length > 0 && p is not ("." or "..") && !p.EndsWith('.') && !p.EndsWith(' '));
    private static bool Label(string? name) => name is { Length: > 0 and <= 100 } && name == name.Trim() && !name.Any(char.IsControl);

    public static string? Validate(WorkspaceConfiguration configuration)
    {
        if (configuration.SchemaVersion != WorkspaceConfiguration.CurrentSchema) return "Schema non supportato.";
        if (configuration.Workspaces is null || configuration.Workspaces.Count > MaximumWorkspaces) return "Sono consentiti al massimo 32 workspace.";
        var ids = new HashSet<Guid>(); var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var workspace in configuration.Workspaces)
        {
            if (workspace is null || workspace.Id == Guid.Empty || !ids.Add(workspace.Id) || !Label(workspace.Name) || !IsLocalDirectory(workspace.Directory))
                return "Nome, identità o directory del workspace non validi. Usa una cartella locale assoluta, diversa dalla radice del disco.";
            string directoryKey = workspace.Directory.TrimEnd('\\');
            while (directoryKey.Contains("\\\\", StringComparison.Ordinal)) directoryKey = directoryKey.Replace("\\\\", "\\", StringComparison.Ordinal);
            if (!paths.Add(directoryKey)) return "Questa directory è già registrata.";
            if (workspace.Services is null || workspace.Services.Count > MaximumServices) return "Sono consentiti al massimo 32 servizi per workspace.";
            var services = new HashSet<Guid>(); var scopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var service in workspace.Services)
                if (service is null || service.Id == Guid.Empty || !services.Add(service.Id) || !Label(service.Name) || !IsRelativeService(service.RelativeDirectory) || !scopes.Add(service.RelativeDirectory))
                    return "Servizio non valido o duplicato. Usa nome e cartella relativa senza '..'.";
        }
        return null;
    }

    public static WorkspaceAssociation Attribute(WorkspaceProcessContext context, WorkspaceConfiguration config,
        ManualWorkspaceAssociation? manual = null)
    {
        WorkspaceAssociation Unknown(string reason, IReadOnlyList<Guid>? candidates = null) => new(WorkspaceAssociationKind.Unknown, null, null, reason, candidates ?? [], []);
        if (manual is not null && manual.Identity == context.Identity)
        {
            var workspace = config.Workspaces.FirstOrDefault(w => w.Id == manual.WorkspaceId);
            if (workspace is null || manual.ServiceId is { } service && !workspace.Services.Any(s => s.Id == service)) return Unknown("RegistrationChanged");
            return new(WorkspaceAssociationKind.Explicit, workspace.Id, manual.ServiceId, "ExplicitForThisIncarnation", [],
                [new("UserAssociationNotOwnership"), new(context.Status is WorkspaceContextStatus.Contradictory or WorkspaceContextStatus.Collision ||
                    context.Claims.Any(c => c.WorkspaceId != manual.WorkspaceId) ? "ConflictingContext" : "ExactSessionIdentity")]);
        }
        if (context.Status != WorkspaceContextStatus.Available) return Unknown(context.Reason);
        if (context.TimestampComparison is not ("Exact" or "SameUtcMicrosecond")) return Unknown("IdentityUnverifiable");
        var candidates = context.Claims.Select(c => c.WorkspaceId).Distinct().ToArray();
        if (candidates.Length != 1) return Unknown(candidates.Length == 0 ? "NoRegisteredRoot" : "AmbiguousRoots", candidates);
        var registration = config.Workspaces.SingleOrDefault(w => w.Id == candidates[0]);
        if (registration is null) return Unknown("RegistrationChanged");
        var claims = context.Claims.Where(c => c.WorkspaceId == registration.Id).ToArray();
        if (claims.Any(c => !WorkspaceRules.IsRelativeService(c.RelativeEntry))) return Unknown("UnsafeEvidence");
        var services = claims.Select(c => c.ServiceId).Distinct().ToArray();
        Guid? selected = services.Length == 1 ? services[0] : null;
        if (selected is { } serviceId && !registration.Services.Any(s => s.Id == serviceId)) return Unknown("RegistrationChanged");
        return new(WorkspaceAssociationKind.Inferred, registration.Id, selected,
            selected.HasValue ? "RegisteredServiceEntry" : services.Length > 1 ? "WorkspaceKnownServiceAmbiguous" : "WorkspaceOnly", [],
            [new("RegisteredRootContainsEntry", claims[0].RelativeEntry), new(context.TimestampComparison == "Exact" ? "ExactWmiTimestampInformationalOnly" : "MicrosecondCompatibilityInformationalOnly")]);
    }
}
