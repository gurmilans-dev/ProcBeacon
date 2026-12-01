using System.Net.Sockets;

namespace ProcBeacon.Core.Models;

/// <summary>Port matches the LOCAL port; combined options are AND conditions.</summary>
public sealed class EndpointFilter
{
    public EndpointFilter(int? localPort = null, int? processId = null,
        TransportProtocol? protocol = null, AddressFamily? addressFamily = null)
    {
        if (localPort is < 0 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(localPort));
        if (processId is < 0)
            throw new ArgumentOutOfRangeException(nameof(processId));
        if (protocol.HasValue && !Enum.IsDefined(protocol.Value))
            throw new ArgumentOutOfRangeException(nameof(protocol));
        if (addressFamily.HasValue && addressFamily is not
            (System.Net.Sockets.AddressFamily.InterNetwork or System.Net.Sockets.AddressFamily.InterNetworkV6))
            throw new ArgumentOutOfRangeException(nameof(addressFamily));

        LocalPort = localPort;
        ProcessId = processId;
        Protocol = protocol;
        AddressFamily = addressFamily;
    }

    public int? LocalPort { get; }
    public int? ProcessId { get; }
    public TransportProtocol? Protocol { get; }
    public AddressFamily? AddressFamily { get; }

    public bool Matches(NetworkEndpoint endpoint) =>
        (!LocalPort.HasValue || endpoint.LocalPort == LocalPort) &&
        (!ProcessId.HasValue || endpoint.OwnerProcessId == ProcessId) &&
        (!Protocol.HasValue || endpoint.Protocol == Protocol) &&
        (!AddressFamily.HasValue || endpoint.LocalAddress.AddressFamily == AddressFamily);
}
