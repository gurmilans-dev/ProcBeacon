using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ProcBeacon.Core.Models;
using ProcBeacon.Windows.Collectors;
using Xunit.Abstractions;

namespace ProcBeacon.Windows.Tests;

public sealed class PortCollectorIntegrationTests(ITestOutputHelper output)
{
    [Fact]
    public async Task TcpAndUdpIpv4HaveTheCorrectChildPidAndTcpStates() => await CheckEndpointsAsync(false);

    [Ipv6Fact]
    public async Task TcpAndUdpIpv6HaveTheCorrectChildPidAndTcpStates() => await CheckEndpointsAsync(true);

    private async Task CheckEndpointsAsync(bool ipv6)
    {
        await using var child = await ControlledProcess.StartAsync(ipv6);
        var family = ipv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;
        var address = ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
        var collector = new WindowsPortCollector();
        var result = await collector.CollectAsync(new(processId: child.Info.ProcessId, addressFamily: family));
        AssertOnlyStateAvailabilityIssues(result.Issues);
        var listener = Assert.Single(result.Items, e => e.Protocol == TransportProtocol.Tcp &&
            e.LocalPort == child.Info.TcpPort && e.RemotePort is null or 0);
        Assert.Equal(child.Process.Id, listener.OwnerProcessId);
        Assert.Equal(address, listener.LocalAddress);
        Assert.True(listener.State is TcpState.Listen or TcpState.Unknown,
            $"Unexpected state for the controlled listener: {listener.State}");
        output.WriteLine($"IPv{(ipv6 ? 6 : 4)} listener native TCP state: {(int)listener.State.Value} ({listener.State})");
        if (listener.State == TcpState.Listen)
        {
            Assert.Null(listener.RemoteAddress);
            Assert.Null(listener.RemotePort);
        }
        else
        {
            // Some Windows builds return 0 even though the fixture really accepts connections.
            // Preserve the raw observation; never turn an unknown state into Listen to pass a test.
            Assert.Equal(ipv6 ? IPAddress.IPv6Any : IPAddress.Any, listener.RemoteAddress);
            Assert.Equal(0, listener.RemotePort);
            Assert.Contains(result.Issues, i => i.Kind == CollectionIssueKind.InformationUnavailable);
        }

        var connection = Assert.Single(result.Items, e => e.Protocol == TransportProtocol.Tcp &&
            e.LocalPort == child.Info.TcpPort && e.State == TcpState.Established);
        Assert.Equal(child.Process.Id, connection.OwnerProcessId);
        Assert.Equal(address, connection.RemoteAddress);
        Assert.Equal(child.Info.ClientPort, connection.RemotePort);
        var client = Assert.Single(result.Items, e => e.LocalPort == child.Info.ClientPort &&
            e.Protocol == TransportProtocol.Tcp && e.State == TcpState.Established);
        Assert.Equal(child.Info.TcpPort, client.RemotePort);

        var udp = Assert.Single(result.Items, e => e.Protocol == TransportProtocol.Udp && e.LocalPort == child.Info.UdpPort);
        Assert.Equal(child.Process.Id, udp.OwnerProcessId);
        Assert.Equal(address, udp.LocalAddress);
        Assert.Null(udp.State);
        Assert.Null(udp.RemoteAddress);
        Assert.Null(udp.RemotePort);
        Assert.All(result.Items, e => Assert.Equal(child.Process.Id, e.OwnerProcessId));

        var filtered = await collector.CollectAsync(new(child.Info.TcpPort, child.Info.ProcessId, TransportProtocol.Tcp, family));
        AssertOnlyStateAvailabilityIssues(filtered.Issues);
        Assert.Equal(2, filtered.Items.Count); // listener and server side of the established connection
        Assert.All(filtered.Items, e => Assert.Equal(child.Info.TcpPort, e.LocalPort));
    }

    private static void AssertOnlyStateAvailabilityIssues(IReadOnlyList<CollectionIssue> issues) =>
        Assert.All(issues, issue =>
        {
            Assert.Equal(CollectionIssueKind.InformationUnavailable, issue.Kind);
            Assert.EndsWith(".State", issue.Source);
        });

    [Fact]
    public async Task APortWithoutResultsIsAnEmptySuccessfulSnapshot()
    {
        await using var child = await ControlledProcess.StartAsync();
        int absent = Enumerable.Range(49152, 16384).First(port => port != child.Info.TcpPort &&
            port != child.Info.UdpPort && port != child.Info.ClientPort);
        // Restrict to our controlled PID: unrelated activity cannot make this assertion flaky.
        var result = await new WindowsPortCollector().CollectAsync(new(absent, child.Info.ProcessId));
        Assert.True(result.IsComplete);
        Assert.Empty(result.Items);
    }

    [Fact]
    public async Task PreCancelledCollectionIsCancelled()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new WindowsPortCollector().CollectAsync(cancellationToken: cancellation.Token));
    }
}
