using ProcBeacon.App.Models;

namespace ProcBeacon.App.Services;

public interface IPortScanService
{
    Task<PortSnapshot> CollectAsync(CancellationToken cancellationToken);
}

/// <summary>Nonblocking invalidation; only the existing monitor invokes the next scan.</summary>
public interface IRefreshableScanService
{
    void RequestFullRefresh();
}
