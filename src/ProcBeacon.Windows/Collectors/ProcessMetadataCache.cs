using System.Collections.Concurrent;
using System.Diagnostics;
using ProcBeacon.Core.Models;

namespace ProcBeacon.Windows.Collectors;

internal sealed record ProcessMetadata(string? Name, string? Path, IReadOnlyList<CollectionIssue> Issues);

/// <summary>Only metadata is cached, for 30 s and only with PID + creation time.</summary>
internal sealed class ProcessMetadataCache(Func<long>? timestamp = null)
{
    private readonly ConcurrentDictionary<ProcessIdentity, (long At, ProcessMetadata Data)> _entries = new();
    private readonly Func<long> _timestamp = timestamp ?? Stopwatch.GetTimestamp;

    internal ProcessMetadata Read(ProcessIdentity? identity, Func<ProcessMetadata> read)
    {
        long now = _timestamp();
        if (identity is { } key && _entries.TryGetValue(key, out var cached) &&
            Stopwatch.GetElapsedTime(cached.At, now) is var age && age >= TimeSpan.Zero && age < TimeSpan.FromSeconds(30))
            return cached.Data;
        var data = read();
        if (identity is { } known) _entries[known] = (now, data);
        return data;
    }

    internal void Retain(IReadOnlySet<ProcessIdentity> current)
    {
        foreach (var key in _entries.Keys)
            if (!current.Contains(key)) _entries.TryRemove(key, out _);
    }
}
