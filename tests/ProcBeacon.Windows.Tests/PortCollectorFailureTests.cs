using System.Buffers.Binary;
using System.ComponentModel;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ProcBeacon.Core.Models;
using ProcBeacon.Windows.Collectors;
using ProcBeacon.Windows.Interop;

namespace ProcBeacon.Windows.Tests;

public sealed class PortCollectorFailureTests
{
    [Theory]
    [InlineData(0u)]
    [InlineData(13u)]
    [InlineData(100u)]
    [InlineData(uint.MaxValue)]
    public async Task UndocumentedStatesRemainAnomaliesAndNeverBecomeListen(uint state)
    {
        var collector = new WindowsPortCollector((_, _, _) => TcpRow(state));
        var result = await collector.CollectAsync(new(protocol: TransportProtocol.Tcp,
            addressFamily: AddressFamily.InterNetwork));
        var row = Assert.Single(result.Items);
        Assert.Equal(state, unchecked((uint)(int)row.State!.Value));
        Assert.NotEqual(TcpState.Listen, row.State);
        Assert.Equal(42, row.OwnerProcessId); // A known PID does not make the state reliable.
        Assert.Equal(0, row.RemotePort); // No listener inference from a zero remote endpoint.
        Assert.False(result.IsComplete);
        var issue = Assert.Single(result.Issues);
        Assert.Equal(CollectionIssueKind.InformationUnavailable, issue.Kind);
        Assert.Equal("Tcp/IPv4.State", issue.Source);
    }

    [Theory]
    [InlineData(5, CollectionIssueKind.AccessDenied)]
    [InlineData(50, CollectionIssueKind.Unsupported)]
    [InlineData(87, CollectionIssueKind.NativeError)]
    public async Task OneFailedTableKeepsOtherTablesAndCannotBeComplete(int error, CollectionIssueKind kind)
    {
        var collector = new WindowsPortCollector((protocol, family, _) =>
            protocol == TransportProtocol.Tcp && family == AddressFamily.InterNetwork
                ? throw new Win32Exception(error)
                : protocol == TransportProtocol.Udp && family == AddressFamily.InterNetwork ? UdpRow() : new byte[4]);
        var result = await collector.CollectAsync();
        Assert.Equal(TransportProtocol.Udp, Assert.Single(result.Items).Protocol);
        Assert.False(result.IsComplete);
        var issue = Assert.Single(result.Issues);
        Assert.Equal(kind, issue.Kind);
        Assert.Equal(error, issue.NativeErrorCode);
        Assert.Equal("Tcp/IPv4", issue.Source);
    }

    [Fact]
    public async Task MalformedTableIsReportedWithoutLosingReadableTables()
    {
        var collector = new WindowsPortCollector((protocol, family, _) =>
            protocol == TransportProtocol.Tcp && family == AddressFamily.InterNetwork ? [] :
            protocol == TransportProtocol.Udp && family == AddressFamily.InterNetwork ? UdpRow() : new byte[4]);
        var result = await collector.CollectAsync();
        Assert.Single(result.Items);
        Assert.False(result.IsComplete);
        Assert.Equal(CollectionIssueKind.InvalidData, Assert.Single(result.Issues).Kind);
    }

    [Fact]
    public async Task CancellationInTheLastTablePropagatesAsCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var collector = new WindowsPortCollector((protocol, family, _) =>
        {
            if (protocol == TransportProtocol.Udp && family == AddressFamily.InterNetworkV6)
                cancellation.Cancel();
            return new byte[4];
        });
        var task = collector.CollectAsync(cancellationToken: cancellation.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.True(task.IsCanceled);
    }

    [Fact]
    public void EvenAnEmptyTableHonorsAnAlreadyCancelledParserToken()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => EndpointTableParser.Parse(new byte[4],
            TransportProtocol.Tcp, AddressFamily.InterNetwork, cancellation.Token));
    }

    private static byte[] TcpRow(uint state)
    {
        byte[] data = new byte[28];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), state);
        data[8] = 127;
        data[11] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(12), 12345);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), 42);
        return data;
    }

    private static byte[] UdpRow()
    {
        byte[] data = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 1);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(8), 5353);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 42);
        return data;
    }
}
