using ProcBeacon.Core.Diagnostics;
namespace ProcBeacon.Core.Tests;
public sealed class LocalProbeRequestTests
{
    [Theory]
    [InlineData("127.0.0.1", true)] [InlineData("::1", true)]
    [InlineData("localhost", false)] [InlineData("127.1", false)] [InlineData("127.0.0.2", false)]
    [InlineData("0.0.0.0", false)] [InlineData("::", false)] [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("192.168.1.1", false)] [InlineData("https://127.0.0.1", false)] [InlineData("example.com", false)]
    public void OnlyExactLoopbackLiteralsAreAccepted(string address, bool valid) =>
        Assert.Equal(valid, new LocalProbeRequest(address, 5173, LocalProbeKind.Http, TimeSpan.FromSeconds(3)).IsValid);
    [Theory]
    [InlineData(0, 3000)] [InlineData(65536, 3000)] [InlineData(80, 0)] [InlineData(80, 10001)]
    public void PortAndTimeoutAreBounded(int port, int milliseconds) =>
        Assert.False(new LocalProbeRequest("127.0.0.1", port, LocalProbeKind.Tcp, TimeSpan.FromMilliseconds(milliseconds)).IsValid);
}
