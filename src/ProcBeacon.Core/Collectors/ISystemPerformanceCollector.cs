using ProcBeacon.Core.Models;

namespace ProcBeacon.Core.Collectors;

public interface ISystemPerformanceCollector
{
    Task<SystemPerformanceSample> CollectAsync(CancellationToken cancellationToken = default);
}
