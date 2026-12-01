using System.Net;
using System.Net.NetworkInformation;

namespace ProcBeacon.Core.Models;

public enum TransportProtocol
{
    Tcp,
    Udp
}

/// <summary>
/// A point-in-time OS table row. UDP and known TCP listeners have no remote endpoint.
/// Unknown or unnamed TCP states preserve the native numeric value without inference.
/// </summary>
public sealed record NetworkEndpoint(
    TransportProtocol Protocol,
    IPAddress LocalAddress,
    int LocalPort,
    IPAddress? RemoteAddress,
    int? RemotePort,
    TcpState? State,
    int? OwnerProcessId);
