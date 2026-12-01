using System.Net;
using System.Net.Sockets;

namespace ProcBeacon.Windows.Tests;

internal sealed class Ipv6FactAttribute : FactAttribute
{
    public Ipv6FactAttribute()
    {
        if (!Socket.OSSupportsIPv6)
        {
            Skip = "IPv6 is unavailable on this Windows host.";
            return;
        }
        try
        {
            using var socket = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp);
            socket.DualMode = false;
            socket.Bind(new IPEndPoint(IPAddress.IPv6Loopback, 0));
        }
        catch (SocketException exception) when (exception.SocketErrorCode is
            SocketError.AddressFamilyNotSupported or SocketError.AddressNotAvailable or SocketError.ProtocolNotSupported)
        {
            Skip = $"IPv6 loopback unavailable: {exception.SocketErrorCode}.";
        }
    }
}
