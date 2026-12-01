using System.Diagnostics;
using System.Runtime.InteropServices;
using ProcBeacon.Core.Models;
using ProcBeacon.Windows.Interop;

namespace ProcBeacon.Windows.Collectors;

/// <summary>Called by the collector's one serialized worker; PDH creates no polling timer here.</summary>
internal sealed class PdhResourceQuery : IDisposable
{
    private readonly SafePdhQuery _query;
    private readonly (IntPtr Handle, uint Error) _cpu, _read, _write, _idle;
    private long? _previous;
    internal PdhResourceQuery()
    {
        uint status = PerformanceNative.PdhOpenQueryW(null, UIntPtr.Zero, out _query);
        if (status != 0) { _query.Dispose(); throw new InvalidOperationException($"PdhOpenQuery: 0x{status:X8}"); }
        try
        {
            _cpu = Add(@"\Processor Information(_Total)\% Processor Time", false);
            _read = Add(@"\PhysicalDisk(*)\Disk Read Bytes/sec", true);
            _write = Add(@"\PhysicalDisk(*)\Disk Write Bytes/sec", true);
            _idle = Add(@"\PhysicalDisk(*)\% Idle Time", true);
        }
        catch { _query.Dispose(); throw; }
    }

    private (IntPtr Handle, uint Error) Add(string path, bool wildcard)
    {
        uint status = PerformanceNative.PdhAddEnglishCounterW(_query, path, UIntPtr.Zero, out var counter);
        if (status != 0 || !wildcard) return (counter, status);
        // Localize the non-wildcard portions first. AddCounter expands that localized
        // wildcard, allowing GetFormattedCounterArray to report all current instances.
        try
        {
            uint size = 0;
            status = PerformanceNative.PdhGetCounterInfoW(counter, false, ref size, IntPtr.Zero);
            if (status != PerformanceNative.MoreData) return (IntPtr.Zero, status);
            if (size < Marshal.SizeOf<PerformanceNative.CounterInfoPrefix>() || size > 1024 * 1024)
                return (IntPtr.Zero, 0xC0000BC6);
            IntPtr buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                status = PerformanceNative.PdhGetCounterInfoW(counter, false, ref size, buffer);
                if (status != 0) return (IntPtr.Zero, status);
                var info = Marshal.PtrToStructure<PerformanceNative.CounterInfoPrefix>(buffer);
                string localized = ReadBufferString(info.FullPath, buffer, size);
                status = PerformanceNative.PdhAddCounterW(_query, localized, UIntPtr.Zero, out var expanded);
                return (expanded, status);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        finally { _ = PerformanceNative.PdhRemoveCounter(counter); }
    }

    internal (MetricReading Cpu, IReadOnlyList<DiskActivity> Disks) Read(List<CollectionIssue> issues, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        uint status = PerformanceNative.PdhCollectQueryData(_query);
        long now = Stopwatch.GetTimestamp();
        token.ThrowIfCancellationRequested();
        if (status != 0)
        {
            _previous = null;
            var failed = Error(status, "PdhCollectQueryData", issues);
            return (failed, [new("PhysicalDisk", failed, failed, failed)]);
        }
        MetricStatus? temporal = _previous is not { } previous ? MetricStatus.FirstSample :
            Stopwatch.GetElapsedTime(previous, now) is var elapsed && (elapsed < TimeSpan.FromSeconds(1) || elapsed > TimeSpan.FromSeconds(60))
                ? MetricStatus.InvalidSample : null;
        _previous = now;
        MetricReading cpu;
        if (_cpu.Error != 0) cpu = Error(_cpu.Error, "Processor Information(_Total)", issues);
        else if (temporal.HasValue) cpu = Pending(temporal.Value);
        else
        {
            status = PerformanceNative.PdhGetFormattedCounterValue(_cpu.Handle, PerformanceNative.FormatDouble, out _, out var value);
            cpu = status != 0 ? Error(status, "CPU.PDH", issues) : Decode(value.Status, value.Value, true, "CPU.PDH", issues);
        }
        var read = ReadArray(_read, "PhysicalDisk.ReadBytes/sec", temporal, issues, token);
        var write = ReadArray(_write, "PhysicalDisk.WriteBytes/sec", temporal, issues, token);
        var idle = ReadArray(_idle, "PhysicalDisk.IdleTime", temporal, issues, token);
        var instances = read.Keys.Concat(write.Keys).Concat(idle.Keys).Where(key => key != "<unavailable>").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (instances.Length == 0) instances = ["PhysicalDisk"];
        MetricReading Lookup(Dictionary<string, MetricReading> values, string instance) => values.TryGetValue(instance, out var value) ? value
            : values.GetValueOrDefault("<unavailable>") ?? MetricReading.Missing(MetricStatus.Unknown, "Istanza non disponibile nel campione.");
        var disks = instances.Select(instance =>
        {
            var idleValue = Lookup(idle, instance);
            var busy = instance == "_Total" ? MetricReading.Missing(MetricStatus.Unsupported, "Attività percentuale disponibile per singola istanza, non aggregata.")
                : idleValue.Value is { } percent && percent is >= 0 and <= 100
                    ? MetricReading.Known(100 - percent, "100 − PhysicalDisk % Idle Time: frazione dell'intervallo non inattiva, non spazio occupato né % Disk Time.")
                    : idleValue;
            return new DiskActivity(instance, Lookup(read, instance), Lookup(write, instance), busy);
        }).ToArray();
        token.ThrowIfCancellationRequested();
        return (cpu, disks);
    }

    private static Dictionary<string, MetricReading> ReadArray((IntPtr Handle, uint Error) counter, string source,
        MetricStatus? temporal, List<CollectionIssue> issues, CancellationToken token)
    {
        if (counter.Error != 0) return new() { ["<unavailable>"] = Error(counter.Error, source, issues) };
        for (int attempt = 0; attempt < 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            uint bytes = 0;
            uint status = PerformanceNative.PdhGetFormattedCounterArrayW(counter.Handle, PerformanceNative.FormatDouble, ref bytes, out _, IntPtr.Zero);
            if (status == 0 && bytes == 0) return new();
            if (status != PerformanceNative.MoreData)
                return new() { ["<unavailable>"] = temporal.HasValue && status == 0xC0000BC6 ? Pending(temporal.Value) : Error(status, source, issues) };
            if (bytes is 0 or > 16 * 1024 * 1024) return new() { ["<unavailable>"] = Error(0xC0000BC6, source, issues) };
            uint allocated = bytes;
            IntPtr buffer = Marshal.AllocHGlobal((int)allocated);
            try
            {
                status = PerformanceNative.PdhGetFormattedCounterArrayW(counter.Handle, PerformanceNative.FormatDouble, ref bytes, out uint count, buffer);
                token.ThrowIfCancellationRequested();
                if (status == PerformanceNative.MoreData) continue;
                if (status != 0) return new() { ["<unavailable>"] = temporal.HasValue && status == 0xC0000BC6 ? Pending(temporal.Value) : Error(status, source, issues) };
                return DecodeArray(buffer, Math.Min(bytes, allocated), count, source, issues, temporal);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return new() { ["<unavailable>"] = Error(PerformanceNative.MoreData, source, issues) };
    }

    internal static Dictionary<string, MetricReading> DecodeArray(IntPtr buffer, uint bytes, uint count, string source, List<CollectionIssue> issues, MetricStatus? temporal = null)
    {
        int stride = Marshal.SizeOf<PerformanceNative.FormattedItem>();
        if ((ulong)count * (uint)stride > bytes) throw new InvalidDataException("PDH: conteggio fuori dal buffer.");
        var values = new Dictionary<string, MetricReading>(StringComparer.Ordinal);
        for (int index = 0; index < count; index++)
        {
            var item = Marshal.PtrToStructure<PerformanceNative.FormattedItem>(IntPtr.Add(buffer, index * stride));
            string name = ReadBufferString(item.Name, buffer, bytes);
            values[name] = temporal.HasValue && item.Value.Status is 0 or 1 or 0xC0000BBA or 0xC0000BC6
                ? Pending(temporal.Value) : Decode(item.Value.Status, item.Value.Value, source.EndsWith("IdleTime", StringComparison.Ordinal), source, issues);
        }
        return values;
    }

    internal static string ReadBufferString(IntPtr text, IntPtr buffer, uint bytes)
    {
        long offset = text.ToInt64() - buffer.ToInt64();
        if (offset < 0 || offset >= bytes || offset % 2 != 0) throw new InvalidDataException("PDH: puntatore stringa fuori dal buffer.");
        int max = (int)Math.Min((bytes - offset) / 2, 32768);
        int length = 0;
        while (length < max && Marshal.ReadInt16(text, length * 2) != 0) length++;
        if (length == max) throw new InvalidDataException("PDH: stringa non terminata.");
        return Marshal.PtrToStringUni(text, length);
    }
    internal static MetricReading Decode(uint status, double value, bool percent, string source, List<CollectionIssue> issues)
    {
        if (status is not (0 or 1)) return Error(status, source, issues);
        if (!double.IsFinite(value) || value < 0 || percent && value > 100)
            return Error(0xC0000BC6, source, issues);
        return MetricReading.Known(value, source + ": valore PDH calcolato sui campioni successivi.");
    }
    private static MetricReading Pending(MetricStatus status) => MetricReading.Missing(status,
        status == MetricStatus.FirstSample ? "Primo campione: serve il successivo campione PDH." : "Intervallo PDH fuori da 1–60 s; baseline rinnovata.");
    private static MetricReading Error(uint status, string source, List<CollectionIssue> issues)
    {
        var unsupported = status is PerformanceNative.NoObject or PerformanceNative.NoCounter;
        string message = $"{source}: PDH 0x{status:X8}.";
        issues.Add(new(source, unsupported ? CollectionIssueKind.Unsupported : CollectionIssueKind.NativeError, message, NativeErrorCode: unchecked((int)status)));
        return MetricReading.Missing(unsupported ? MetricStatus.Unsupported : MetricStatus.Error, message);
    }
    public void Dispose() => _query.Dispose();
}
