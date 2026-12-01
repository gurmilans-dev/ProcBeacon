using System.ComponentModel;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ProcBeacon.Core.Collectors;
using ProcBeacon.Core.Models;
using ProcBeacon.Windows.Interop;

namespace ProcBeacon.Windows.Collectors;

public sealed class WindowsPortCollector : IPortCollector
{
    private readonly Func<TransportProtocol, AddressFamily, CancellationToken, byte[]> _readTable;

    public WindowsPortCollector() : this(ReadNativeTable) { }

    // Internal seam for deterministic native failures/undocumented states, without changing the public API.
    internal WindowsPortCollector(Func<TransportProtocol, AddressFamily, CancellationToken, byte[]> readTable) =>
        _readTable = readTable;

    public Task<CollectionResult<NetworkEndpoint>> CollectAsync(EndpointFilter? filter = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => Collect(filter ?? new EndpointFilter(), _readTable, cancellationToken), cancellationToken);

    private static CollectionResult<NetworkEndpoint> Collect(EndpointFilter filter,
        Func<TransportProtocol, AddressFamily, CancellationToken, byte[]> readTable, CancellationToken token)
    {
        var startedAt = DateTimeOffset.UtcNow;
        List<NetworkEndpoint> items = [];
        List<CollectionIssue> issues = [];
        foreach (var protocol in Enum.GetValues<TransportProtocol>())
        foreach (var family in new[] { AddressFamily.InterNetwork, AddressFamily.InterNetworkV6 })
        {
            token.ThrowIfCancellationRequested();
            if (filter.Protocol.HasValue && filter.Protocol != protocol ||
                filter.AddressFamily.HasValue && filter.AddressFamily != family)
                continue;
            string source = $"{protocol}/{(family == AddressFamily.InterNetwork ? "IPv4" : "IPv6")}";
            try
            {
                byte[] data = readTable(protocol, family, token);
                var rows = EndpointTableParser.Parse(data, protocol, family, token).Where(filter.Matches).ToArray();
                items.AddRange(rows);
                var unavailableStates = rows.Where(e => e.Protocol == TransportProtocol.Tcp &&
                    (e.State == TcpState.Unknown || e.State.HasValue && !Enum.IsDefined(e.State.Value)))
                    .GroupBy(e => e.State);
                foreach (var group in unavailableStates)
                    issues.Add(new($"{source}.State", CollectionIssueKind.InformationUnavailable,
                        $"Windows returned TCP state {(int)group.Key!.Value} for {group.Count()} endpoint(s). " +
                        "The native value was preserved; no state was inferred."));
            }
            catch (Win32Exception exception)
            {
                var kind = exception.NativeErrorCode switch { 5 => CollectionIssueKind.AccessDenied,
                    50 => CollectionIssueKind.Unsupported, _ => CollectionIssueKind.NativeError };
                issues.Add(new(source, kind, exception.Message, NativeErrorCode: exception.NativeErrorCode));
            }
            catch (InvalidDataException exception)
            {
                issues.Add(new(source, CollectionIssueKind.InvalidData, exception.Message));
            }
        }
        var sortedItems = items.OrderBy(e => e.Protocol).ThenBy(e => e.LocalPort)
            .ThenBy(e => e.LocalAddress.ToString()).ThenBy(e => e.OwnerProcessId).ToArray();
        token.ThrowIfCancellationRequested();
        return new(sortedItems, issues, startedAt);
    }

    private static byte[] ReadNativeTable(TransportProtocol protocol, AddressFamily family, CancellationToken token)
    {
        uint af = family == AddressFamily.InterNetwork ? 2u : 23u;
        uint Query(IntPtr buffer, ref uint size) => protocol == TransportProtocol.Tcp
            ? NativeMethods.GetExtendedTcpTable(buffer, ref size, false, af, 5, 0) // OWNER_PID_ALL
            : NativeMethods.GetExtendedUdpTable(buffer, ref size, false, af, 1, 0); // OWNER_PID
        return NativeTableReader.Read(Query, token);
    }
}
