using ProcBeacon.Core.Models;

namespace ProcBeacon.Core.Collectors;

public interface IPortCollector
{
    Task<CollectionResult<NetworkEndpoint>> CollectAsync(
        EndpointFilter? filter = null, CancellationToken cancellationToken = default);
}
