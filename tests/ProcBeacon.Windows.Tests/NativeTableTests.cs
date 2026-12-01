using System.Buffers.Binary;
using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using ProcBeacon.Core.Models;
using ProcBeacon.Windows.Interop;

namespace ProcBeacon.Windows.Tests;

public sealed class NativeTableTests
{
    [Fact]
    public void TcpIpv4DecodesNetworkOrderPortsAndBothAddresses()
    {
        byte[] table = new byte[28];
        U32(table, 0, 1);
        U32(table, 4, (uint)TcpState.Established);
        IPAddress.Parse("127.2.3.4").GetAddressBytes().CopyTo(table, 8);
        Port(table, 12, 0x1234);
        IPAddress.Parse("10.20.30.40").GetAddressBytes().CopyTo(table, 16);
        Port(table, 20, 65535);
        U32(table, 24, 4321);
        var row = Assert.Single(EndpointTableParser.Parse(table, TransportProtocol.Tcp, AddressFamily.InterNetwork));
        Assert.Equal(0x1234, row.LocalPort);
        Assert.Equal(65535, row.RemotePort);
        Assert.Equal(IPAddress.Parse("127.2.3.4"), row.LocalAddress);
        Assert.Equal(IPAddress.Parse("10.20.30.40"), row.RemoteAddress);
        Assert.Equal(4321, row.OwnerProcessId);
        Assert.Equal(TcpState.Established, row.State);
    }

