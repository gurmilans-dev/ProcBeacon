using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.ViewModels;

public static class MetricText
{
    public static string State(MetricStatus status) => status switch
    {
        MetricStatus.Available => "Disponibile", MetricStatus.FirstSample => "Primo campione",
        MetricStatus.Error => "Errore", MetricStatus.Unsupported => "Non supportato",
        MetricStatus.InvalidSample => "Campione non valido", MetricStatus.Disconnected => "Disconnessa", _ => "Sconosciuto"
    };
    public static string Bytes(double bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        int unit = 0;
        while (bytes >= 1024 && unit < units.Length - 1) { bytes /= 1024; unit++; }
        return $"{bytes:N2} {units[unit]}";
    }
    public static string Rate(MetricReading reading) => reading.Status == MetricStatus.Available && reading.Value is { } value
        ? Bytes(value) + "/s" : "n/d · " + State(reading.Status);
    public static string Percent(MetricReading reading) => reading.Status == MetricStatus.Available && reading.Value is { } value
        ? $"{value:N1}%" : "n/d · " + State(reading.Status);
}

public sealed class NetworkRowViewModel(NetworkActivity activity, Action selectionChanged) : ObservableObject
{
    private NetworkActivity _activity = activity;
    private bool _selected;
    public string Id => _activity.Counters.Id;
    public string Name => _activity.Counters.Name;
    public string Description => $"{_activity.Counters.Description} · {_activity.Counters.InterfaceType} · {Id}";
    public string State => MetricText.State(_activity.ReceiveBytesPerSecond.Status);
    public string Receive => MetricText.Rate(_activity.ReceiveBytesPerSecond);
    public string Send => MetricText.Rate(_activity.SendBytesPerSecond);
    public string Totals => _activity.Counters.Status == MetricStatus.Available && _activity.Counters.ReceivedBytes is { } rx && _activity.Counters.SentBytes is { } tx
        ? $"RX {MetricText.Bytes(rx)} · TX {MetricText.Bytes(tx)}" : "n/d";
    public bool IsSelected { get => _selected; set { if (SetProperty(ref _selected, value)) selectionChanged(); } }
    public NetworkActivity Activity => _activity;
    internal void Update(NetworkActivity value) { _activity = value; OnPropertyChanged(string.Empty); }
}

