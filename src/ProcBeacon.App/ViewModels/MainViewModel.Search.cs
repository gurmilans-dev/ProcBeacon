using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Diagnostics;
using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.App.ViewModels;

public sealed partial class MainViewModel
{
    private int? _localPortFilter;
    private SearchBookmark? _searchBack;
    private sealed record SearchBookmark(string Label, Func<string?> Restore);
    public GlobalSearchViewModel GlobalSearch { get; private set; } = null!;
    public IRelayCommand SearchBackCommand { get; private set; } = null!;
    public bool HasSearchBack => _searchBack is not null;
    public string SearchBackLabel => "Torna a " + (_searchBack?.Label ?? "contesto precedente") + " (Alt+Sinistra)";
    public event Action? SearchBackRestored;

    private void InitializeSearch(IGlobalSearchService service)
    {
        GlobalSearch = new(service, CaptureSearchSource, NavigateSearchResult, _dispatcher);
        SearchBackCommand = new RelayCommand(() =>
        {
            var bookmark = _searchBack; _searchBack = null; RaiseSearchBack();
            string? failure = bookmark?.Restore();
            if (failure is null) SearchBackRestored?.Invoke();
            else { GlobalSearch.Open(); GlobalSearch.ReportUnavailable(failure); }
        }, () => _searchBack is not null && !_stopped);
        // Runs after the existing P1/Processes presentation joins, on the same dispatcher.
        Workspaces.ProjectionApplied += _ => GlobalSearch.RefreshSource();
    }
    private void RaiseSearchBack()
    { OnPropertyChanged(nameof(HasSearchBack)); OnPropertyChanged(nameof(SearchBackLabel)); SearchBackCommand.NotifyCanExecuteChanged(); }

    private GlobalSearchSource CaptureSearchSource()
    {
        var registrations = Workspaces.AssociationTargets;
        bool catalogAvailable = Workspaces.CanEdit || registrations.Count > 0;
        bool processesAvailable = Processes.InventoryCapturedAt is not null && !Processes.HasError;
        bool networkAvailable = _snapshot is not null && !HasError;
        var processes = Processes.ObservedProcesses.Take(GlobalSearchService.ProcessLimit + 1)
            .Select(row => new SearchProcess(row.Process, row.WorkspaceService, row.Attribution, row.MemoryText)).ToArray();
        return new(registrations.ToArray(), processes, _snapshot?.Entries.Take(GlobalSearchService.EndpointLimit + 1).Select(e => e.Endpoint).ToArray() ?? [],
            catalogAvailable, processesAvailable, networkAvailable, IsPartial || Processes.IsPartial || !catalogAvailable,
            IsPaused || _state == MonitorState.Stopped, Processes.InventoryCapturedAt, _snapshot?.CapturedAt,
            $"{Processes.QualitySummary} · Rete: {StatusText}, {LastUpdatedText}" + (!catalogAvailable ? " · Catalogo non disponibile" : ""));
    }

    private string? NavigateSearchResult(GlobalSearchResult result)
    {
        if (_stopped) return "Applicazione in arresto: nessuna navigazione.";
        var target = result.Target;
        WorkspaceCatalogRow? workspace = null;
        if (target.Kind is SearchTargetKind.Workspace or SearchTargetKind.Service)
        {
            workspace = Workspaces.Catalog.FirstOrDefault(w => w.Id == target.WorkspaceId);
            if (workspace is null || target.Kind == SearchTargetKind.Service && !workspace.Registration.Services.Any(s => s.Id == target.ServiceId))
                return "Workspace o servizio non più disponibile nel catalogo. Nessuna destinazione sostituita.";
        }
        if (target.Kind == SearchTargetKind.Process)
        {
            if (Processes.HasError || target.ProcessId is not { } pid || !Processes.ObservedProcesses.Any(r => r.ProcessId == pid &&
                (target.Identity is { } identity ? r.Identity == identity : r.Identity is null && target.InventoryTime == Processes.InventoryCapturedAt)))
                return "Processo non più disponibile o identità cambiata. Nessuna selezione dal solo PID.";
        }
        if (target.Kind == SearchTargetKind.LocalPort && target.LocalPort is not (>= 1 and <= 65535)) return "Porta locale non valida.";
        if (target.Kind == SearchTargetKind.Section && (target.Section is null || !Enum.IsDefined(target.Section.Value))) return "Sezione non disponibile.";
        var bookmark = CaptureSearchBookmark();
        switch (target.Kind)
        {
            case SearchTargetKind.Workspace:
            case SearchTargetKind.Service:
                Workspaces.SelectedTab = 0; Workspaces.ShowAllCommand.Execute(null); Workspaces.NodeOnly = false;
                Workspaces.SelectedProcess = null; Workspaces.SelectedWorkspace = workspace; Workspaces.SelectedServiceFilter = target.ServiceId;
                Workspaces.CatalogExpanded = true; Workspaces.DetailsExpanded = false; ActivePage = 5; break;
            case SearchTargetKind.Process:
                NavigateProcess(target.ProcessId!.Value, target.Identity); break;
            case SearchTargetKind.LocalPort:
                ClearFiltersCommand.Execute(null); SearchText = "port:" + target.LocalPort!.Value.ToString(CultureInfo.InvariantCulture);
                _localPortFilter = target.LocalPort; NavigationNotice = $"Porta locale esatta: {target.LocalPort} · filtro contestuale";
                RefreshFilter(); SelectedRow = null; InspectLocalPort(target.LocalPort.Value); PortDiagnostics.Selected = null;
                // Start from the full result table; an unselected candidate has no inspector details.
                PortsInspectorOpen = false; break;
            case SearchTargetKind.Section:
                switch (target.Section)
                {
                    case SearchSection.Workspaces: ShowWorkspacesCommand.Execute(null); break;
                    case SearchSection.Ports: ShowPortsCommand.Execute(null); break;
                    case SearchSection.Processes: ShowProcessesCommand.Execute(null); break;
                    case SearchSection.System: ShowPerformanceCommand.Execute(null); break;
                }
                break;
            default: return "Destinazione non disponibile.";
        }
        _searchBack = bookmark; RaiseSearchBack(); return null;
    }

