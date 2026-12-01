using System.Net;
using System.Net.Security;
using System.Formats.Asn1;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using ProcBeacon.Core.Diagnostics;
using ProcBeacon.Windows.Diagnostics;

namespace ProcBeacon.Windows.Tests;

public sealed class LocalEndpointProbeTests
{
    [Theory]
    [InlineData("127.0.0.1")] [InlineData("::1")]
    public async Task RealTcpConnectionUsesTheExactLoopback(string address)
    {
        await using var server = new LocalServer(address);
        var result = await new LocalEndpointProbe().RunAsync(new(address, server.Port, LocalProbeKind.Tcp, TimeSpan.FromSeconds(3)), default);
        Assert.Equal(LocalProbeOutcome.Connected, result.Outcome); Assert.True(result.Elapsed >= TimeSpan.Zero);
    }
    [Theory]
    [InlineData(200)] [InlineData(404)] [InlineData(500)] [InlineData(401)] [InlineData(302)]
    public async Task RealHeadResponseIsNotAnApplicationHealthClaimAndNeverExposesHeadersOrBody(int status)
    {
        const string canary = "CANARY-DO-NOT-EXPOSE";
        await using var server = new LocalServer("127.0.0.1", $"HTTP/1.1 {status} Fixture\r\nLocation: https://example.invalid/{canary}\r\nWWW-Authenticate: Basic realm=fixture\r\nSet-Cookie: fixture={canary}\r\nContent-Length: {canary.Length}\r\nConnection: close\r\n\r\n{canary}");
        var result = await new LocalEndpointProbe().RunAsync(new("127.0.0.1", server.Port, LocalProbeKind.Http, TimeSpan.FromSeconds(3)), default);
        Assert.Equal(status, result.StatusCode);
        Assert.Equal(status == 302 ? LocalProbeOutcome.RedirectNotFollowed : LocalProbeOutcome.HttpResponse, result.Outcome);
        string request = await server.Request.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.StartsWith("HEAD / HTTP/1.1", request);
        Assert.DoesNotContain("Authorization:", request, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Cookie:", request, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Proxy-Authorization:", request, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(canary, JsonSerializer.Serialize(result));
        Assert.Equal(1, server.Connections);
    }
    [Fact] public async Task RedirectToAnotherLocalServerIsAlsoNotFollowed()
    {
        await using var trap = new LocalServer("127.0.0.1");
        await using var server = new LocalServer("127.0.0.1", $"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:{trap.Port}/secret\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        var result = await new LocalEndpointProbe().RunAsync(new("127.0.0.1", server.Port, LocalProbeKind.Http, TimeSpan.FromSeconds(3)), default);
        Assert.Equal(LocalProbeOutcome.RedirectNotFollowed, result.Outcome); Assert.Equal(0, trap.Connections);
    }
    [Fact] public async Task RealHttpTimeoutCancellationAndConcurrentAdmissionAreBounded()
    {
        await using var server = new LocalServer("127.0.0.1");
        var probe = new LocalEndpointProbe();
        var request = new LocalProbeRequest("127.0.0.1", server.Port, LocalProbeKind.Http, TimeSpan.FromMilliseconds(200));
        Assert.Equal(LocalProbeOutcome.Timeout, (await probe.RunAsync(request, default)).Outcome);
        using var cancel = new CancellationTokenSource();
        var pending = probe.RunAsync(request with { Timeout = TimeSpan.FromSeconds(3) }, cancel.Token);
        Assert.Equal(LocalProbeOutcome.Busy, (await probe.RunAsync(request, default)).Outcome);
        cancel.Cancel(); Assert.Equal(LocalProbeOutcome.Cancelled, (await pending).Outcome);
    }
    [Fact] public async Task RealTlsRejectsAnUntrustedCertificateWithoutInstallingOrBypassingIt()
    {
        await using var server = new LocalServer("127.0.0.1", tls: true);
        var result = await new LocalEndpointProbe().RunAsync(new("127.0.0.1", server.Port, LocalProbeKind.Https, TimeSpan.FromSeconds(3)), default);
        Assert.Equal(LocalProbeOutcome.TlsError, result.Outcome);
    }
    [Fact] public async Task ClosedLoopbackPortReportsRefusalAndInvalidTargetsNeverConnect()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); int port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        var probe = new LocalEndpointProbe();
        Assert.Equal(LocalProbeOutcome.Refused, (await probe.RunAsync(new("127.0.0.1", port, LocalProbeKind.Tcp, TimeSpan.FromSeconds(3)), default)).Outcome);
        Assert.Equal(LocalProbeOutcome.InvalidTarget, (await probe.RunAsync(new("example.invalid", port, LocalProbeKind.Http, TimeSpan.FromSeconds(3)), default)).Outcome);
    }
    [Fact] public async Task RealTlsDoesNotDownloadAMissingIssuerFromCertificateAia()
    {
        await using var trap = new LocalServer("127.0.0.1", "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        await using var server = new LocalServer("127.0.0.1", tls: true, aiaPort: trap.Port);
        var result = await new LocalEndpointProbe().RunAsync(new("127.0.0.1", server.Port, LocalProbeKind.Https, TimeSpan.FromSeconds(3)), default);
        Assert.Equal(LocalProbeOutcome.TlsError, result.Outcome); Assert.Equal(0, trap.Connections);
    }
    [Fact] public async Task DeterministicTcpTimeoutSeamExercisesTheRealDeadlineAndCancellationLogic()
    {
        // A loopback SYN normally succeeds/refuses immediately; a stalled connector is simulated explicitly.
        var probe = new LocalEndpointProbe(async (_, _, _, token) => await Task.Delay(Timeout.Infinite, token));
        var request = new LocalProbeRequest("127.0.0.1", 5173, LocalProbeKind.Tcp, TimeSpan.FromMilliseconds(100));
        Assert.Equal(LocalProbeOutcome.Timeout, (await probe.RunAsync(request, default)).Outcome);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Assert.Equal(LocalProbeOutcome.Cancelled, (await probe.RunAsync(request, cancel.Token)).Outcome);
    }
    private sealed class LocalServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop = new(TimeSpan.FromSeconds(15));
        private readonly Task _worker;
        private readonly X509Certificate2? _certificate;
        public TaskCompletionSource<string> Request { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Port { get; }
        public int Connections;
        public LocalServer(string address, string? response = null, bool tls = false, int? aiaPort = null)
        {
            if (tls)
            {
                using var rsa = RSA.Create(2048);
                var csr = new CertificateRequest("CN=ProcBeacon-test-only", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var san = new SubjectAlternativeNameBuilder(); san.AddIpAddress(IPAddress.Loopback); csr.CertificateExtensions.Add(san.Build());
                if (aiaPort.HasValue)
                {
                    // A unique, untrusted issuer deliberately omitted from the server chain. No trust-store writes.
                    using var issuerKey = RSA.Create(2048);
                    var issuerRequest = new CertificateRequest("CN=MissingIssuer-" + Guid.NewGuid().ToString("N"), issuerKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                    issuerRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
                    using var issuer = issuerRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(2));
                    var aia = new AsnWriter(AsnEncodingRules.DER); aia.PushSequence(); aia.PushSequence();
                    aia.WriteObjectIdentifier("1.3.6.1.5.5.7.48.2");
                    aia.WriteCharacterString(UniversalTagNumber.IA5String, $"http://127.0.0.1:{aiaPort}/issuer.cer", new Asn1Tag(TagClass.ContextSpecific, 6));
                    aia.PopSequence(); aia.PopSequence(); csr.CertificateExtensions.Add(new X509Extension("1.3.6.1.5.5.7.1.1", aia.Encode(), false));
                    using var leaf = csr.Create(issuer, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), RandomNumberGenerator.GetBytes(16));
                    _certificate = leaf.CopyWithPrivateKey(rsa);
                }
                else _certificate = csr.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            }
            _listener = new(IPAddress.Parse(address), 0);
            if (address == "::1") _listener.Server.DualMode = false;
            _listener.Start(); Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _worker = Task.Run(async () =>
            {
                try
                {
                    while (!_stop.IsCancellationRequested)
                    {
                        using var client = await _listener.AcceptTcpClientAsync(_stop.Token); Interlocked.Increment(ref Connections);
                        using var stream = client.GetStream();
                        if (tls)
                        {
                            using var ssl = new SslStream(stream, leaveInnerStreamOpen: true);
                            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificateContext = SslStreamCertificateContext.Create(_certificate!, [], offline: true), EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }, _stop.Token);
                            continue;
                        }
                        if (response is null) { await Task.Delay(Timeout.Infinite, _stop.Token); continue; }
                        var buffer = new byte[8192]; int count = 0;
                        while (count < buffer.Length)
                        {
                            int read = await stream.ReadAsync(buffer.AsMemory(count), _stop.Token); if (read == 0) break; count += read;
                            if (Encoding.ASCII.GetString(buffer, 0, count).Contains("\r\n\r\n", StringComparison.Ordinal)) break;
                        }
                        Request.TrySetResult(Encoding.ASCII.GetString(buffer, 0, count));
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(response), _stop.Token);
                    }
                }
                catch (Exception e) when (e is OperationCanceledException or SocketException or System.IO.IOException or AuthenticationException) { }
            });
        }
        public async ValueTask DisposeAsync() { _stop.Cancel(); _listener.Stop(); await _worker; _certificate?.Dispose(); _stop.Dispose(); }
    }
}
