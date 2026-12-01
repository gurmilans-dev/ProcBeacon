using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using ProcBeacon.Core.Sessions;

namespace ProcBeacon.App.Services;
public sealed record TaskRegistryLoad(TaskRegistry Registry, bool CanWrite, string Notice);
public interface ITaskRegistryStore
{
    Task<TaskRegistryLoad> LoadAsync(CancellationToken token);
    Task SaveAsync(TaskRegistry registry, CancellationToken token);
}
public sealed class TaskRegistryStore(string file) : ITaskRegistryStore
{
    internal Action<string, string, string> ReplaceFile { get; init; } = File.Replace;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _writable;
    private string? _fingerprint;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, MaxDepth = 12 };
    public static string DefaultFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProcBeacon", "tasks.json");
    private static async Task<byte[]> ReadAsync(string file, CancellationToken token)
    {
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        if (stream.Length > 262144) throw new IOException("SizeLimit");
        var bytes = new byte[(int)stream.Length]; await stream.ReadExactlyAsync(bytes, token); return bytes;
    }
    public async Task<TaskRegistryLoad> LoadAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if (RegistryFile.HasRecovery(Path.GetFullPath(file)))
            {
                _writable = false;
                return new(TaskRegistry.Empty, false, "Copia di recupero presente: registro task in sola lettura, file conservati.");
            }
            if (!File.Exists(file)) { _writable = true; _fingerprint = null; return new(TaskRegistry.Empty, true, "Nessun task configurato. Nessun avvio automatico."); }
            byte[] bytes = await ReadAsync(file, token);
            var registry = JsonSerializer.Deserialize<TaskRegistry>(bytes, Options);
            if (registry is null || DevelopmentTaskRules.Validate(registry) is not null) throw new JsonException();
            _writable = true; _fingerprint = Convert.ToHexString(SHA256.HashData(bytes));
            return new(registry, true, "Task configurati, non necessariamente in esecuzione.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        { _writable = false; return new(TaskRegistry.Empty, false, "Registro task non leggibile o versione non supportata; file conservato senza modifiche."); }
        finally { _gate.Release(); }
    }
    public async Task SaveAsync(TaskRegistry registry, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        string? temporary = null;
        FileStream? lease = null;
        try
        {
            if (!_writable || DevelopmentTaskRules.Validate(registry) is not null) throw new InvalidOperationException("ReadOnlyOrInvalidRegistry");
            string destination = Path.GetFullPath(file);
            lease = RegistryFile.AcquireWriteLease(destination);
            if (RegistryFile.HasRecovery(destination))
            {
                _writable = false;
                throw new IOException("RecoveryPending");
            }
            byte[]? previous = File.Exists(destination) ? await ReadAsync(destination, token) : null;
            if ((previous is null ? null : Convert.ToHexString(SHA256.HashData(previous))) != _fingerprint) throw new IOException("ExternalChange");
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(registry, Options);
            if (bytes.Length > 262144) throw new IOException("SizeLimit");
            temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            { await stream.WriteAsync(bytes, token); await stream.FlushAsync(token); stream.Flush(true); }
            token.ThrowIfCancellationRequested();
            if (previous is not null) RegistryFile.Replace(temporary, destination, ReplaceFile);
            else File.Move(temporary, destination);
            temporary = null; _fingerprint = Convert.ToHexString(SHA256.HashData(bytes));
        }
        finally
        {
            if (temporary is not null) RegistryFile.DeleteIfPossible(temporary);
            lease?.Dispose();
            _gate.Release();
        }
    }
}
public sealed class MemoryTaskRegistryStore : ITaskRegistryStore
{
    private TaskRegistry _registry = TaskRegistry.Empty;
    public Task<TaskRegistryLoad> LoadAsync(CancellationToken token) => Task.FromResult(new TaskRegistryLoad(_registry, true, "Registro in memoria per test/presentazione."));
    public Task SaveAsync(TaskRegistry registry, CancellationToken token) { token.ThrowIfCancellationRequested(); _registry = registry; return Task.CompletedTask; }
}
