using ProcBeacon.App.Models;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.Services;

public sealed record PortAssociation(IReadOnlyList<PortEntry> Entries, bool Available, bool Complete, string Description);

public static class ProcessCorrelation
{
    public static PortAssociation Associate(ProcessSnapshot process, PortSnapshot snapshot, IEnumerable<PortEntry> candidates)
    {
        const string limitation = "Associazione osservata per PID fra letture non atomiche; non prova di proprietà per azioni amministrative.";
        var matches = candidates.Where(entry => entry.Endpoint.OwnerProcessId == process.ProcessId).ToArray();
        if (snapshot.NetworkError is not null)
            return new([], false, false, "Endpoint non disponibili: lettura rete fallita. " + limitation);
        if (process.CreatedAt > snapshot.CapturedAt || process.Identity is { } identity &&
            matches.Any(entry => entry.Process?.Identity != identity))
            return new([], false, false, "Identità non coerente fra snapshot: endpoint non attribuiti. " + limitation);
        return new(matches, true, snapshot.EndpointsComplete,
            (process.Identity is null ? "Identità non verificabile: solo corrispondenza PID. " : string.Empty) +
            (snapshot.EndpointsComplete ? string.Empty : "Raccolta rete parziale; conteggio degli endpoint osservati. ") + limitation);
    }
}
