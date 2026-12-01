using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ProcBeacon.Core.Models;

namespace ProcBeacon.Windows.Interop;

internal static class EndpointTableParser
{
    internal static IReadOnlyList<NetworkEndpoint> Parse(byte[] buffer, TransportProtocol protocol,
        AddressFamily family, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool tcp = protocol == TransportProtocol.Tcp;
        bool ipv6 = family == AddressFamily.InterNetworkV6;
        // OWNER_PID rows consist only of DWORDs and UCHAR[16]: alignment is 4 on Windows x64.
        // Header: DWORD count; strides: TCP4=24, TCP6=56, UDP4=12, UDP6=28.
        int stride = (tcp, ipv6) switch { (true, false) => 24, (true, true) => 56,
            (false, false) => 12, (false, true) => 28 };
        if (buffer.Length < 4)
            throw new InvalidDataException("Missing native table header.");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(buffer);
        if (count > (buffer.Length - 4) / stride)
            throw new InvalidDataException("Native row count exceeds table buffer.");

        var endpoints = new List<NetworkEndpoint>(checked((int)count));
        for (int i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> row = buffer.AsSpan(4 + i * stride, stride);
            TcpState? state = tcp ? (TcpState)U32(row, ipv6 ? 48 : 0) : null;
            int localOffset = tcp && !ipv6 ? 4 : 0;
            IPAddress local = ipv6 ? V6(row, 0, 16) : new IPAddress(row.Slice(localOffset, 4));
            int localPort = Port(row, ipv6 ? 20 : localOffset + 4);
            IPAddress? remote = null;
            int? remotePort = null;
            // Windows says the remote fields of a listener have no meaning.
            if (tcp && state != TcpState.Listen)
            {
                remote = ipv6 ? V6(row, 24, 40) : new IPAddress(row.Slice(12, 4));
                remotePort = Port(row, ipv6 ? 44 : 16);
            }
            uint pid = U32(row, stride - 4);
            endpoints.Add(new(protocol, local, localPort, remote, remotePort, state,
                pid == 0 ? null : unchecked((int)pid)));
        }
        return endpoints;
    }

    // The port occupies the first two bytes of the DWORD, in network byte order.
    private static int Port(ReadOnlySpan<byte> row, int offset) =>
        BinaryPrimitives.ReadUInt16BigEndian(row.Slice(offset, 2));

    private static uint U32(ReadOnlySpan<byte> row, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(offset, 4));

    // Scope IDs are native DWORD interface indexes. Verified with real scoped sockets and
    // a Windows SDK C++ witness: the documentation's network-order wording does not match the ABI.
    private static IPAddress V6(ReadOnlySpan<byte> row, int addressOffset, int scopeOffset) =>
        new(row.Slice(addressOffset, 16), U32(row, scopeOffset));
}
