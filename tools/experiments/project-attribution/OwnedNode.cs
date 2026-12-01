using System.Diagnostics;
using ProcBeacon.Core.Models;

namespace ProcBeacon.AttributionExperiment;

// This is a fixture factory, not a product launch API. No arbitrary PID mode exists.
internal sealed class OwnedNode : IAsyncDisposable
{
    private readonly Process _process;
    private readonly Task _stderrDrain;
    private bool _disposed;
    private OwnedNode(Process process)
    {
        _process = process;
        _stderrDrain = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
    }
    internal ProcessIdentity Identity { get; private set; }
    internal int Id => Identity.ProcessId;
    internal bool Active => !_disposed && !_process.HasExited;
    internal bool CleanupConfirmed { get; private set; }
    internal static async Task<OwnedNode> StartAsync(string executable, string fixture, string directory, bool relative, string canary)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add(relative ? Path.GetFileName(fixture) : fixture);
        start.ArgumentList.Add("--fixture-token"); start.ArgumentList.Add(canary);
        var process = new Process { StartInfo = start };
        if (!process.Start()) { process.Dispose(); throw new InvalidOperationException("FixtureStartFailed"); }
        var owned = new OwnedNode(process);
        try
        {
            owned.Identity = NativeProbe.ReadCreatedHandle(process.SafeHandle);
            string? ready = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
            if (ready != "E1_READY") throw new InvalidOperationException("FixtureDidNotBecomeReady");
            return owned;
        }
        catch { await owned.DisposeAsync(); throw; }
    }
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (!_process.HasExited)
            {
                try { await _process.StandardInput.WriteLineAsync("quit"); await _process.StandardInput.FlushAsync(); }
                catch (IOException) { }
                _process.StandardInput.Close();
            }
            CleanupConfirmed = await NativeProbe.WaitForExitSignalAsync(_process.SafeHandle, TimeSpan.FromSeconds(10));
            if (!CleanupConfirmed) throw new TimeoutException("ControlledFixtureExitNotSignaled");
            await _stderrDrain;
        }
        finally { _process.Dispose(); }
    }
    internal const string Script = """
        'use strict';
        process.stdout.write('E1_READY\n');
        let buffer = '';
        process.stdin.setEncoding('utf8');
        process.stdin.on('data', chunk => {
          buffer += chunk;
          if (buffer.includes('quit\n') || buffer.includes('quit\r\n')) process.exit(0);
        });
        process.stdin.on('end', () => process.exit(0));
        // Safety deadline belongs to this innocuous fixture; no OS termination API.
        setTimeout(() => process.exit(0), 60000).unref();
        """;
}
