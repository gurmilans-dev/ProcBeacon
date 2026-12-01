using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ProcBeacon.Core.Models;

namespace ProcBeacon.Core.Tests;

public sealed class EndpointFilterTests
{
    private static readonly NetworkEndpoint Endpoint = new(TransportProtocol.Tcp,
        IPAddress.Loopback, 54321, IPAddress.Loopback, 12345, TcpState.Established, 42);

    [Fact]
    public void CombinedFiltersMatchOnlyTheLocalPortAndOwner()
    {
        Assert.True(new EndpointFilter(54321, 42, TransportProtocol.Tcp, AddressFamily.InterNetwork).Matches(Endpoint));
        Assert.False(new EndpointFilter(localPort: 12345).Matches(Endpoint));
        Assert.False(new EndpointFilter(processId: 41).Matches(Endpoint));
        Assert.False(new EndpointFilter(protocol: TransportProtocol.Udp).Matches(Endpoint));
        Assert.False(new EndpointFilter(addressFamily: AddressFamily.InterNetworkV6).Matches(Endpoint));
        Assert.True(new EndpointFilter().Matches(Endpoint));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(65536)]
    public void InvalidPortsAreRejected(int port) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new EndpointFilter(localPort: port));

    [Fact]
    public void InvalidOtherFiltersAreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new EndpointFilter(processId: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new EndpointFilter(protocol: (TransportProtocol)88));
        Assert.Throws<ArgumentOutOfRangeException>(() => new EndpointFilter(addressFamily: AddressFamily.Unix));
    }

    [Fact]
    public void UnknownOwnerDoesNotMatchAPid()
    {
        Assert.False(new EndpointFilter(processId: 0).Matches(Endpoint with { OwnerProcessId = null }));
    }

    [Fact]
    public void EmptyResultsDifferFromIncompleteResultsAndInputsAreCopied()
    {
        List<CollectionIssue> issues = [];
        var empty = new CollectionResult<NetworkEndpoint>([], issues, DateTimeOffset.UtcNow);
        issues.Add(new("TCP/IPv4", CollectionIssueKind.AccessDenied, "Denied", NativeErrorCode: 5));
        Assert.True(empty.IsComplete);
        Assert.Empty(empty.Items);
        var incomplete = new CollectionResult<NetworkEndpoint>([], issues, DateTimeOffset.UtcNow);
        issues.Clear();
        Assert.False(incomplete.IsComplete);
        Assert.Single(incomplete.Issues);
    }
}
