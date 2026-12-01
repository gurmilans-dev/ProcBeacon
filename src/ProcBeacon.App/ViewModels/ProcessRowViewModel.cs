using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.ViewModels;

public static class ProcessDisplay
{
    public static string Memory(long? bytes) => bytes is null or < 0 ? "n/d" : bytes >= 1024L * 1024 * 1024
        ? $"{bytes.Value / (1024d * 1024 * 1024):F2} GiB" : $"{bytes.Value / (1024d * 1024):F2} MiB";
}

public sealed class ProcessRowViewModel : ObservableObject
{
    private ProcessReading _reading;
    private PortAssociation _association;
    private IReadOnlyList<PortRowViewModel> _endpointRows = [];
    private IReadOnlyList<CollectionIssue> _issues = [];
    private WorkspaceProcessRow? _context;
    private RuntimeIdentification? _runtime;
    private bool _classified;

    public ProcessRowViewModel(ProcessReading reading, PortAssociation association, IReadOnlyList<CollectionIssue> issues)
    { _reading = reading; _association = association; Update(reading, association, issues); }

    public ProcessSnapshot Process => _reading.Process;
    public ProcessIdentity? Identity => Process.Identity;
    public int ProcessId => Process.ProcessId;
    public string? Name => Process.Name;
    public string NameText => Name ?? "n/d";
    public double? CpuPercent => _reading.Cpu.Percent;
    public string CpuText => CpuPercent?.ToString("F1", CultureInfo.CurrentCulture) is { } value ? value + " %" : "n/d";
    public string CpuDescription => _reading.Cpu.Description;
    public long? WorkingSetBytes => Process.WorkingSetBytes;
    public string MemoryText => ProcessDisplay.Memory(WorkingSetBytes);
    public string? ExecutablePath => Process.ExecutablePath;
    public string PathText => ExecutablePath ?? "Percorso non disponibile";
    public DateTimeOffset? CreatedAt => Process.CreatedAt;
    public string CreatedText => CreatedAt?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) ?? "n/d";
    public int? EndpointCount => _association.Available ? _association.Entries.Count : null;
    public string EndpointCountText => EndpointCount is { } count ? count.ToString(CultureInfo.CurrentCulture) + (_association.Complete ? "" : " *") : "n/d";
    public string CorrelationDescription => _association.Description;
    public IReadOnlyList<PortRowViewModel> EndpointRows => _endpointRows;
    public IReadOnlyList<CollectionIssue> Issues => _issues;
    public string Runtime => _runtime?.Runtime ?? "Non identificato";
    public string RuntimeConfidence => _runtime?.Confidence ?? "Nessuna regola corrispondente";
    public string RuntimeDetail => _runtime?.Detail ?? "Nomi e percorsi accessibili non identificano un runtime supportato. Nessuna deduzione dalle porte.";
    public string Workspace => _context?.Workspace ?? "n/d";
    public string Service => _context?.Service ?? "n/d";
    public string WorkspaceService => _context is null ? "n/d" : Workspace + (_context.Association.ServiceId.HasValue ? " / " + Service : "");
    public string Attribution => _context?.Kind ?? "n/d";
    public string EvidenceSummary => _context?.EvidenceSummary ?? "Contesto P0 non disponibile o non confrontabile con questo inventario.";
    public string ContextDetails => _context is null ? EvidenceSummary : $"{Workspace} · {Service} · {Attribution}\n{_context.Reason}\n{_context.Evidence}\n{_context.IdentityText}";
    public string IdentityText => Identity is { } id ? $"PID {id.ProcessId} · creazione {id.CreatedAt.ToLocalTime():O}" : $"PID {ProcessId} · creazione non disponibile; identità non verificabile";
    public void ApplyContext(WorkspaceProcessRow? context)
    {
        if (_context?.Identity == context?.Identity && _context?.Workspace == context?.Workspace && _context?.Service == context?.Service &&
            _context?.Kind == context?.Kind && _context?.Reason == context?.Reason && _context?.Evidence == context?.Evidence) return;
        _context = context;
        foreach (string property in new[] { nameof(Workspace), nameof(Service), nameof(WorkspaceService), nameof(Attribution), nameof(EvidenceSummary), nameof(ContextDetails) }) OnPropertyChanged(property);
    }
    public string AvailabilityText => string.Join("\n", new[]
    {
        CpuDescription,
        Identity is null ? "Creazione non accessibile: identità del processo non verificabile." : "Identità osservata: PID e istante di creazione.",
        ExecutablePath is null ? "Percorso non accessibile o non disponibile." : "Nome/percorso possono essere conservati in cache per 30 s sulla stessa identità.",
        WorkingSetBytes is null ? "Working Set non disponibile." : "Working Set: memoria fisica residente, non Private Bytes."
    }.Concat(Issues.Select(issue => $"{issue.Source} · {issue.Kind} · Win32 {issue.NativeErrorCode?.ToString() ?? "n/d"}: {issue.Message}")));

    public void Update(ProcessReading reading, PortAssociation association, IReadOnlyList<CollectionIssue> issues)
    {
        var previous = _reading;
        var oldAssociation = _association;
        _reading = reading; _association = association;
        if (!_classified || previous.Process.Name != reading.Process.Name || previous.Process.ExecutablePath != reading.Process.ExecutablePath)
        {
            _runtime = DeveloperRuntimeClassifier.Identify(reading.Process); _classified = true;
            OnPropertyChanged(nameof(Runtime)); OnPropertyChanged(nameof(RuntimeConfidence)); OnPropertyChanged(nameof(RuntimeDetail));
        }
        Changed(nameof(Name), previous.Process.Name, Name); Changed(nameof(NameText), previous.Process.Name, Name);
        Changed(nameof(CpuPercent), previous.Cpu.Percent, CpuPercent); Changed(nameof(CpuText), previous.Cpu.Percent, CpuPercent);
        Changed(nameof(CpuDescription), previous.Cpu.Description, CpuDescription);
        Changed(nameof(WorkingSetBytes), previous.Process.WorkingSetBytes, WorkingSetBytes); Changed(nameof(MemoryText), previous.Process.WorkingSetBytes, WorkingSetBytes);
        Changed(nameof(ExecutablePath), previous.Process.ExecutablePath, ExecutablePath); Changed(nameof(PathText), previous.Process.ExecutablePath, ExecutablePath);
        Changed(nameof(CreatedText), previous.Process.CreatedAt, CreatedAt);
        if (!_endpointRows.Select(row => row.Endpoint).SequenceEqual(association.Entries.Select(entry => entry.Endpoint)))
        {
            _endpointRows = association.Entries.Select(entry => new PortRowViewModel(entry)).ToArray();
            OnPropertyChanged(nameof(EndpointRows));
        }
        if (oldAssociation.Available != association.Available || oldAssociation.Complete != association.Complete || oldAssociation.Entries.Count != association.Entries.Count)
        { OnPropertyChanged(nameof(EndpointCount)); OnPropertyChanged(nameof(EndpointCountText)); }
        Changed(nameof(CorrelationDescription), oldAssociation.Description, CorrelationDescription);
        if (!_issues.SequenceEqual(issues)) { _issues = issues; OnPropertyChanged(nameof(Issues)); OnPropertyChanged(nameof(AvailabilityText)); }
        if (previous != reading) OnPropertyChanged(nameof(AvailabilityText));
    }

    private void Changed<T>(string property, T before, T after)
    { if (!EqualityComparer<T>.Default.Equals(before, after)) OnPropertyChanged(property); }
}
