using System.Net;
using System.Net.Sockets;
using ProcBeacon.App.Services;
using ProcBeacon.Windows.Collectors;

namespace ProcBeacon.App.Tests;

public sealed class ProcessInspectionIntegrationTests
{
    [Fact]
    public async Task RealCollectorPipelineSamplesTheCurrentProcessAndItsControlledListener()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var service = new PortScanService(new WindowsPortCollector(), new WindowsProcessCollector());
        var first = await service.CollectAsync(default);
        var process = Assert.Single(first.Processes!.Entries, item => item.Process.ProcessId == Environment.ProcessId);
        Assert.NotNull(process.Process.Identity);
        Assert.Null(process.Cpu.Percent);
        Assert.Contains(first.Entries, entry => entry.Endpoint.LocalPort == port && entry.Process?.Identity == process.Process.Identity);
        await Task.Delay(150);
        var second = await service.CollectAsync(default);
        var updated = Assert.Single(second.Processes!.Entries, item => item.Process.ProcessId == Environment.ProcessId);
        Assert.Equal(process.Process.Identity, updated.Process.Identity);
        Assert.NotNull(updated.Cpu.Percent);
        Assert.InRange(updated.Cpu.Percent.Value, 0, 100);
        Assert.True(updated.Process.WorkingSetBytes > 0);
    }
}
