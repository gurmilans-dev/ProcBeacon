using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ProcBeacon.Core.Diagnostics;

namespace ProcBeacon.Windows.Diagnostics;

/// <summary>Explicit, one-at-a-time loopback attempts. No discovery, DNS, redirects or ambient credentials.</summary>
public sealed class LocalEndpointProbe : ILocalEndpointProbe
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Func<TcpClient, IPAddress, int, CancellationToken, ValueTask> _connect;
    public LocalEndpointProbe() : this((client, address, port, token) => client.ConnectAsync(address, port, token)) { }
    internal LocalEndpointProbe(Func<TcpClient, IPAddress, int, CancellationToken, ValueTask> connect) => _connect = connect;
    public async Task<LocalProbeResult> RunAsync(LocalProbeRequest request, CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.UtcNow;
        long timestamp = Stopwatch.GetTimestamp();
        LocalProbeResult Result(LocalProbeOutcome outcome, int? status = null) =>
            new(request, started, Stopwatch.GetElapsedTime(timestamp), outcome, status);
        if (!request.IsValid) return Result(LocalProbeOutcome.InvalidTarget);
        if (!_gate.Wait(0)) return Result(LocalProbeOutcome.Busy);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(request.Timeout);
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            if (request.Kind == LocalProbeKind.Tcp)
            {
                using var socket = new TcpClient(request.GetLoopbackAddress().AddressFamily);
                await _connect(socket, request.GetLoopbackAddress(), request.Port, deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                return Result(LocalProbeOutcome.Connected);
            }
            using var handler = new SocketsHttpHandler
            {
                UseProxy = false, Proxy = null, UseCookies = false, Credentials = null,
                AllowAutoRedirect = false, PreAuthenticate = false, MaxConnectionsPerServer = 1,
                MaxResponseHeadersLength = 16, ConnectTimeout = request.Timeout,
                MaxResponseDrainSize = 0, ResponseDrainTimeout = TimeSpan.Zero,
                AutomaticDecompression = DecompressionMethods.None,
                // Preserve certificate/name/trust validation without AIA or revocation network requests.
                SslOptions = new SslClientAuthenticationOptions
                {
                    CertificateChainPolicy = new X509ChainPolicy
                    {
                        DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck,
                        TrustMode = X509ChainTrustMode.System, VerificationFlags = X509VerificationFlags.NoFlag,
                        ApplicationPolicy = { new Oid("1.3.6.1.5.5.7.3.1") }
                    }
                },
                // Even connection establishment is pinned to the validated literal, with no name resolution.
                ConnectCallback = async (_, token) =>
                {
                    var socket = new Socket(request.GetLoopbackAddress().AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                    try { await socket.ConnectAsync(new IPEndPoint(request.GetLoopbackAddress(), request.Port), token).ConfigureAwait(false); return new NetworkStream(socket, ownsSocket: true); }
                    catch { socket.Dispose(); throw; }
                }
            };
            using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            string host = request.Address == "::1" ? "[::1]" : "127.0.0.1";
            using var message = new HttpRequestMessage(HttpMethod.Head,
                $"{(request.Kind == LocalProbeKind.Https ? "https" : "http")}://{host}:{request.Port}/")
            { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
            message.Headers.ConnectionClose = true;
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            int status = (int)response.StatusCode;
            return Result(status is >= 300 and <= 399 ? LocalProbeOutcome.RedirectNotFollowed : LocalProbeOutcome.HttpResponse, status);
        }
        catch (OperationCanceledException) { return Result(cancellationToken.IsCancellationRequested ? LocalProbeOutcome.Cancelled : LocalProbeOutcome.Timeout); }
        catch (HttpRequestException error) when (error.HttpRequestError == HttpRequestError.SecureConnectionError) { return Result(LocalProbeOutcome.TlsError); }
        catch (HttpRequestException error) { return Result(error.InnerException is SocketException socket ? SocketOutcome(socket) : LocalProbeOutcome.ConnectionError); }
        catch (SocketException error) { return Result(SocketOutcome(error)); }
        catch (System.Security.Authentication.AuthenticationException) { return Result(LocalProbeOutcome.TlsError); }
        catch (System.IO.IOException) { return Result(LocalProbeOutcome.ConnectionError); }
        finally { _gate.Release(); }
    }
    private static LocalProbeOutcome SocketOutcome(SocketException error) => error.SocketErrorCode switch
    { SocketError.ConnectionRefused => LocalProbeOutcome.Refused, SocketError.TimedOut => LocalProbeOutcome.Timeout, _ => LocalProbeOutcome.ConnectionError };
}
