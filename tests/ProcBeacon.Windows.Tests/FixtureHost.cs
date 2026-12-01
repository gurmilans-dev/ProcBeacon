using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace ProcBeacon.Windows.Tests;

// The test assembly doubles as a child fixture host. It never terminates another process.
internal static class FixtureHost
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--managed") return await ManagedAsync(args);
        if (args.Length != 2 || args[0] != "--fixture")
            return 2;
        if (args[1] == "control")
        {
            Console.WriteLine(JsonSerializer.Serialize(new FixtureInfo(Environment.ProcessId, 0, 0, 0)));
            await Console.Out.FlushAsync();
            await Console.In.ReadLineAsync();
            return 0;
        }
        IPAddress address = args[1] == "ipv6" ? IPAddress.IPv6Loopback : IPAddress.Loopback;
        var listener = new TcpListener(address, 0);
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            listener.Server.DualMode = false;
        listener.Start();
        try
        {
            using var udp = new UdpClient(address.AddressFamily);
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
                udp.Client.DualMode = false;
            udp.Client.Bind(new IPEndPoint(address, 0));
            using var client = new TcpClient(address.AddressFamily);
            Task<TcpClient> accept = listener.AcceptTcpClientAsync();
            await client.ConnectAsync(address, ((IPEndPoint)listener.LocalEndpoint).Port);
            using var server = await accept;
            Console.WriteLine(JsonSerializer.Serialize(new FixtureInfo(Environment.ProcessId,
                ((IPEndPoint)listener.LocalEndpoint).Port, ((IPEndPoint)udp.Client.LocalEndPoint!).Port,
                ((IPEndPoint)client.Client.LocalEndPoint!).Port)));
            await Console.Out.FlushAsync();
            // Normal cooperative shutdown or stdin EOF. There is no Kill/TerminateProcess path.
            await Console.In.ReadLineAsync();
            return 0;
        }
        finally { listener.Stop(); }
    }
    private static async Task<int> ManagedAsync(string[] args)
    {
        if (args[1] == "echo") { Console.WriteLine(JsonSerializer.Serialize(new { Arguments = args.Skip(2).ToArray(), Directory = Environment.CurrentDirectory })); return 17; }
        if (args[1] == "flood")
        {
            await Task.WhenAll(Task.Run(() => { for (int i = 0; i < 2000; i++) Console.Out.WriteLine("OUT-" + i + new string('o', 160)); Console.Out.Write(new string('x', 20000)); }),
                Task.Run(() => { for (int i = 0; i < 2000; i++) Console.Error.WriteLine("ERR-" + i + new string('e', 160)); }));
            return 7;
        }
        if (args.Length != 3) return 2;
        if (args[1] is "parent" or "launcher")
        {
            var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add(typeof(FixtureHost).Assembly.Location); start.ArgumentList.Add("--managed"); start.ArgumentList.Add("hold"); start.ArgumentList.Add(args[2]);
            using var child = System.Diagnostics.Process.Start(start)!;
            Console.WriteLine("CHILD:" + child.Id); await Console.Out.FlushAsync();
            if (args[1] == "launcher") return 0;
        }
        Console.Write("READY"); await Console.Out.FlushAsync();
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (!File.Exists(args[2]) && deadline.Elapsed < TimeSpan.FromSeconds(15)) await Task.Delay(30);
        return 0;
    }
}

internal sealed record FixtureInfo(int ProcessId, int TcpPort, int UdpPort, int ClientPort);
