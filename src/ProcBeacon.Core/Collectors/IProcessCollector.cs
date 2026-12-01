using ProcBeacon.Core.Models;

namespace ProcBeacon.Core.Collectors;

public interface IProcessCollector
{
    /// <summary>A null PID collects all processes. An unavailable PID produces an explicit issue.</summary>
    Task<CollectionResult<ProcessSnapshot>> CollectAsync(
        int? processId = null, CancellationToken cancellationToken = default);
}
