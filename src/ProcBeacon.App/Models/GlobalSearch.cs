using ProcBeacon.Core.Models;
using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.App.Models;

public enum SearchTargetKind { Workspace, Service, Process, LocalPort, Section }
public enum SearchSection { Workspaces, Ports, Processes, System }

public sealed record SearchTarget(SearchTargetKind Kind, Guid? WorkspaceId = null, Guid? ServiceId = null,
    int? ProcessId = null, ProcessIdentity? Identity = null, DateTimeOffset? InventoryTime = null,
    int? LocalPort = null, SearchSection? Section = null);
public sealed record GlobalSearchResult(string Key, string Group, string Title, string Detail,
    string Information, SearchTarget Target, bool StartsGroup = false)
{
    public string AccessibleName => Group + ": " + Title + " · " + Detail;
}
public sealed record SearchProcess(ProcessSnapshot Process, string WorkspaceService, string Attribution, string Memory);
public sealed record GlobalSearchSource(IReadOnlyList<WorkspaceRegistration> Workspaces,
    IReadOnlyList<SearchProcess> Processes, IReadOnlyList<NetworkEndpoint> Endpoints,
    bool CatalogAvailable, bool ProcessesAvailable, bool NetworkAvailable, bool Partial, bool Previous,
    DateTimeOffset? InventoryTime, DateTimeOffset? NetworkTime, string Summary);
public sealed record GlobalSearchResponse(IReadOnlyList<GlobalSearchResult> Results, string Status);
