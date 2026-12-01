using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using ProcBeacon.Windows.Interop;

namespace ProcBeacon.Windows.Tests;

internal sealed class ControlledProcess(Process process, FixtureInfo info) : IAsyncDisposable
{
    internal Process Process { get; } = process;
    internal FixtureInfo Info { get; } = info;
    internal int ExpectedExitCode { get; set; }

    internal static async Task<ControlledProcess> StartAsync(bool ipv6 = false, bool openEndpoints = true)
    {
        // Resolve the exact runtime hosting testhost, so local SDK installations also work.
        string runtimeRoot = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
        string dotnet = Path.Combine(runtimeRoot, "dotnet.exe");
        var start = new ProcessStartInfo(dotnet)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("--fixture");
        start.ArgumentList.Add(!openEndpoints ? "control" : ipv6 ? "ipv6" : "ipv4");
        var child = Process.Start(start) ?? throw new InvalidOperationException("Fixture process did not start.");
        try
        {
            string? line = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (line is null)
                throw new InvalidOperationException($"Fixture exited: {await child.StandardError.ReadToEndAsync()}");
            var info = JsonSerializer.Deserialize<FixtureInfo>(line)
                ?? throw new InvalidOperationException("Invalid fixture response.");
            Assert.Equal(child.Id, info.ProcessId);
            return new(child, info);
        }
        catch
        {
            child.StandardInput.Close();
            Assert.Equal(0u, await Task.Run(() => ProcessControlNative.WaitForSingleObject(child.SafeHandle, 15000)));
            child.Dispose();
            throw;
        }
    }

    internal async Task StopAsync()
    {
        if (!Process.HasExited)
        {
            Process.StandardInput.Close();
        }
        // HasExited can read an exit code before the kernel object is signaled.
        // Tests of handle-based actions require this stronger postcondition, even on the early-exit branch.
        Assert.Equal(0u, await Task.Run(() => ProcessControlNative.WaitForSingleObject(Process.SafeHandle, 15000)));
        Assert.Equal(ExpectedExitCode, Process.ExitCode);
    }

    public async ValueTask DisposeAsync()
    {
        try { await StopAsync(); }
        finally { Process.Dispose(); }
    }
}
