using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.App.Services;

public sealed record WorkspaceStoreResult(WorkspaceConfiguration Configuration, bool CanWrite, string? Message = null);
public interface IWorkspaceStore
{
    Task<WorkspaceStoreResult> LoadAsync(CancellationToken token);
    Task SaveAsync(WorkspaceConfiguration configuration, CancellationToken token);
}

public sealed class WorkspaceStore(string file) : IWorkspaceStore
{
    // Per-instance fault seam: shipping callers always use the native replacement.
    internal Action<string, string, string> ReplaceFile { get; init; } = (source, destination, backup) => File.Replace(source, destination, backup);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _writable;
    private string? _fingerprint;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, MaxDepth = 16 };
    public static string DefaultFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProcBeacon", "workspaces.json");
    private static async Task<byte[]> ReadBoundedAsync(string path, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        if (stream.Length > 262144) throw new IOException("ConfigurationSizeLimit");
        byte[] bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return bytes;
    }
    public async Task<WorkspaceStoreResult> LoadAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (RegistryFile.HasRecovery(Path.GetFullPath(file))) return Failure("Copia di recupero presente: configurazione in sola lettura, file conservati. Verifica il registro prima di ripristinarlo.");
            if (!File.Exists(file)) { _writable = true; _fingerprint = null; return new(WorkspaceConfiguration.Empty, true); }
            if (new FileInfo(file).Length > 262144) return Failure("Configurazione troppo grande; file conservato senza modifiche.");
            byte[] bytes = await ReadBoundedAsync(file, token).ConfigureAwait(false);
            using var document = JsonDocument.Parse(bytes, new() { MaxDepth = 16 });
            if (!document.RootElement.TryGetProperty("SchemaVersion", out var version) || !version.TryGetInt32(out int schema) || schema is < 0 or > WorkspaceConfiguration.CurrentSchema)
                return Failure("Versione della configurazione non supportata; file conservato.");
            var configuration = JsonSerializer.Deserialize<WorkspaceConfiguration>(bytes, Options);
            if (configuration is null) return Failure("Configurazione non valida; file conservato.");
            // Schema 0 is a registration-only predecessor. Migration never grants context consent.
            if (schema == 0) configuration = configuration with { SchemaVersion = 1, ContextEnabled = false };
            if (WorkspaceRules.Validate(configuration) is { } error) return Failure(error + " File conservato.");
            _fingerprint = Convert.ToHexString(SHA256.HashData(bytes)); _writable = true;
            return new(configuration, true, schema == 0 ? "Schema precedente letto; migrazione salvata alla prossima modifica esplicita." : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or InvalidOperationException)
        { return Failure("Configurazione non leggibile; file conservato. Nessun dettaglio sensibile registrato."); }
        finally { _gate.Release(); }
    }
    private WorkspaceStoreResult Failure(string message) { _writable = false; return new(WorkspaceConfiguration.Empty, false, message); }
    public async Task SaveAsync(WorkspaceConfiguration configuration, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        string? temporary = null;
        FileStream? lease = null;
        try
        {
            if (!_writable) throw new InvalidOperationException("Configurazione in sola lettura.");
            if (WorkspaceRules.Validate(configuration) is { } error) throw new InvalidOperationException(error);
            string destination = Path.GetFullPath(file);
            lease = RegistryFile.AcquireWriteLease(destination);
            if (RegistryFile.HasRecovery(destination)) { _writable = false; throw new InvalidOperationException("Recupero della configurazione ancora da verificare; file conservati."); }
            byte[]? existing = File.Exists(destination) ? await ReadBoundedAsync(destination, token).ConfigureAwait(false) : null;
            if ((existing is null ? null : Convert.ToHexString(SHA256.HashData(existing))) != _fingerprint)
                throw new InvalidOperationException("Configurazione cambiata esternamente: riapri ProcBeacon prima di salvarla.");
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(configuration, Options);
            if (bytes.Length > 262144) throw new InvalidOperationException("Configurazione troppo grande.");
            temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            { await stream.WriteAsync(bytes, token).ConfigureAwait(false); await stream.FlushAsync(token).ConfigureAwait(false); stream.Flush(true); }
            token.ThrowIfCancellationRequested();
            if (existing is not null) RegistryFile.Replace(temporary, destination, ReplaceFile);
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

// In-memory default for presentation-only tests/tools; the shipping app injects WorkspaceStore.
public sealed class MemoryWorkspaceStore : IWorkspaceStore
{
    private WorkspaceConfiguration _configuration = WorkspaceConfiguration.Empty;
    public Task<WorkspaceStoreResult> LoadAsync(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.FromResult(new WorkspaceStoreResult(_configuration, true)); }
    public Task SaveAsync(WorkspaceConfiguration configuration, CancellationToken token) { token.ThrowIfCancellationRequested(); _configuration = configuration; return Task.CompletedTask; }
}
