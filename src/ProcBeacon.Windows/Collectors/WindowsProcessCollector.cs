using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using ProcBeacon.Core.Collectors;
using ProcBeacon.Core.Models;
using ProcBeacon.Windows.Interop;

namespace ProcBeacon.Windows.Collectors;

public sealed class WindowsProcessCollector : IProcessCollector
{
    private readonly ProcessMetadataCache _metadata = new();
    public Task<CollectionResult<ProcessSnapshot>> CollectAsync(int? processId = null,
        CancellationToken cancellationToken = default)
    {
        if (processId is < 0)
            throw new ArgumentOutOfRangeException(nameof(processId));
        return Task.Run(() => Collect(processId, cancellationToken), cancellationToken);
    }

    private CollectionResult<ProcessSnapshot> Collect(int? pid, CancellationToken token)
    {
        var startedAt = DateTimeOffset.UtcNow;
        token.ThrowIfCancellationRequested();
        List<CollectionIssue> issues = [];
        List<ProcessSnapshot> items = [];
        Process[] processes = ProcessReadGuard.Read(
            () => pid.HasValue ? [Process.GetProcessById(pid.Value)] : Process.GetProcesses(),
            Array.Empty<Process>(), issues, pid, "Process.Enumerate");
        try
        {
            foreach (var process in processes)
            {
                token.ThrowIfCancellationRequested();
                int id = process.Id;
                bool exited = ProcessReadGuard.Read(() => process.HasExited, false, issues, id, "Process.HasExited");
                if (exited)
                {
                    issues.Add(new("Process", CollectionIssueKind.ProcessUnavailable,
                        "Process exited before its information could be collected.", id));
                    continue;
                }

                DateTimeOffset? created = ProcessReadGuard.Read<DateTimeOffset?>(
                    () => new DateTimeOffset(process.StartTime.ToUniversalTime()), null, issues, id, "Process.CreatedAt");
                var metadata = _metadata.Read(created is { } time ? new(id, time) : null, () =>
                {
                    List<CollectionIssue> metadataIssues = [];
                    string? name = ProcessReadGuard.Read<string?>(() => process.ProcessName, null, metadataIssues, id, "Process.Name");
                    string? path = ProcessReadGuard.Read<string?>(() => ReadExecutablePath(id), null, metadataIssues, id, "Process.ExecutablePath");
                    return new(name, path, metadataIssues.ToArray());
                });
                issues.AddRange(metadata.Issues);
                long? memory = ProcessReadGuard.Read<long?>(() => process.WorkingSet64, null, issues, id, "Process.WorkingSetBytes");
                TimeSpan? cpu = ProcessReadGuard.Read<TimeSpan?>(() => process.TotalProcessorTime, null, issues, id, "Process.TotalProcessorTime");
                long? cpuTimestamp = cpu.HasValue ? Stopwatch.GetTimestamp() : null;

                // A process may exit after enumeration or between individual property reads.
                if (ProcessReadGuard.Read(() => process.HasExited, false, issues, id, "Process.HasExited"))
                {
                    issues.Add(new("Process", CollectionIssueKind.ProcessUnavailable,
                        "Process exited while its information was being collected.", id));
                    continue;
                }
                items.Add(new(id, metadata.Name, metadata.Path, memory, created)
                {
                    TotalProcessorTime = cpu, CpuTimestamp = cpuTimestamp
                });
            }
        }
        finally
        {
            // Also release objects not yet visited if cancellation interrupted enumeration.
            foreach (var process in processes)
                process.Dispose();
            // Bound cache retention even when a full scan is cancelled midway.
            if (!pid.HasValue) _metadata.Retain(items.Where(p => p.Identity.HasValue).Select(p => p.Identity!.Value).ToHashSet());
        }
        var sortedItems = items.OrderBy(p => p.ProcessId).ToArray();
        token.ThrowIfCancellationRequested();
        return new(sortedItems, issues, startedAt);
    }

    private static string ReadExecutablePath(int pid)
    {
        const uint queryLimitedInformation = 0x1000;
        using var handle = NativeMethods.OpenProcess(queryLimitedInformation, false, pid);
        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error());

        var path = new StringBuilder(32768);
        uint size = (uint)path.Capacity;
        if (!NativeMethods.QueryFullProcessImageNameW(handle, 0, path, ref size))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return path.ToString();
    }
}
