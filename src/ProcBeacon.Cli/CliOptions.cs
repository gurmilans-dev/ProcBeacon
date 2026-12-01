using System.Globalization;
using System.Net.Sockets;
using ProcBeacon.Core.Models;

namespace ProcBeacon.Cli;

internal sealed record CliOptions(bool Help, bool Processes, bool Json, EndpointFilter Filter)
{
    internal static CliOptions Parse(string[] args)
    {
        bool processes = false, json = false;
        int? port = null, pid = null;
        TransportProtocol? protocol = null;
        AddressFamily? family = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i++)
        {
            string option = args[i];
            if (!seen.Add(option))
                throw new ArgumentException($"Opzione ripetuta: {option}");
            string Value() => ++i < args.Length ? args[i] : throw new ArgumentException($"Valore mancante: {option}");
            switch (option)
            {
                case "--help" or "-h": return new(true, false, false, new());
                case "--processes": processes = true; break;
                case "--json": json = true; break;
                case "--port": port = Number(Value(), 65535, option); break;
                case "--pid": pid = Number(Value(), int.MaxValue, option); break;
                case "--protocol": protocol = Value().ToLowerInvariant() switch
                    { "tcp" => TransportProtocol.Tcp, "udp" => TransportProtocol.Udp,
                        _ => throw new ArgumentException("Protocollo atteso: tcp oppure udp.") }; break;
                case "--ipv4" or "--ipv6":
                    if (family.HasValue)
                        throw new ArgumentException("Specificare una sola famiglia IP.");
                    family = option == "--ipv4" ? AddressFamily.InterNetwork : AddressFamily.InterNetworkV6;
                    break;
                default: throw new ArgumentException($"Opzione sconosciuta: {option}");
            }
        }
        if (processes && (port.HasValue || protocol.HasValue || family.HasValue))
            throw new ArgumentException("--processes supporta --pid e --json; i filtri di rete richiedono la modalità endpoint.");
        return new(false, processes, json, new(port, pid, protocol, family));
    }

    private static int Number(string value, int max, string option) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number <= max
            ? number : throw new ArgumentException($"Valore non valido per {option}: {value}");
}