    [Fact]
    public void TcpIpv6DecodesNativeDwordScopeIds()
    {
        byte[] table = new byte[60];
        U32(table, 0, 1);
        IPAddress.Parse("fe80::1234").GetAddressBytes().CopyTo(table, 4);
        U32(table, 20, 7);
        Port(table, 24, 513);
        IPAddress.Parse("fe80::abcd").GetAddressBytes().CopyTo(table, 28);
        U32(table, 44, 9);
        Port(table, 48, 50001);
        U32(table, 52, (uint)TcpState.CloseWait);
        U32(table, 56, 42);
        var row = Assert.Single(EndpointTableParser.Parse(table, TransportProtocol.Tcp, AddressFamily.InterNetworkV6));
        Assert.Equal(7, row.LocalAddress.ScopeId);
        Assert.Equal(9, row.RemoteAddress!.ScopeId);
        Assert.Equal(513, row.LocalPort);
        Assert.Equal(50001, row.RemotePort);
        Assert.Equal(TcpState.CloseWait, row.State);
        Assert.Equal(42, row.OwnerProcessId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UdpRowsHaveNeitherStateNorRemoteAndZeroPidIsUnavailable(bool ipv6)
    {
        byte[] table = new byte[4 + (ipv6 ? 28 : 12)];
        U32(table, 0, 1);
        (ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback).GetAddressBytes().CopyTo(table, 4);
        Port(table, ipv6 ? 24 : 8, 49153);
        var row = Assert.Single(EndpointTableParser.Parse(table, TransportProtocol.Udp,
            ipv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork));
        Assert.Equal(49153, row.LocalPort);
        Assert.Null(row.State);
        Assert.Null(row.RemoteAddress);
        Assert.Null(row.RemotePort);
        Assert.Null(row.OwnerProcessId);
    }

    [Fact]
    public void ListenerRemoteFieldsAreIgnored()
    {
        byte[] table = new byte[28];
        U32(table, 0, 1);
        U32(table, 4, (uint)TcpState.Listen);
        U32(table, 16, 0xffffffff);
        Port(table, 20, 65000);
        var row = Assert.Single(EndpointTableParser.Parse(table, TransportProtocol.Tcp, AddressFamily.InterNetwork));
        Assert.Null(row.RemoteAddress);
        Assert.Null(row.RemotePort);
    }

    [Fact]
    public void MultipleRowsUseTheNativeStrideAndUnknownStatesArePreserved()
    {
        byte[] table = new byte[52];
        U32(table, 0, 2);
        U32(table, 4, 100); // a native state outside the familiar TCP state machine
        Port(table, 12, 256);
        Port(table, 36, 257);
        U32(table, 48, 52);
        var rows = EndpointTableParser.Parse(table, TransportProtocol.Tcp, AddressFamily.InterNetwork);
        Assert.Equal(2, rows.Count);
        Assert.Equal((TcpState)100, rows[0].State);
        Assert.Equal(256, rows[0].LocalPort);
        Assert.Equal(257, rows[1].LocalPort);
        Assert.Equal(52, rows[1].OwnerProcessId);
    }

    [Fact]
    public void InvalidNativeTablesAreRejected()
    {
        Assert.Throws<InvalidDataException>(() => EndpointTableParser.Parse([], TransportProtocol.Tcp, AddressFamily.InterNetwork));
        byte[] table = new byte[4];
        U32(table, 0, uint.MaxValue);
        Assert.Throws<InvalidDataException>(() => EndpointTableParser.Parse(table, TransportProtocol.Udp, AddressFamily.InterNetworkV6));
    }

    [Fact]
    public void ReaderRetriesIfTheTableGrowsAndReturnsTheNewBuffer()
    {
        int calls = 0;
        uint Query(IntPtr buffer, ref uint size)
        {
            calls++;
            if (buffer == IntPtr.Zero) { size = 4; return 122; }
            if (size == 4) { size = 16; return 122; }
            Marshal.Copy(new byte[16], 0, buffer, 16);
            return 0;
        }
        Assert.Equal(16, NativeTableReader.Read(Query, CancellationToken.None).Length);
        Assert.Equal(3, calls);
    }

    [Fact]
    public void ReaderBoundsRetriesAndPreservesNativeErrors()
    {
        uint Growing(IntPtr buffer, ref uint size) { size += 4; return 122; }
        Assert.Equal(1237, Assert.Throws<Win32Exception>(() =>
            NativeTableReader.Read(Growing, CancellationToken.None)).NativeErrorCode);
        uint Denied(IntPtr buffer, ref uint size) => 5;
        Assert.Equal(5, Assert.Throws<Win32Exception>(() =>
            NativeTableReader.Read(Denied, CancellationToken.None)).NativeErrorCode);
    }

    [Fact]
    public void CancellationDuringTheFinalNativeReadMustNotReturnASuccessfulBuffer()
    {
        using var cancellation = new CancellationTokenSource();
        uint Query(IntPtr buffer, ref uint size)
        {
            size = 4;
            if (buffer == IntPtr.Zero)
                return 122;
            Marshal.WriteInt32(buffer, 0);
            cancellation.Cancel();
            return 0;
        }
        Assert.ThrowsAny<OperationCanceledException>(() =>
            NativeTableReader.Read(Query, cancellation.Token));
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(3u)]
    [InlineData(uint.MaxValue)]
    public void ReaderRejectsInvalidAllocationSizesBeforeAllocating(uint invalidSize)
    {
        uint Query(IntPtr buffer, ref uint size) { size = invalidSize; return 122; }
        Assert.Throws<InvalidDataException>(() => NativeTableReader.Read(Query, CancellationToken.None));
    }

    [Fact]
    public void ReaderRejectsSuccessfulCallsThatReportMoreThanAllocated()
    {
        uint Query(IntPtr buffer, ref uint size)
        {
            if (buffer == IntPtr.Zero) { size = 4; return 122; }
            Marshal.WriteInt32(buffer, 0);
            size = 8;
            return 0;
        }
        Assert.Throws<InvalidDataException>(() => NativeTableReader.Read(Query, CancellationToken.None));
    }

    [Fact]
    public void CancellationDuringSizingPreventsTheDataCall()
    {
        using var cancellation = new CancellationTokenSource();
        int calls = 0;
        uint Query(IntPtr buffer, ref uint size)
        {
            calls++;
            size = 4;
            cancellation.Cancel();
            return 122;
        }
        Assert.ThrowsAny<OperationCanceledException>(() => NativeTableReader.Read(Query, cancellation.Token));
        Assert.Equal(1, calls);
    }

    private static void U32(byte[] table, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(offset), value);

    private static void Port(byte[] table, int offset, ushort port)
    {
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(offset), port);
        // Upper DWORD bytes have no port meaning; they must not leak into the decoded value.
        table[offset + 2] = 0xaa;
        table[offset + 3] = 0xbb;
    }
}
