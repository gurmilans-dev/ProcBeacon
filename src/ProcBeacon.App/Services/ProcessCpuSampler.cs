using System.Diagnostics;
using ProcBeacon.App.Models;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.Services;

/// <summary>Used only by the single scan worker. Percent is normalized to the whole machine.</summary>
public sealed class ProcessCpuSampler(int logicalProcessors)
{
    private readonly int _processors = logicalProcessors > 0 ? logicalProcessors
        : throw new ArgumentOutOfRangeException(nameof(logicalProcessors));
    private Dictionary<ProcessIdentity, (TimeSpan Cpu, long Timestamp)> _previous = [];

    public IReadOnlyList<ProcessReading> Sample(IEnumerable<ProcessSnapshot> processes, CancellationToken token)
    {
        var next = new Dictionary<ProcessIdentity, (TimeSpan Cpu, long Timestamp)>();
        var readings = new List<ProcessReading>();
        foreach (var process in processes)
        {
            token.ThrowIfCancellationRequested();
            CpuUsage usage;
            if (process.Identity is not { } identity)
                usage = new(null, "Identità non verificabile: creazione del processo non disponibile.");
            else if (process.TotalProcessorTime is not { } cpu || process.CpuTimestamp is not { } timestamp)
                usage = new(null, "Tempo CPU cumulativo non disponibile: consulta le segnalazioni.");
            else if (cpu < TimeSpan.Zero || timestamp < 0)
                usage = new(null, "Campione CPU non valido.");
            else
            {
                next[identity] = (cpu, timestamp);
                if (!_previous.TryGetValue(identity, out var before))
                    usage = new(null, "Primo campione: in attesa della baseline CPU successiva.");
                else
                {
                    var elapsed = Stopwatch.GetElapsedTime(before.Timestamp, timestamp);
                    double delta = (cpu - before.Cpu).TotalSeconds;
                    double percent = 100 * delta / (elapsed.TotalSeconds * _processors);
                    if (elapsed < TimeSpan.FromMilliseconds(100) || elapsed > TimeSpan.FromSeconds(60))
                        usage = new(null, "Intervallo CPU non valido (atteso tra 100 ms e 60 s); baseline rinnovata.");
                    else if (delta < 0 || !double.IsFinite(percent) || percent is < 0 or > 100)
                        usage = new(null, "Contatore CPU incoerente; baseline rinnovata.");
                    else
                        usage = new(percent, $"CPU dell'intera macchina ({_processors} processori logici), media su {elapsed.TotalSeconds:F2} s.");
                }
            }
            readings.Add(new(process, usage));
        }
        token.ThrowIfCancellationRequested();
        _previous = next; // Exited processes and missing/invalid baselines are discarded.
        return readings.AsReadOnly();
    }
}
