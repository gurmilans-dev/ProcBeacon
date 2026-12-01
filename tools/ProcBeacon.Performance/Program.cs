using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Collectors;
using ProcBeacon.Core.Models;
using ProcBeacon.Windows.Collectors;

namespace ProcBeacon.Performance;

// Explicit diagnostic console host. Standard modes create no Window or visual
// tree. The separately guarded uia-client mode requires consent for UI reads.
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try { return Run(args); }
        catch (Exception error) { Console.Error.WriteLine(error.Message); return 2; }
    }

    private static int Run(string[] args)
    {
        long launch = Stopwatch.GetTimestamp();
        var options = args.Select(arg => arg.Split('=', 2)).ToDictionary(arg => arg[0], arg => arg.Length == 2 ? arg[1] : "");
        string mode = options.GetValueOrDefault("--scenario", "app-collectors");
        bool phase6 = mode is "phase6-active" or "phase6-paused";
        if (!phase6 && mode is not ("app-collectors" or "cli-collectors" or "pipeline" or "idle" or "uia-client"))
            throw new ArgumentException("Scenarios: app-collectors, cli-collectors, pipeline, idle, phase6-active, phase6-paused, uia-client.");
        int warmup = int.Parse(options.GetValueOrDefault("--warmup", "30"));
        int seconds = int.Parse(options.GetValueOrDefault("--seconds", "120"));
        if (!options.TryGetValue("--output", out string? outputArgument)) throw new ArgumentException("--output is required.");
        string output = Path.GetFullPath(outputArgument);
        if (warmup < 0 || seconds < 1 || File.Exists(output)) throw new ArgumentException("Invalid duration or existing output.");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        if (mode == "uia-client")
        {
            if (!options.ContainsKey("--allow-uia-read-only") || !options.TryGetValue("--target", out var target))
                throw new ArgumentException("UIA requires explicit --allow-uia-read-only and --target=ProcBeaconPID; do not run without user consent.");
            return UiaReadProbe.Run(int.Parse(target), seconds, output);
        }

        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var statistics = new Statistics();
        var ports = new TimedPorts(statistics);
        var processes = new TimedProcesses(statistics);
        using var performance = phase6 ? new WindowsSystemPerformanceCollector() : null;
        IPortScanService scanner = mode == "cli-collectors" ? new CliScan(ports, processes) : new PortScanService(ports, processes, performance);
        var observed = new ObservedScan(scanner, statistics);
        var monitor = new PortMonitor(observed, TimeSpan.FromSeconds(phase6 ? 1 : 2));
        MainViewModel? viewModel = mode == "pipeline" || phase6 ? new MainViewModel(monitor, new WpfUiDispatcher(dispatcher)) : null;
        long applyStart = 0;
        long firstSnapshot = 0;
        if (viewModel is not null)
        {
            viewModel.RowsUpdating += (_, _) => applyStart = Stopwatch.GetTimestamp();
            viewModel.RowsUpdated += (_, _) => statistics.Applied.Enqueue(new(Stopwatch.GetTimestamp(), Stopwatch.GetElapsedTime(applyStart).TotalMilliseconds));
        }
        monitor.Updated += (_, update) =>
        {
            if (update.Snapshot is not null)
            {
                long timestamp = Stopwatch.GetTimestamp();
                Interlocked.CompareExchange(ref firstSnapshot, timestamp, 0);
                statistics.Published.Enqueue(timestamp);
            }
            if (update.State == MonitorState.Error) Interlocked.Increment(ref statistics.Errors);
        };

        int result = 0;
        var lifetime = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; lifetime.Cancel(); };
        dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (mode != "idle")
                {
                    if (viewModel is not null) viewModel.Start(); else monitor.Start();
                }
                Console.WriteLine($"Diagnostic process {Environment.ProcessId}; {mode}; no windows; warmup {warmup}s; measure {seconds}s.");
                await Task.Delay(TimeSpan.FromSeconds(warmup), lifetime.Token);
                if (mode == "phase6-paused")
                {
                    monitor.Pause();
                    await Task.Delay(TimeSpan.FromSeconds(2), lifetime.Token);
                }
                long started = Stopwatch.GetTimestamp();
                using var process = Process.GetCurrentProcess();
                Sample first = Read(process, started);
                var samples = new List<Sample> { first };
                while (samples[^1].Elapsed < seconds)
                {
                    double remaining = seconds - Stopwatch.GetElapsedTime(started).TotalSeconds;
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, Math.Min(5, remaining))), lifetime.Token);
                    samples.Add(Read(process, started));
                }
                long ended = Stopwatch.GetTimestamp();
                var scans = statistics.Scans.Where(scan => scan.Started >= started && scan.Ended <= ended).ToArray();
                var published = statistics.Published.Count(timestamp => timestamp >= started && timestamp <= ended);
                var applied = statistics.Applied.Where(item => item.Timestamp >= started && item.Timestamp <= ended).ToArray();
                var final = samples[^1];
                var cpuIntervals = samples.Skip(1).Select((sample, index) => new
                {
                    Seconds = sample.Elapsed - samples[index].Elapsed,
                    OneCorePercent = 100 * (sample.CpuSeconds - samples[index].CpuSeconds) / (sample.Elapsed - samples[index].Elapsed)
                }).ToArray();
                var summary = new
                {
                    Scenario = mode, VisibleUi = false, RealCollectors = mode != "idle", Debugger.IsAttached,
                    IncludesSystemCollector = phase6,
                    FirstSnapshotMs = firstSnapshot == 0 ? (double?)null : Stopwatch.GetElapsedTime(launch, firstSnapshot).TotalMilliseconds,
                    StartedUtc = DateTimeOffset.UtcNow - Stopwatch.GetElapsedTime(started), WarmupSeconds = warmup,
                    PlannedSeconds = seconds, DurationSeconds = final.Elapsed - first.Elapsed, LogicalProcessors = Environment.ProcessorCount,
                    CpuOneCorePercent = 100 * (final.CpuSeconds - first.CpuSeconds) / final.Elapsed,
                    CpuMachineEquivalentPercent = 100 * (final.CpuSeconds - first.CpuSeconds) / final.Elapsed / Environment.ProcessorCount,
                    CpuOneCorePeakPercent = cpuIntervals.Max(item => item.OneCorePercent),
                    CpuOneCorePeakAtLeast4SecondsPercent = cpuIntervals.Where(item => item.Seconds >= 4).Select(item => (double?)item.OneCorePercent).Max(),
                    CpuShortestSampleSeconds = cpuIntervals.Min(item => item.Seconds),
                    MachineBusyPercent = MachineCpu.Busy(first.Machine, final.Machine),
                    AllocatedBytes = final.Allocated - first.Allocated,
                    AllocationBytesPerSecond = (final.Allocated - first.Allocated) / final.Elapsed,
                    Gen0Collections = final.Gen0 - first.Gen0, Gen1Collections = final.Gen1 - first.Gen1, Gen2Collections = final.Gen2 - first.Gen2,
                    GcPauseMilliseconds = final.GcPauseMs - first.GcPauseMs,
                    Scans = scans.Length, ScansPerSecond = scans.Length / final.Elapsed,
                    ScanDurationMs = Range(scans.Select(scan => scan.Milliseconds)),
                    EndpointCount = Range(scans.Select(scan => (double)scan.Endpoints)),
                    IssuesCount = Range(scans.Select(scan => (double)scan.Issues)),
                    PartialScans = scans.Count(scan => !scan.Complete),
                    statistics.MaxConcurrent, statistics.Errors, statistics.Cancellations,
                    PublishedSnapshots = published, AppliedSnapshots = applied.Length,
                    ApplyDurationMs = Range(applied.Select(item => item.Milliseconds)),
                    PortsDurationMs = Range(statistics.PortDurations.Where(item => item.Timestamp >= started && item.Timestamp <= ended).Select(item => item.Milliseconds)),
                    ProcessesDurationMs = Range(statistics.ProcessDurations.Where(item => item.Timestamp >= started && item.Timestamp <= ended).Select(item => item.Milliseconds)),
                    WorkingSetBytes = Range(samples.Select(sample => (double)sample.WorkingSet)),
                    PrivateBytes = Range(samples.Select(sample => (double)sample.Private)),
                    ManagedHeapBytesEstimate = Range(samples.Select(sample => (double)sample.ManagedHeap)),
                    Handles = Range(samples.Select(sample => (double)sample.Handles)),
                    Threads = Range(samples.Select(sample => (double)sample.Threads)),
                    Samples = samples
                };
                await File.WriteAllTextAsync(output, JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }), lifetime.Token);
                Console.WriteLine($"Completed {mode}: {scans.Length} scans, CPU {summary.CpuMachineEquivalentPercent:F4}% machine-equivalent; {summary.AllocationBytesPerSecond:F0} B/s; applied {applied.Length}.");
            }
            catch (OperationCanceledException) { result = 130; }
            catch (Exception error) { Console.Error.WriteLine(error); result = 1; }
            finally
            {
                if (viewModel is not null) await viewModel.StopAsync(); else await monitor.StopAsync();
                lifetime.Dispose();
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            }
        });
        Dispatcher.Run();
        return result;
    }

    private static Sample Read(Process process, long started)
    {
        process.Refresh();
        return new(Stopwatch.GetElapsedTime(started).TotalSeconds, process.TotalProcessorTime.TotalSeconds,
            GC.GetTotalAllocatedBytes(), GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2),
            GC.GetTotalPauseDuration().TotalMilliseconds, process.WorkingSet64, process.PrivateMemorySize64,
            GC.GetTotalMemory(false), process.HandleCount, process.Threads.Count, MachineCpu.Read());
    }

    private static object? Range(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? null : new { Count = sorted.Length, Min = sorted[0], Max = sorted[^1], Mean = sorted.Average(), P95 = sorted[(int)Math.Ceiling(sorted.Length * .95) - 1] };
    }

    private sealed record Sample(double Elapsed, double CpuSeconds, long Allocated, int Gen0, int Gen1, int Gen2,
        double GcPauseMs, long WorkingSet, long Private, long ManagedHeap, int Handles, int Threads, MachineCpu.Times Machine);
    private sealed record Duration(long Timestamp, double Milliseconds);
    private sealed record Scan(long Started, long Ended, double Milliseconds, int Endpoints, int Issues, bool Complete);
    private sealed class Statistics
    {
        internal ConcurrentQueue<Scan> Scans { get; } = new();
        internal ConcurrentQueue<Duration> PortDurations { get; } = new();
        internal ConcurrentQueue<Duration> ProcessDurations { get; } = new();
        internal ConcurrentQueue<Duration> Applied { get; } = new();
        internal ConcurrentQueue<long> Published { get; } = new();
        internal int Active, MaxConcurrent, Errors, Cancellations;
    }

    private sealed class ObservedScan(IPortScanService scanner, Statistics statistics) : IPortScanService
    {
        public async Task<PortSnapshot> CollectAsync(CancellationToken token)
        {
            int active = Interlocked.Increment(ref statistics.Active);
            int previous;
            do { previous = Volatile.Read(ref statistics.MaxConcurrent); }
            while (active > previous && Interlocked.CompareExchange(ref statistics.MaxConcurrent, active, previous) != previous);
            long start = Stopwatch.GetTimestamp();
            try
            {
                var snapshot = await scanner.CollectAsync(token).ConfigureAwait(false);
                long end = Stopwatch.GetTimestamp();
                statistics.Scans.Enqueue(new(start, end, Stopwatch.GetElapsedTime(start, end).TotalMilliseconds, snapshot.Entries.Count, snapshot.Issues.Count, snapshot.IsComplete));
                return snapshot;
            }
            catch (OperationCanceledException) { Interlocked.Increment(ref statistics.Cancellations); throw; }
            finally { Interlocked.Decrement(ref statistics.Active); }
        }
    }

    private sealed class TimedPorts(Statistics statistics) : IPortCollector
    {
        private readonly WindowsPortCollector _collector = new();
        public async Task<CollectionResult<NetworkEndpoint>> CollectAsync(EndpointFilter? filter = null, CancellationToken cancellationToken = default)
        {
            long start = Stopwatch.GetTimestamp();
            try { return await _collector.CollectAsync(filter, cancellationToken).ConfigureAwait(false); }
            finally { statistics.PortDurations.Enqueue(new(Stopwatch.GetTimestamp(), Stopwatch.GetElapsedTime(start).TotalMilliseconds)); }
        }
    }

    private sealed class TimedProcesses(Statistics statistics) : IProcessCollector
    {
        private readonly WindowsProcessCollector _collector = new();
        public async Task<CollectionResult<ProcessSnapshot>> CollectAsync(int? processId = null, CancellationToken cancellationToken = default)
        {
            long start = Stopwatch.GetTimestamp();
            try { return await _collector.CollectAsync(processId, cancellationToken).ConfigureAwait(false); }
            finally { statistics.ProcessDurations.Enqueue(new(Stopwatch.GetTimestamp(), Stopwatch.GetElapsedTime(start).TotalMilliseconds)); }
        }
    }

    // Same real-collector/owner-per-PID path as the existing CLI; text/JSON output
    // deliberately excluded to avoid exporting endpoint addresses or process paths.
    private sealed class CliScan(IPortCollector ports, IProcessCollector processes) : IPortScanService
    {
        public async Task<PortSnapshot> CollectAsync(CancellationToken token)
        {
            var endpoints = await ports.CollectAsync(cancellationToken: token).ConfigureAwait(false);
            var owners = new Dictionary<int, ProcessSnapshot>();
            var issues = new List<CollectionIssue>(endpoints.Issues);
            foreach (int pid in endpoints.Items.Where(endpoint => endpoint.OwnerProcessId.HasValue).Select(endpoint => endpoint.OwnerProcessId!.Value).Distinct())
            {
                var result = await processes.CollectAsync(pid, token).ConfigureAwait(false);
                foreach (var process in result.Items) owners[process.ProcessId] = process;
                issues.AddRange(result.Issues);
            }
            token.ThrowIfCancellationRequested();
            return new(endpoints.Items.Select(endpoint => new PortEntry(endpoint, endpoint.OwnerProcessId is int pid ? owners.GetValueOrDefault(pid) : null)), issues, endpoints.CapturedAt, DateTimeOffset.UtcNow);
        }
    }
}
