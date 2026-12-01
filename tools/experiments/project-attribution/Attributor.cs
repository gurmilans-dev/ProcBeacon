using System.Text.Json;

namespace ProcBeacon.AttributionExperiment;

internal static class Attributor
{
    internal static Attribution Evaluate(ContextObservation observation, IReadOnlyList<ProjectRoot> roots,
        ManualBinding? manual = null, IReadOnlyList<string>? contradictoryDirectClaims = null)
    {
        if (observation.Expected is not { ProcessId: > 0 } identity || !observation.NativeStable)
            return Unknown("NativeIdentityUnavailableOrChanged");
        if (manual is not null && manual.Identity == identity)
        {
            var registered = roots.SingleOrDefault(r => r.Id == manual.Project);
            if (registered is null || manual.Service is not null && !registered.Services.Any(s => s.Id == manual.Service)) return Unknown("ManualRegistrationInvalid");
            return new(AttributionState.Confirmed, "ExplicitAssociationForValidatedIncarnation", manual.Project, manual.Service,
                [new("User", "ManualForExactIncarnation", manual.Project, manual.Service)]);
        }
        if (!observation.Trusted) return Unknown(observation.Status);
        if (observation.Entry.Status != "AbsoluteEntry") return Unknown(observation.Entry.Status);
        if (observation.Entry.AbsolutePath is not { } entry) return Unknown(observation.Entry.Status);
        string? canonical = SafePath.Canonical(entry);
        if (canonical is null) return Unknown("EntryPathNotValidated");
        var candidates = roots.Select(r => (Root: r, Canonical: SafePath.Canonical(r.Directory)))
            .Where(r => r.Canonical is not null && SafePath.Contains(r.Canonical, canonical)).ToArray();
        if (candidates.Length != 1) return Unknown(candidates.Length == 0 ? "NoRegisteredRoot" : "AmbiguousRegisteredRoots");
        var project = candidates[0];
        if (contradictoryDirectClaims?.Any(id => id != project.Root.Id) == true) return Unknown("ContradictoryDirectEvidence");
        var services = project.Root.Services.Select(s => (Service: s, Canonical: SafePath.Canonical(s.Directory)))
            .Where(s => s.Canonical is not null && SafePath.Contains(s.Canonical, canonical)).ToArray();
        // Multiple equal service scopes remain unresolved instead of taking the first one.
        string? service = services.Length == 1 ? services[0].Service.Id : null;
        string relative = Path.GetRelativePath(project.Canonical!, canonical);
        List<Evidence> evidence = [new("Identity", observation.ExactWmiIdentity ? "ExactNativeAndWmiCreation" : "WmiUtcMicrosecondCompatibilityInformationalOnly"),
            new("RegisteredRoot", "RootContainsEntry", project.Root.Id), new("NodeEntry", "ValidatedEntry", project.Root.Id, service, relative)];
        if (service is not null) evidence.Add(new("ServiceRoot", "ServiceContainsEntry", project.Root.Id, service));
        if (HasManifestName(project.Canonical!)) evidence.Add(new("Manifest", "NamePresentNotOwnershipProof", project.Root.Id));
        if (observation.Parent?.Status == "TemporalParentObserved") evidence.Add(new("Parent", "TemporalOnlyNotProjectProof"));
        return new(AttributionState.Inferred, service is null ? "RegisteredWorkspaceOnly" : "RegisteredProjectAndService", project.Root.Id, service, evidence);
    }
    private static bool HasManifestName(string root)
    {
        try
        {
            string file = Path.Combine(root, "package.json");
            if (SafePath.Canonical(file) is null || new FileInfo(file).Length > 262144) return false;
            using var stream = File.OpenRead(file);
            using var json = JsonDocument.Parse(stream, new() { MaxDepth = 32 });
            return json.RootElement.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return false; }
    }
    private static Attribution Unknown(string reason) => new(AttributionState.Unknown, reason, null, null, []);
}