/// <summary>Receives only dispatcher-validated shared snapshots. Owns no timer, worker or monitor subscription.</summary>
public sealed class PerformanceViewModel : ObservableObject
{
    public const int OverviewResource = 4;
    private PerformanceFrame? _frame;
    private string? _selectedDisk;
    private bool _applying, _choseNetwork;
    private MonitorState _state;
    private string? _error;
    private long? _timestamp;
    private bool _breakBeforeNext;
    private int _selectedResource = OverviewResource;
    private bool _isCompact, _compactOverview, _wideDetails;
    private MetricReading _receive = Missing(), _send = Missing();
    public PerformanceViewModel(IPortMonitor monitor)
    {
        RefreshCommand = new RelayCommand(monitor.Refresh);
        ToggleCommand = new RelayCommand(() => { if (_state == MonitorState.Paused) monitor.Refresh(); else monitor.Pause(); });
        OverviewMetrics =
        [
            new(this, ChartMetric.Cpu, "CPU", "Utilizzo"),
            new(this, ChartMetric.Memory, "Memoria fisica", "In uso"),
            new(this, ChartMetric.Disk, "Disco", "Lettura", "Scrittura"),
            new(this, ChartMetric.Network, "Rete", "Ricevuti (RX)", "Inviati (TX)")
        ];
    }
    public PerformanceHistory History { get; } = new();
    public ObservableCollection<string> Disks { get; } = [];
    public ObservableCollection<NetworkRowViewModel> Interfaces { get; } = [];
    public IRelayCommand RefreshCommand { get; }
    public IRelayCommand ToggleCommand { get; }
    public IReadOnlyList<OverviewMetric> OverviewMetrics { get; }
    public int SelectedResource { get => _selectedResource; set { if (value is >= 0 and <= OverviewResource && SetProperty(ref _selectedResource, value)) OnPropertyChanged(string.Empty); } }
    public bool IsOverview => SelectedResource == OverviewResource;
    public bool IsDetail => !IsOverview;
    public ChartMetric SelectedChart => IsOverview ? ChartMetric.Cpu : (ChartMetric)SelectedResource;
    public bool IsCompact { get => _isCompact; set { if (SetProperty(ref _isCompact, value)) OnPropertyChanged(nameof(ChartHeight)); } }
    public double ChartHeight => IsCompact ? 180 : 220;
    public bool CompactOverview { get => _compactOverview; set { if (SetProperty(ref _compactOverview, value)) OnPropertyChanged(nameof(OverviewChartHeight)); } }
    public double OverviewChartHeight => CompactOverview ? 64 : 144;
    public bool WideDetails { get => _wideDetails; set { if (SetProperty(ref _wideDetails, value)) OnPropertyChanged(nameof(ShowSideRanking)); } }
    public bool IsDisk => SelectedResource == 2;
    public bool IsNetwork => SelectedResource == 3;
    public bool ShowRanking => SelectedResource < 2;
    public bool ShowSideRanking => WideDetails && ShowRanking;
    public bool IsTransfer => IsDisk || IsNetwork;
    public string ResourceName => IsOverview ? "Panoramica" : OverviewMetrics[SelectedResource].Title;
    public string ResourceInstance => IsNetwork ? NetworkScope : "";
    private string NetworkScope => Interfaces.Count(r => r.IsSelected) == 1
        ? "Interfaccia: " + Interfaces.Single(r => r.IsSelected).Name : $"{Interfaces.Count(r => r.IsSelected)} interfacce selezionate";
    public string PrimaryValue => SelectedResource switch { 0 => CpuText, 1 => MemoryText, 2 => DiskRead, _ => Receive };
    public string SecondaryValue => SelectedResource switch { 2 => DiskWrite, 3 => Send, _ => "" };
    public string PrimaryLabel => SelectedResource switch { 2 => "Lettura", 3 => "Ricevuti (RX)", _ => "Utilizzo attuale" };
    public string SecondaryLabel => SelectedResource == 2 ? "Scrittura" : "Inviati (TX)";
    public string ResourceScope => SelectedResource switch
    {
        0 => "Tempo occupato · media di tutti i processori logici · 0–100%",
        1 => "Memoria fisica usata · 0–100% · non Working Set o memoria privata di un processo",
        2 => "Throughput dell'istanza selezionata · byte/s, non latenza o saturazione",
        _ => "Somma delle sole interfacce selezionate · byte/s, non traffico per processo"
    };
    public string ResourceDetail => SelectedResource switch { 0 => CpuDetail, 1 => _frame?.Sample.Memory.Detail ?? "Sorgente memoria non disponibile.", 2 => $"Istanza {SelectedDisk ?? "n/d"}. {DiskDetail}", _ => NetworkDetail };
    public string RankingTitle => SelectedResource == 1 ? "Prime cinque letture Working Set disponibili" : "Prime cinque letture CPU disponibili";
    public string SampleQuality => _frame is null ? "Nessun campione" : HasIssues ? $"{Issues.Count} segnalazioni risorse" : "Disponibilità indicata per metrica";
    public string? SelectedDisk
    {
        get => _selectedDisk;
        set { if (SetProperty(ref _selectedDisk, value) && !_applying) { History.ResetScope(true); RaiseValues(); } }
    }
    private DiskActivity? Disk => _frame?.Disks.FirstOrDefault(disk => disk.Instance == SelectedDisk)
        ?? _frame?.Disks.FirstOrDefault(disk => disk.Instance == "PhysicalDisk");
    private static MetricReading Missing() => MetricReading.Missing(MetricStatus.Unknown, "Sorgente non disponibile.");
    public string CpuText => MetricText.Percent(_frame?.Cpu ?? Missing());
    public string CpuDetail => _frame?.Cpu.Detail ?? "In attesa del primo campione.";
    public string MemoryText => MetricText.Percent(_frame?.Sample.Memory.UsedPercent ?? Missing());
    public string MemoryDetail => _frame?.Sample.Memory is { UsedBytes: { } used, TotalBytes: { } total, AvailableBytes: { } available }
        ? $"Usata {MetricText.Bytes(used)} · disponibile {MetricText.Bytes(available)} · totale {MetricText.Bytes(total)}"
        : "n/d · " + MetricText.State(_frame?.Sample.Memory.Status ?? MetricStatus.Unknown);
    public string DiskRead => MetricText.Rate(Disk?.ReadBytesPerSecond ?? Missing());
    public string DiskWrite => MetricText.Rate(Disk?.WriteBytesPerSecond ?? Missing());
    public string DiskBusy => "Attività: " + MetricText.Percent(Disk?.BusyPercent ?? Missing());
    public string DiskDetail => $"Lettura: {Disk?.ReadBytesPerSecond.Detail} Scrittura: {Disk?.WriteBytesPerSecond.Detail} Attività: {Disk?.BusyPercent.Detail}";
    public string Receive => MetricText.Rate(_receive);
    public string Send => MetricText.Rate(_send);
    public string NetworkDetail => $"{Interfaces.Count(row => row.IsSelected)} interfacce selezionate. RX: {_receive.Detail} TX: {_send.Detail}";
    public string Hardware => _frame is null ? "Hardware: n/d" :
        $"{_frame.Sample.Hardware.ProcessorName ?? "CPU n/d"} · {_frame.Sample.Hardware.LogicalProcessors?.ToString() ?? "n/d"} processori logici\n{_frame.Sample.Hardware.OperatingSystem} · {_frame.Sample.Hardware.Architecture}";
    public IReadOnlyList<CollectionIssue> Issues => _frame?.Sample.Issues ?? Array.Empty<CollectionIssue>();
    public bool HasIssues => Issues.Count > 0;
    public bool HasError => _error is not null;
    public string ToggleText => _state == MonitorState.Paused ? "Riprendi" : "Sospendi";
    private string RetainedData => _frame is null ? "nessun campione" : "dati precedenti";
    public string Status => _error is not null ? $"Errore · {RetainedData}: {_error}" : _state == MonitorState.Paused
        ? $"Sospeso · {RetainedData}" : _state == MonitorState.Stopped ? $"Monitor arrestato · {RetainedData}" : _state == MonitorState.Scanning ? "Raccolta in corso…" : "Automatico · circa 1 s";
    public string Updated => _frame is null ? "Nessun campione" : $"Campione {_frame.Sample.CapturedAt.ToLocalTime():HH:mm:ss}";

