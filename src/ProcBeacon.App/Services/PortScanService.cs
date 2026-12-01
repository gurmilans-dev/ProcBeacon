using ProcBeacon.App.Models;
using ProcBeacon.Core.Collectors;
using ProcBeacon.Core.Models;
using ProcBeacon.Windows.Collectors;
using System.Diagnostics;

namespace ProcBeacon.App.Services;

/// <summary>One network read and one process enumeration, shared by both views.</summary>
public sealed class PortScanService(IPortCollector ports, IProcessCollector processes,
    ISystemPerformanceCollector? performance = null, TimeProvider? timeProvider = null) : IPortScanService, IRefreshableScanService
{
    private readonly ProcessCpuSampler _cpu = new(WindowsProcessorCapacity.GetLogicalProcessorCount());
    private readonly SystemPerformanceSampler _performanceSampler = new();
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private PortSnapshot? _inspection;
    private long _lastInspection;
    private int _forceInspection = 1;
    private SystemHardware? _hardware;

    public void RequestFullRefresh() => Interlocked.Exchange(ref _forceInspection, 1);

    public async Task<PortSnapshot> CollectAsync(CancellationToken cancellationToken)
    {
        bool force = Interlocked.Exchange(ref _forceInspection, 0) != 0;
        bool collectInspection = performance is null || _inspection is null || force ||
            _clock.GetElapsedTime(_lastInspection, _clock.GetTimestamp()) >= TimeSpan.FromSeconds(2);
        try
        {
            SystemPerformanceSample? sample = null;
            if (performance is not null)
            {
                try { sample = await performance.CollectAsync(cancellationToken).ConfigureAwait(false); _hardware = sample.Hardware; }
                catch (OperationCanceledException) { throw; }
                catch (Exception error)
                {
                    var failed = MetricReading.Missing(MetricStatus.Error, error.Message);
                    sample = new(DateTimeOffset.UtcNow, Stopwatch.GetTimestamp(), failed,
                        new(null, null, MetricStatus.Error, error.Message), [], [],
                        _hardware ?? new(null, null, "n/d", "n/d"),
                        [new("Performance.Collect", CollectionIssueKind.NativeError, error.Message)], MetricStatus.Error);
                }
            }
            var inspection = collectInspection ? await CollectInspectionAsync(cancellationToken).ConfigureAwait(false) : _inspection!;
            cancellationToken.ThrowIfCancellationRequested();
            var frame = sample is null ? null : _performanceSampler.Sample(sample, cancellationToken);
            if (collectInspection) { _inspection = inspection; _lastInspection = _clock.GetTimestamp(); }
            if (frame is null) return inspection;
            return new(inspection.Entries, inspection.Issues, inspection.CapturedAt, inspection.CompletedAt,
                inspection.Processes, inspection.EndpointsComplete, inspection.NetworkError, frame);
        }
        catch
        {
            if (collectInspection) RequestFullRefresh();
            throw;
        }
    }

    private async Task<PortSnapshot> CollectInspectionAsync(CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.UtcNow;
        string? networkError = null, processError = null;
        CollectionResult<NetworkEndpoint> endpoints;
        try { endpoints = await ports.CollectAsync(cancellationToken: cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            networkError = exception.Message;
            endpoints = new([], [new("Network.Collect", CollectionIssueKind.NativeError, exception.Message)], startedAt);
        }
        cancellationToken.ThrowIfCancellationRequested();
        CollectionResult<ProcessSnapshot> result;
        try { result = await processes.CollectAsync(cancellationToken: cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            processError = exception.Message;
            result = new([], [new("Process.Collect", CollectionIssueKind.NativeError, exception.Message)], startedAt);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (result.Issues.FirstOrDefault(issue => issue.Source == "Process.Enumerate") is { } enumerationIssue)
            processError = enumerationIssue.Message;
        var owners = endpoints.Items.Where(e => e.OwnerProcessId.HasValue)
            .Select(e => e.OwnerProcessId!.Value).ToHashSet();
        var issues = new List<CollectionIssue>(endpoints.Issues);
        var byPid = result.Items.ToDictionary(p => p.ProcessId);
        issues.AddRange(result.Issues.Where(i => i.ProcessId is null || owners.Contains(i.ProcessId.Value)));
        foreach (int pid in owners.Where(_ => processError is null))
        {
            if (!byPid.TryGetValue(pid, out var owner))
            {
                if (!issues.Any(i => i.ProcessId == pid))
                    issues.Add(new("Process.Correlate", CollectionIssueKind.ProcessUnavailable,
                        "Il processo non è più disponibile nello snapshot dei processi.", pid));
            }
            else if (owner.CreatedAt > endpoints.CapturedAt)
            {
                // Do not assign an earlier endpoint snapshot to a newly created PID.
                byPid.Remove(pid);
                issues.Add(new("Process.Identity", CollectionIssueKind.InformationUnavailable,
                    "Processo creato dopo l'inizio della lettura porte: identità dell'owner non verificabile.", pid));
            }
        }
        var completedAt = DateTimeOffset.UtcNow;
        var inventoryIssues = result.Issues.Concat(endpoints.Issues)
            .Concat(issues.Where(i => i.Source == "Process.Identity")).ToArray();
        var readings = _cpu.Sample(result.Items, cancellationToken);
        var inventory = new ProcessInventory(readings, inventoryIssues, result.CapturedAt, completedAt, processError);
        cancellationToken.ThrowIfCancellationRequested();
        return new(endpoints.Items.Select(e => new PortEntry(e,
            e.OwnerProcessId is int pid ? byPid.GetValueOrDefault(pid) : null)),
            issues, endpoints.CapturedAt, completedAt, inventory, endpoints.IsComplete && networkError is null, networkError);
    }
}
