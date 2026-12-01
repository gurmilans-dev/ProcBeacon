using System.Globalization;
using System.Net.Sockets;

namespace ProcBeacon.App.ViewModels;

public enum ProtocolFilter { All, Tcp, Udp }
public enum IpFamilyFilter { All, Ipv4, Ipv6 }

public static class PortFilter
{
    public static bool Matches(PortRowViewModel row, string? search, ProtocolFilter protocol, IpFamilyFilter family)
    {
        if (protocol == ProtocolFilter.Tcp && row.Protocol != "TCP" ||
            protocol == ProtocolFilter.Udp && row.Protocol != "UDP") return false;
        if (family == IpFamilyFilter.Ipv4 && row.Family != AddressFamily.InterNetwork ||
            family == IpFamilyFilter.Ipv6 && row.Family != AddressFamily.InterNetworkV6) return false;
        string query = search?.Trim() ?? string.Empty;
        if (query.Length == 0) return true;
        if (query.StartsWith("pid:", StringComparison.OrdinalIgnoreCase))
            return int.TryParse(query.AsSpan(4).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int pid)
                && row.ProcessId == pid;
        if (query.StartsWith("port:", StringComparison.OrdinalIgnoreCase))
            return int.TryParse(query.AsSpan(5).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port)
                && (row.LocalPort == port || row.RemotePort == port);
        if (int.TryParse(query, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
            return row.LocalPort == number || row.RemotePort == number || row.ProcessId == number;
        return row.ProcessName?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
    }
}