    internal void Apply(MonitorUpdate update)
    {
        _state = update.State;
        if (update.State is MonitorState.Paused or MonitorState.Error or MonitorState.Stopped) _breakBeforeNext = true;
        if (update.State == MonitorState.Error) _error = update.Error ?? "Raccolta non riuscita";
        if (update.Snapshot?.Performance is { } frame && (_timestamp is null || frame.Sample.Timestamp > _timestamp))
        {
            _frame = frame; _timestamp = frame.Sample.Timestamp; _error = null;
            _applying = true;
            try
            {
                var diskNames = frame.Disks.Select(disk => disk.Instance).Where(name => name != "PhysicalDisk").Distinct().ToArray();
                foreach (var name in diskNames) if (!Disks.Contains(name)) Disks.Add(name);
                foreach (var name in Disks.Where(name => name != SelectedDisk && !diskNames.Contains(name)).ToArray()) Disks.Remove(name);
                if (SelectedDisk is null && diskNames.Length > 0) SelectedDisk = diskNames.FirstOrDefault(name => name != "_Total") ?? diskNames[0];
                var seen = frame.Network.Select(row => row.Counters.Id).ToHashSet(StringComparer.Ordinal);
                foreach (var old in Interfaces.Where(row => !seen.Contains(row.Id)).ToArray())
                {
                    if (!old.IsSelected) Interfaces.Remove(old);
                    else
                    {
                        var missing = MetricReading.Missing(frame.Sample.NetworkStatus == MetricStatus.Available ? MetricStatus.Unknown : frame.Sample.NetworkStatus, "Interfaccia selezionata assente dalla raccolta.");
                        old.Update(new(old.Activity.Counters with { Status = missing.Status, ReceivedBytes = null, SentBytes = null }, missing, missing));
                    }
                }
                foreach (var activity in frame.Network)
                {
                    var row = Interfaces.FirstOrDefault(row => row.Id == activity.Counters.Id);
                    if (row is null) { row = new(activity, SelectionChanged); Interfaces.Add(row); }
                    else row.Update(activity);
                }
                if (!_choseNetwork && Interfaces.FirstOrDefault(row => row.Activity.Counters.DefaultCandidate) is { } candidate)
                { candidate.IsSelected = true; _choseNetwork = true; }
            }
            finally { _applying = false; }
            CalculateNetwork();
            History.Add(new(frame.Sample.Timestamp, frame.Sample.CapturedAt, frame.Cpu.Value, frame.Sample.Memory.UsedPercent.Value,
                Disk?.ReadBytesPerSecond.Value, Disk?.WriteBytesPerSecond.Value, _receive.Value, _send.Value, _breakBeforeNext));
            _breakBeforeNext = false;
            RaiseValues();
            return;
        }
        OnPropertyChanged(string.Empty);
    }
    private void SelectionChanged()
    {
        if (_applying) return;
        _choseNetwork = true;
        History.ResetScope(false); CalculateNetwork(); RaiseValues();
    }
    private void CalculateNetwork()
    {
        var selected = Interfaces.Where(row => row.IsSelected).ToArray();
        _receive = SystemPerformanceSampler.Sum(selected.Select(row => row.Activity.ReceiveBytesPerSecond), "Somma RX delle sole interfacce selezionate, byte/s.");
        _send = SystemPerformanceSampler.Sum(selected.Select(row => row.Activity.SendBytesPerSecond), "Somma TX delle sole interfacce selezionate, byte/s.");
    }
    private void RaiseValues()
    {
        OnPropertyChanged(string.Empty);
        foreach (var metric in OverviewMetrics) metric.Refresh();
    }

