using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ProcBeacon.Core.Models;
using ProcBeacon.Windows.Collectors;

namespace ProcBeacon.Windows.Tests;

public sealed class ScopedIpv6Tests
{
    [ScopedIpv6Fact]
    public async Task RealLinkLocalTcpLocalScopeMatchesTheBoundListener()
    {
        IPAddress address = ScopedIpv6FactAttribute.Address!;
        var listener = new TcpListener(address, 0);
        listener.Server.DualMode = false;
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var local = (IPEndPoint)listener.LocalEndpoint;
            var result = await new WindowsPortCollector().CollectAsync(new(port, Environment.ProcessId,
                TransportProtocol.Tcp, AddressFamily.InterNetworkV6));
            Assert.All(result.Issues.Select(issue => issue.Kind), kind => Assert.Equal(CollectionIssueKind.InformationUnavailable, kind));
            Assert.True(result.Items.Count == 1, "Expected one endpoint for the bound socket.");            var row = result.Items[0];
            Assert.True(local.Address.Equals(row.LocalAddress), "Bound address or scope differs from the collected endpoint.");
            Assert.True(row.State is TcpState.Listen or TcpState.Unknown);
        }
        finally { listener.Stop(); }
    }

    [ScopedIpv6Fact]
    public async Task RealLinkLocalUdpScopeMatchesTheBoundSocket()
    {
        IPAddress address = ScopedIpv6FactAttribute.Address!;
        using var socket = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp);
        socket.DualMode = false;
        socket.Bind(new IPEndPoint(address, 0));
        var local = (IPEndPoint)socket.LocalEndPoint!;
        var result = await new WindowsPortCollector().CollectAsync(new(local.Port, Environment.ProcessId,
            TransportProtocol.Udp, AddressFamily.InterNetworkV6));
        Assert.True(result.IsComplete, "UDP collection did not complete.");
        Assert.True(result.Items.Count == 1, "Expected one endpoint for the bound socket.");        var row = result.Items[0];
        Assert.True(local.Address.Equals(row.LocalAddress), "Bound address or scope differs from the collected endpoint.");
        Assert.True(local.Address.ScopeId == row.LocalAddress.ScopeId, "UDP scope differs.");
        Assert.Equal(Environment.ProcessId, row.OwnerProcessId);
    }
}

internal sealed class ScopedIpv6FactAttribute : FactAttribute
{
    internal static IPAddress? Address { get; } = FindBindableAddress();

    public ScopedIpv6FactAttribute()
    {
        if (Address is null)
            Skip = "No bindable IPv6 link-local address with a nonzero scope is available.";
    }

    private static IPAddress? FindBindableAddress()
    {
        if (!Socket.OSSupportsIPv6)
            return null;
        foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
        foreach (var unicast in network.GetIPProperties().UnicastAddresses)
        {
            IPAddress address = unicast.Address;
            if (!address.IsIPv6LinkLocal || address.ScopeId == 0 ||
                unicast.DuplicateAddressDetectionState != DuplicateAddressDetectionState.Preferred)
                continue;
            try
            {
                using var socket = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp);
                socket.Bind(new IPEndPoint(address, 0));
                return address;
            }
            catch (SocketException exception) when (exception.SocketErrorCode is
                SocketError.AddressNotAvailable or SocketError.NetworkDown or SocketError.AddressFamilyNotSupported)
            {
                // This interface cannot currently supply a local fixture.
            }
        }
        return null;
    }
}
