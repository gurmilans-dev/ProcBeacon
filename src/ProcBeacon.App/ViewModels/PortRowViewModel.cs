using System.Net.NetworkInformation;
using System.Net.Sockets;
using CommunityToolkit.Mvvm.ComponentModel;
using ProcBeacon.App.Models;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.ViewModels;

public readonly record struct EndpointKey(TransportProtocol Protocol, string LocalAddress, int LocalPort,
    string? RemoteAddress, int? RemotePort, int? ProcessId);

public sealed class PortRowViewModel : ObservableObject
{
    private PortEntry _entry;
    public PortRowViewModel(PortEntry entry) => _entry = entry;
    public EndpointKey Key => new(Endpoint.Protocol, LocalAddress, LocalPort, Endpoint.RemoteAddress?.ToString(), RemotePort, ProcessId);
    public NetworkEndpoint Endpoint => _entry.Endpoint;
    public ProcessSnapshot? ObservedProcess => _entry.Process;
    public string Protocol => Endpoint.Protocol == TransportProtocol.Tcp ? "TCP" : "UDP";
    public AddressFamily Family => Endpoint.LocalAddress.AddressFamily;
    public string LocalAddress => Endpoint.LocalAddress.ToString();
    public int LocalPort => Endpoint.LocalPort;
    private bool HasMeaningfulRemote => Endpoint.Protocol == TransportProtocol.Tcp && Endpoint.State != TcpState.Listen;
    public string RemoteAddress => Endpoint.RemoteAddress?.ToString() ?? (HasMeaningfulRemote ? "n/d" : "—");
    public int? RemotePort => Endpoint.RemotePort;
    public string RemotePortText => RemotePort?.ToString() ?? (HasMeaningfulRemote ? "n/d" : "—");
    public int? ProcessId => Endpoint.OwnerProcessId;
    public string ProcessIdText => ProcessId?.ToString() ?? "n/d";
    public string? ProcessName => _entry.Process?.Name;
    public string ProcessNameText => ProcessName ?? "n/d";
    public string ProcessPath => _entry.Process?.ExecutablePath ?? "Percorso non disponibile";
    public bool HasStateAnomaly => Endpoint.Protocol == TransportProtocol.Tcp &&
        (Endpoint.State is null or TcpState.Unknown || !Enum.IsDefined(Endpoint.State.Value));
    public string StateText => Endpoint.Protocol == TransportProtocol.Udp ? "—" : Endpoint.State switch
    {
        null => "n/d",
        TcpState.Unknown => "Unknown",
        var state when !Enum.IsDefined(state.Value) => $"Unknown ({unchecked((uint)(int)state.Value)})",
        var state => state.Value.ToString()
    };
    public string StateDescription => Endpoint.Protocol == TransportProtocol.Udp
        ? "Non applicabile: UDP non ha uno stato TCP."
        : HasStateAnomaly
            ? $"Stato TCP non determinabile. Valore nativo: {(Endpoint.State.HasValue ? unchecked((uint)(int)Endpoint.State.Value).ToString() : "non disponibile")}. Nessuno stato è stato dedotto."
            : $"Stato restituito da Windows: {StateText}.";
    public string RemoteDescription => Endpoint.Protocol == TransportProtocol.Udp || Endpoint.State == TcpState.Listen
        ? "Non applicabile: UDP e listener TCP non hanno un endpoint remoto significativo."
        : "Valore restituito dalla tabella Windows; uno stato Unknown non viene interpretato come Listen.";
    public string LocalEndpointText => Family == AddressFamily.InterNetworkV6 ? $"[{LocalAddress}]:{LocalPort}" : $"{LocalAddress}:{LocalPort}";
    public string RemoteEndpointText => Endpoint.RemoteAddress is null ? RemoteAddress
        : Endpoint.RemoteAddress.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{RemoteAddress}]:{RemotePortText}" : $"{RemoteAddress}:{RemotePortText}";

    public void Update(PortEntry entry)
    {
        if (_entry == entry) return;
        var previous = new PortRowViewModel(_entry);
        _entry = entry;
        // Process memory/creation time are collected but are not displayed here.
        // Do not invalidate every cell and its automation peer when those fields change.
        NotifyChanged(nameof(Endpoint), previous.Endpoint, Endpoint);
        NotifyChanged(nameof(Key), previous.Key, Key);
        NotifyChanged(nameof(Protocol), previous.Protocol, Protocol);
        NotifyChanged(nameof(Family), previous.Family, Family);
        NotifyChanged(nameof(LocalAddress), previous.LocalAddress, LocalAddress);
        NotifyChanged(nameof(LocalPort), previous.LocalPort, LocalPort);
        NotifyChanged(nameof(RemoteAddress), previous.RemoteAddress, RemoteAddress);
        NotifyChanged(nameof(RemotePort), previous.RemotePort, RemotePort);
        NotifyChanged(nameof(RemotePortText), previous.RemotePortText, RemotePortText);
        NotifyChanged(nameof(ProcessId), previous.ProcessId, ProcessId);
        NotifyChanged(nameof(ProcessIdText), previous.ProcessIdText, ProcessIdText);
        NotifyChanged(nameof(ProcessName), previous.ProcessName, ProcessName);
        NotifyChanged(nameof(ProcessNameText), previous.ProcessNameText, ProcessNameText);
        NotifyChanged(nameof(ProcessPath), previous.ProcessPath, ProcessPath);
        NotifyChanged(nameof(HasStateAnomaly), previous.HasStateAnomaly, HasStateAnomaly);
        NotifyChanged(nameof(StateText), previous.StateText, StateText);
        NotifyChanged(nameof(StateDescription), previous.StateDescription, StateDescription);
        NotifyChanged(nameof(RemoteDescription), previous.RemoteDescription, RemoteDescription);
        NotifyChanged(nameof(LocalEndpointText), previous.LocalEndpointText, LocalEndpointText);
        NotifyChanged(nameof(RemoteEndpointText), previous.RemoteEndpointText, RemoteEndpointText);
    }

    private void NotifyChanged<T>(string property, T previous, T current)
    {
        if (!EqualityComparer<T>.Default.Equals(previous, current)) OnPropertyChanged(property);
    }
}