    public sealed class OverviewMetric(
        PerformanceViewModel owner, ChartMetric metric, string title, string primaryLabel, string secondaryLabel = "") : ObservableObject
    {
        public ChartMetric Metric => metric;
        public string Title => title;
        public string PrimaryLabel => primaryLabel;
        public string SecondaryLabel => secondaryLabel;
        public bool HasSecondary => secondaryLabel.Length > 0;
        public string PrimaryValue => Format(Primary);
        public string SecondaryValue => Format(Secondary);
        public string PrimaryStatus => Status(Primary);
        public string SecondaryStatus => Status(Secondary);
        public string Scope => metric switch
        {
            ChartMetric.Cpu => "Media dei processori logici",
            ChartMetric.Memory => owner.MemoryDetail,
            ChartMetric.Disk => $"Istanza: {owner.SelectedDisk ?? owner.Disk?.Instance ?? "n/d"}",
            _ => owner.NetworkScope
        };

        private MetricReading Primary => metric switch
        {
            ChartMetric.Cpu => owner._frame?.Cpu ?? Missing(),
            ChartMetric.Memory => owner._frame?.Sample.Memory.UsedPercent ?? Missing(),
            ChartMetric.Disk => owner.Disk?.ReadBytesPerSecond ?? Missing(),
            _ => owner._receive
        };
        private MetricReading Secondary => metric == ChartMetric.Disk ? owner.Disk?.WriteBytesPerSecond ?? Missing() : owner._send;
        private string Format(MetricReading reading) => reading.Status == MetricStatus.Available && reading.Value is not null
            ? HasSecondary ? MetricText.Rate(reading) : MetricText.Percent(reading)
            : "n/d";
        private static string Status(MetricReading reading) => reading.Status == MetricStatus.Available && reading.Value is not null
            ? "" : MetricText.State(reading.Status);
        internal void Refresh() => OnPropertyChanged(string.Empty);
    }
}