    private SearchBookmark CaptureSearchBookmark()
    {
        int page = ActivePage;
        if (page == 0)
        {
            string query = SearchText, notice = NavigationNotice; var protocol = SelectedProtocol; var family = SelectedFamily;
            var identity = _identityFilter; int? local = _localPortFilter; var snapshotAt = _snapshot?.CapturedAt;
            var key = SelectedRow is { } selected ? DiagnosticEndpointKey.From(new(selected.Endpoint, selected.ObservedProcess)) : (DiagnosticEndpointKey?)null;
            bool inspector = PortsInspectorOpen; int tab = PortsInspectorTab; var restoreDiagnostics = CaptureDiagnosticScope();
            return new("Ports", () =>
            {
                SearchText = query; SelectedProtocol = protocol; SelectedFamily = family; _identityFilter = identity; _localPortFilter = local;
                NavigationNotice = notice; RefreshFilter(); restoreDiagnostics();
                SelectedRow = key is { } k && (k.Identity is not null || snapshotAt == _snapshot?.CapturedAt) ? _rows.FirstOrDefault(r => Matches(r) && MatchesKey(r, k)) : null;
                PortsInspectorTab = tab; PortsInspectorOpen = inspector; ActivePage = 0; return null;
            });
        }
        if (page == 1)
        {
            string query = Processes.SearchText, runtime = Processes.RuntimeFilter, notice = Processes.Notice;
            var identity = Processes.SelectedRow?.Identity; bool details = Processes.DetailsExpanded; int tab = Processes.InspectorTab;
            return new("Processes", () =>
            {
                Processes.SearchText = query; Processes.RuntimeFilter = runtime;
                Processes.SelectedRow = identity is { } id ? Processes.ObservedProcesses.FirstOrDefault(r => r.Identity == id && ProcessManagerViewModel.Matches(r, query) && (runtime == "Tutti" || r.Runtime == runtime)) : null;
                Processes.Notice = identity is not null && Processes.SelectedRow is null ? "Processo di provenienza non più presente: selezione non ripristinata." : notice;
                Processes.InspectorTab = tab; Processes.DetailsExpanded = details; ActivePage = 1; return null;
            });
        }
        if (page == 5)
        {
            var workspaceId = Workspaces.SelectedWorkspace?.Id; var service = Workspaces.SelectedServiceFilter; int tab = Workspaces.SelectedTab;
            string query = Workspaces.SearchText; bool node = Workspaces.NodeOnly, unknown = Workspaces.IsUnknownScope, details = Workspaces.DetailsExpanded, catalog = Workspaces.CatalogExpanded;
            var process = Workspaces.SelectedProcess?.Identity; var task = Workspaces.Sessions.SelectedTask?.Id; var session = Workspaces.Sessions.SelectedSession?.SessionId;
            return new("Workspaces", () =>
            {
                var workspace = Workspaces.Catalog.FirstOrDefault(w => w.Id == workspaceId);
                if (workspaceId is not null && (workspace is null || service is not null && !workspace.Registration.Services.Any(s => s.Id == service)))
                    return "Il workspace o servizio di provenienza è stato rimosso. Scegli una destinazione disponibile.";
                (unknown ? Workspaces.ShowUnknownCommand : Workspaces.ShowAllCommand).Execute(null); Workspaces.SelectedWorkspace = workspace; Workspaces.SelectedServiceFilter = service;
                Workspaces.SearchText = query; Workspaces.NodeOnly = node;
                Workspaces.SelectedProcess = process is { } id ? Workspaces.Processes.Cast<WorkspaceProcessRow>().FirstOrDefault(r => r.Identity == id) : null;
                Workspaces.Sessions.SelectedTask = Workspaces.Sessions.Tasks.FirstOrDefault(r => r.Id == task);
                Workspaces.Sessions.SelectedSession = Workspaces.Sessions.Sessions.FirstOrDefault(r => r.SessionId == session);
                Workspaces.SelectedTab = tab; Workspaces.DetailsExpanded = details; Workspaces.CatalogExpanded = catalog; ActivePage = 5; return null;
            });
        }
        int resource = Performance.SelectedResource;
        return new(AreaTitle, () => { if (page == 2) Performance.SelectedResource = resource; ActivePage = page; return null; });
    }
    private Action CaptureDiagnosticScope()
    {
        string query = PortDiagnostics.Query, address = PortDiagnostics.AddressFilter; var protocol = PortDiagnostics.Protocol;
        var key = PortDiagnostics.Selected is { } selected ? DiagnosticEndpointKey.From(selected.Entry) : (DiagnosticEndpointKey?)null;
        var snapshotAt = PortDiagnostics.Selected?.SnapshotAt;
        return () =>
        {
            PortDiagnostics.Query = query; PortDiagnostics.AddressFilter = address; PortDiagnostics.Protocol = protocol;
            PortDiagnostics.Selected = key is { } k ? PortDiagnostics.Endpoints.FirstOrDefault(r => DiagnosticEndpointKey.From(r.Entry) == k && (k.Identity is not null || r.SnapshotAt == snapshotAt)) : null;
        };
    }
}
