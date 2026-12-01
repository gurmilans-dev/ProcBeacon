using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using ProcBeacon.Core.Collectors;
using ProcBeacon.Core.Models;
using ProcBeacon.Windows.Interop;

namespace ProcBeacon.Windows.Collectors;

public sealed class WindowsSystemPerformanceCollector : ISystemPerformanceCollector, IDisposable
{
    private readonly object _gate = new();
    private PdhResourceQuery? _pdh;
    private SystemHardware? _hardware;
    private IReadOnlyList<CollectionIssue> _hardwareIssues = [];
    private bool _disposed;

    public Task<SystemPerformanceSample> CollectAsync(CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            List<CollectionIssue> issues = [];
            MetricReading cpu;
            IReadOnlyList<DiskActivity> disks;
            try
            {
                _pdh ??= new PdhResourceQuery();
                (cpu, disks) = _pdh.Read(issues, cancellationToken);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                var status = Record(error, "Performance.PDH", issues);
                cpu = MetricReading.Missing(status, error.Message);
                disks = [new("PhysicalDisk", cpu, cpu, cpu)];
            }
            cancellationToken.ThrowIfCancellationRequested();
            var memory = ReadMemory(issues);
            var (network, networkStatus) = ReadNetwork(issues, cancellationToken);
            if (_hardware is null)
            {
                var hardwareIssues = new List<CollectionIssue>();
                _hardware = ReadHardware(hardwareIssues);
                _hardwareIssues = hardwareIssues.AsReadOnly();
            }
            issues.AddRange(_hardwareIssues);
            cancellationToken.ThrowIfCancellationRequested();
            return new SystemPerformanceSample(DateTimeOffset.UtcNow, Stopwatch.GetTimestamp(), cpu, memory,
                disks, network, _hardware, issues, networkStatus);
        }
    }, cancellationToken);

    private static PhysicalMemory ReadMemory(List<CollectionIssue> issues)
    {
        var memory = new PerformanceNative.MemoryStatus { Length = (uint)Marshal.SizeOf<PerformanceNative.MemoryStatus>() };
        if (!PerformanceNative.GlobalMemoryStatusEx(ref memory))
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            var status = Record(error, "Performance.PhysicalMemory", issues);
            return new(null, null, status, error.Message);
        }
        if (memory.TotalPhysical == 0 || memory.AvailablePhysical > memory.TotalPhysical)
        {
            const string message = "GlobalMemoryStatusEx: memoria fisica incoerente.";
            issues.Add(new("Performance.PhysicalMemory", CollectionIssueKind.InvalidData, message));
            return new(null, null, MetricStatus.InvalidSample, message);
        }
        return new(memory.TotalPhysical, memory.AvailablePhysical, MetricStatus.Available,
            "GlobalMemoryStatusEx: memoria fisica visibile a Windows; utilizzata = totale − disponibile, non commit o Working Set.");
    }

    private static (IReadOnlyList<NetworkCounters>, MetricStatus) ReadNetwork(List<CollectionIssue> issues, CancellationToken token)
    {
        var rows = new List<NetworkCounters>();
        NetworkInterface[] adapters;
        try { adapters = NetworkInterface.GetAllNetworkInterfaces(); }
        catch (Exception error) { return (rows, Record(error, "Performance.Network.Enumerate", issues)); }
        foreach (var adapter in adapters)
        {
            token.ThrowIfCancellationRequested();
            string id = adapter.Id;
            try
            {
                bool up = adapter.OperationalStatus == OperationalStatus.Up;
                bool candidate = up && adapter.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211;
                if (!up)
                {
                    rows.Add(new(id, adapter.Name, adapter.Description, adapter.NetworkInterfaceType.ToString(), false, false,
                        null, null, Stopwatch.GetTimestamp(), MetricStatus.Disconnected, $"Stato Windows: {adapter.OperationalStatus}; throughput non misurato."));
                    continue;
                }
                var counters = adapter.GetIPStatistics();
                long received = counters.BytesReceived, sent = counters.BytesSent;
                if (received < 0 || sent < 0) throw new InvalidDataException("Contatore interfaccia non rappresentabile o non valido.");
                rows.Add(new(id, adapter.Name, adapter.Description, adapter.NetworkInterfaceType.ToString(), true, candidate,
                    (ulong)received, (ulong)sent, Stopwatch.GetTimestamp(), MetricStatus.Available,
                    "Contatori cumulativi dell'interfaccia Windows (GetIPStatistics); tipo Ethernet non garantisce un adattatore fisico."));
            }
            catch (Exception error)
            {
                var status = Record(error, $"Performance.Network/{id}", issues);
                rows.Add(new(id, adapter.Name, adapter.Description, adapter.NetworkInterfaceType.ToString(), false, false,
                    null, null, Stopwatch.GetTimestamp(), status, error.Message));
            }
        }
        return (rows.AsReadOnly(), MetricStatus.Available);
    }

    private static SystemHardware ReadHardware(List<CollectionIssue> issues)
    {
        string? name = null; int? logical = null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", writable: false);
            name = (key?.GetValue("ProcessorNameString") as string)?.Trim();
        }
        catch (Exception error) { Record(error, "Performance.Hardware.CpuName", issues); }
        try { logical = WindowsProcessorCapacity.GetLogicalProcessorCount(); }
        catch (Exception error) { Record(error, "Performance.Hardware.LogicalProcessors", issues); }
        return new(name, logical, RuntimeInformation.OSDescription, RuntimeInformation.OSArchitecture.ToString());
    }
    private static MetricStatus Record(Exception error, string source, List<CollectionIssue> issues)
    {
        bool unsupported = error is NotSupportedException or PlatformNotSupportedException;
        issues.Add(new(source, unsupported ? CollectionIssueKind.Unsupported : CollectionIssueKind.NativeError,
            error.Message, NativeErrorCode: (error as Win32Exception)?.NativeErrorCode));
        return unsupported ? MetricStatus.Unsupported : MetricStatus.Error;
    }
    public void Dispose()
    {
        lock (_gate) { if (_disposed) return; _disposed = true; _pdh?.Dispose(); }
    }
}
