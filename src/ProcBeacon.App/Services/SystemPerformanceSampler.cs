using System.Diagnostics;
using ProcBeacon.App.Models;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.Services;

public sealed class SystemPerformanceSampler
{
    private Dictionary<string, NetworkCounters> _previous = new(StringComparer.Ordinal);
    private long? _lastTimestamp;

    public PerformanceFrame Sample(SystemPerformanceSample sample, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool invalidTime = sample.Timestamp < 0 || _lastTimestamp is { } last && sample.Timestamp <= last;
        var next = new Dictionary<string, NetworkCounters>(StringComparer.Ordinal);
        var activity = new List<NetworkActivity>();
        foreach (var row in sample.Network)
        {
            token.ThrowIfCancellationRequested();
            MetricReading received, sent;
            if (invalidTime || row.Timestamp < 0)
                received = sent = MetricReading.Missing(MetricStatus.InvalidSample, "Timestamp monotono non valido.");
            else if (row.Status != MetricStatus.Available)
                received = sent = MetricReading.Missing(row.Status, row.Detail);
            else if (!row.IsUp)
                received = sent = MetricReading.Missing(MetricStatus.Disconnected, "Interfaccia non operativa.");
            else if (row.ReceivedBytes is null || row.SentBytes is null || string.IsNullOrEmpty(row.Id))
                received = sent = MetricReading.Missing(MetricStatus.InvalidSample, "Contatori o identità dell'interfaccia mancanti.");
            else
            {
                next[row.Id] = row;
                if (!_previous.TryGetValue(row.Id, out var before))
                    received = sent = MetricReading.Missing(MetricStatus.FirstSample, "Primo campione dell'interfaccia; serve il successivo.");
                else
                {
                    var elapsed = Stopwatch.GetElapsedTime(before.Timestamp, row.Timestamp);
                    received = CounterRate(before.ReceivedBytes, row.ReceivedBytes, elapsed);
                    sent = CounterRate(before.SentBytes, row.SentBytes, elapsed);
                }
            }
            activity.Add(new(row, received, sent));
        }
        token.ThrowIfCancellationRequested();
        _previous = next; // Missing, disconnected and unreadable interfaces do not keep a stale baseline.
        if (!invalidTime) _lastTimestamp = sample.Timestamp;
        MetricReading Rate(MetricReading value, bool percent = false) => invalidTime
            ? MetricReading.Missing(MetricStatus.InvalidSample, "Timestamp del campione non crescente.") : Validate(value, percent);
        return new(sample, Rate(sample.Cpu, true), sample.Disks.Select(disk => disk with
        { ReadBytesPerSecond = Rate(disk.ReadBytesPerSecond), WriteBytesPerSecond = Rate(disk.WriteBytesPerSecond), BusyPercent = Rate(disk.BusyPercent, true) }), activity);
    }

    public static MetricReading CounterRate(ulong? previous, ulong? current, TimeSpan elapsed)
    {
        if (previous is null || current is null) return MetricReading.Missing(MetricStatus.Unknown, "Contatore non disponibile.");
        if (elapsed < TimeSpan.FromMilliseconds(100) || elapsed > TimeSpan.FromSeconds(60))
            return MetricReading.Missing(MetricStatus.InvalidSample, "Intervallo fuori da 100 ms–60 s; baseline rinnovata.");
        if (current < previous) return MetricReading.Missing(MetricStatus.InvalidSample, "Contatore resettato o sostituito; baseline rinnovata.");
        return MetricReading.Known((current.Value - previous.Value) / elapsed.TotalSeconds,
            $"Delta contatore / {elapsed.TotalSeconds:F3} s effettivi, byte/s.");
    }

    public static MetricReading Validate(MetricReading value, bool percent = false) => value.Status != MetricStatus.Available
        ? MetricReading.Missing(value.Status, value.Detail)
        : value.Value is not { } number || !double.IsFinite(number) || number < 0 || percent && number > 100
            ? MetricReading.Missing(MetricStatus.InvalidSample, "Valore non valido: " + value.Detail) : value;

    public static MetricReading Sum(IEnumerable<MetricReading> source, string scope)
    {
        var metrics = source.ToArray();
        if (metrics.Length == 0) return MetricReading.Missing(MetricStatus.Unknown, "Nessuna interfaccia selezionata.");
        var missing = metrics.FirstOrDefault(metric => metric.Status != MetricStatus.Available || metric.Value is null);
        if (missing is not null) return MetricReading.Missing(missing.Status == MetricStatus.Available ? MetricStatus.Unknown : missing.Status,
            "Aggregato non interamente disponibile. " + missing.Detail);
        return MetricReading.Known(metrics.Sum(metric => metric.Value!.Value), scope);
    }
}
