using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.ViewModels;

public sealed record ResourceProcess(ProcessReading Reading)
{
    public ProcessSnapshot Process => Reading.Process;
    public string Name => Process.Name ?? "n/d";
    public int Pid => Process.ProcessId;
    public string Cpu => Reading.Cpu.Percent is { } cpu ? $"{cpu:N1}%" : "n/d";
    public string Memory => ProcessDisplay.Memory(Process.WorkingSetBytes);
}

/// <summary>Projection of the shared snapshots; no collector, event subscription or scheduler.</summary>
public sealed class SystemSummaryViewModel : ObservableObject
{
    private PortSnapshot? _snapshot;
    private MonitorState _state;
    private string? _error;
    public SystemSummaryViewModel(PerformanceViewModel resources, Action<ProcessSnapshot> showProcess)
    {
        Resources = resources;
        OpenProcessCommand = new RelayCommand<ResourceProcess>(row => { if (row is not null) showProcess(row.Process); });
    }
    public PerformanceViewModel Resources { get; }
    public IRelayCommand<ResourceProcess> OpenProcessCommand { get; }
    public IReadOnlyList<ResourceProcess> TopCpu { get; private set; } = [];
    public IReadOnlyList<ResourceProcess> TopMemory { get; private set; } = [];
    public string ProcessCount => _snapshot?.Processes is { Error: null } inventory ? $"{inventory.Entries.Count:N0}" + (inventory.IsComplete ? "" : " osservati · parziale") : "n/d";
    public string EndpointCount => _snapshot is { NetworkError: null } snapshot
        ? $"TCP {snapshot.Entries.Count(row => row.Endpoint.Protocol == TransportProtocol.Tcp):N0} · UDP {snapshot.Entries.Count(row => row.Endpoint.Protocol == TransportProtocol.Udp):N0}" + (snapshot.EndpointsComplete ? "" : " · parziale") : "n/d";
    public string Status => _error is not null ? "Errore · ultimi dati: " + _error : _state == MonitorState.Paused ? "Sospeso · ultimi dati"
        : _state == MonitorState.Stopped ? "Monitor arrestato" : _state == MonitorState.Scanning ? "Raccolta condivisa in corso…" : "Monitor condiviso attivo · risorse circa 1 s, inventario circa 2 s";
    public string InventoryTime => _snapshot is null ? "Nessun inventario" : $"Inventario {_snapshot.CompletedAt.ToLocalTime():HH:mm:ss} · dati non atomici";
    public string IssuesText => _snapshot is null ? "In attesa dei dati Windows." : string.Join("\n",
        _snapshot.Issues.Concat(_snapshot.Processes?.Issues ?? []).Concat(Resources.Issues).Distinct()
            .Select(issue => $"{issue.Source} · {issue.Kind}: {issue.Message}").DefaultIfEmpty("Nessuna segnalazione di raccolta. Valori n/d e limiti delle singole metriche restano espliciti."));
    public string RankingNote => _snapshot?.Processes is not { Error: null } ? "Classifiche non disponibili: inventario processi assente o fallito."
        : "Prime 5 fra le letture disponibili. CPU n/d e Working Set non leggibili sono esclusi; non è una classifica completa dei processi non accessibili.";

    internal void Apply(MonitorUpdate update)
    {
        _state = update.State;
        if (update.Snapshot is { } snapshot)
        {
            _snapshot = snapshot; _error = snapshot.NetworkError ?? snapshot.Processes?.Error;
            var readings = snapshot.Processes is { Error: null } inventory ? inventory.Entries : [];
            TopCpu = readings.Where(row => row.Cpu.Percent is { } cpu && double.IsFinite(cpu) && cpu is >= 0 and <= 100)
                .OrderByDescending(row => row.Cpu.Percent).ThenBy(row => row.Process.ProcessId).Take(5).Select(row => new ResourceProcess(row)).ToArray();
            TopMemory = readings.Where(row => row.Process.WorkingSetBytes is >= 0).OrderByDescending(row => row.Process.WorkingSetBytes)
                .ThenBy(row => row.Process.ProcessId).Take(5).Select(row => new ResourceProcess(row)).ToArray();
        }
        else if (update.State == MonitorState.Error) _error = update.Error ?? "Raccolta non riuscita; dati precedenti.";
        OnPropertyChanged(string.Empty);
    }
}
