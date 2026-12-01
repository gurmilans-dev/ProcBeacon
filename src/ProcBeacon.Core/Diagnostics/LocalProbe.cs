using System.Net;

namespace ProcBeacon.Core.Diagnostics;

public enum LocalProbeKind { Tcp, Http, Https }
public enum LocalProbeOutcome { Connected, HttpResponse, RedirectNotFollowed, Refused, Timeout, Cancelled, TlsError, ConnectionError, InvalidTarget, Busy }
public sealed record LocalProbeRequest(string Address, int Port, LocalProbeKind Kind, TimeSpan Timeout)
{
    public bool IsValid => (Address == "127.0.0.1" || Address == "::1") && Port is >= 1 and <= 65535 &&
        Enum.IsDefined(Kind) && Timeout >= TimeSpan.FromMilliseconds(100) && Timeout <= TimeSpan.FromSeconds(10);
    public IPAddress GetLoopbackAddress() => IPAddress.Parse(Address);
}

// Deliberately no body, headers, URI supplied by a server or raw exception text.
public sealed record LocalProbeResult(LocalProbeRequest Request, DateTimeOffset StartedAt, TimeSpan Elapsed,
    LocalProbeOutcome Outcome, int? StatusCode = null);
public interface ILocalEndpointProbe
{
    Task<LocalProbeResult> RunAsync(LocalProbeRequest request, CancellationToken cancellationToken);
}
