using System.Globalization;
using System.ComponentModel;
using System.Management;
using System.Runtime.InteropServices;
using ProcBeacon.Core.Models;

namespace ProcBeacon.AttributionExperiment;

internal sealed class WmiContextReader : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _active;
    internal int MaximumConcurrentQueries { get; private set; }
    internal int CompletedQueryScopes { get; private set; }
    internal async Task<ContextObservation> ReadAsync(OwnedNode child, CancellationToken token, bool injectDenial = false, Action? beforePublicationForTest = null)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Read(child, token, injectDenial, beforePublicationForTest), token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
    private ContextObservation Read(OwnedNode child, CancellationToken token, bool injectDenial, Action? beforePublicationForTest)
    {
        token.ThrowIfCancellationRequested();
        if (!child.Active) return Missing(child.Identity, "Exited");
        using var probe = new NativeProbe(child.Id);
        if (!probe.Valid) return Missing(child.Identity, "NativeUnavailable");
        if (!probe.Alive) return Missing(child.Identity, "Exited");
        var before = probe.Read();
        if (before != child.Identity) return Missing(child.Identity, "IdentityChanged");
        if (injectDenial) return new(before, true, false, "InjectedAccessDenied", new("MetadataUnavailable", null), null, null, null, false, false, false);
        Interlocked.Increment(ref _active);
        MaximumConcurrentQueries = Math.Max(MaximumConcurrentQueries, _active);
        try
        {
            // Only PID from the actual child object created by this experiment is accepted.
            string query = $"SELECT ProcessId, Name, CreationDate, ParentProcessId, CommandLine FROM Win32_Process WHERE ProcessId = {child.Id.ToString(CultureInfo.InvariantCulture)}";
            var options = new System.Management.EnumerationOptions { ReturnImmediately = true, Rewindable = false, Timeout = TimeSpan.FromSeconds(5) };
            using var searcher = new ManagementObjectSearcher(new ManagementScope("\\\\.\\root\\cimv2", new ConnectionOptions { EnablePrivileges = false }), new ObjectQuery(query), options);
            using var objects = searcher.Get();
            foreach (ManagementObject item in objects)
            {
                using (item)
                {
                    token.ThrowIfCancellationRequested();
                    int? pid = item["ProcessId"] is uint id ? checked((int)id) : null;
                    string? cim = item["CreationDate"] as string;
                    string? line = item["CommandLine"] as string;
                    bool name = item["Name"] is string { Length: > 0 };
                    int? parentPid = item["ParentProcessId"] is uint p ? checked((int)p) : null;
                    var created = ParseCreation(cim);
                    var after = probe.Read();
                    var match = InformationalIdentityMatcher.Match(child.Identity, before, after, probe.Alive, pid, created);
                    bool exact = match.Accepted && created == before.CreatedAt;
                    long? delta = created is { } c ? (before.CreatedAt - c).Ticks : null;
                    // Native incarnation is exact; WMI is explicitly precision-compatible, not exact.
                    // Raw argv never enters a DTO, including diagnostic reports.
                    var entry = match.Accepted ? NodeEntryParser.Extract(line) : new EntryPoint("IdentityUnverifiable", null);
                    ParentObservation? parent = match.Accepted ? ReadParent(parentPid, before) : null;
                    beforePublicationForTest?.Invoke();
                    token.ThrowIfCancellationRequested();
                    return new(before, match.NativeStable, exact, match.Accepted ? "Available" : match.Reason, entry, delta,
                        parentPid, parent, name, !string.IsNullOrEmpty(line), created.HasValue)
                    {
                        Timestamp = new(true, created.HasValue, delta, before.CreatedAt.UtcTicks % 10,
                            created.HasValue ? int.Parse(cim!.AsSpan(21, 4), CultureInfo.InvariantCulture) : null,
                            created == before.CreatedAt,
                            created is { } normalized && normalized.UtcTicks / 10 == before.CreatedAt.UtcTicks / 10,
                            match.Reason, match.Accepted),
                        InformationalWmiIdentity = match.Accepted
                    };
                }
            }
            return Missing(before, probe.Alive ? "NoWmiRow" : "Exited");
        }
        catch (ManagementException error) { return Missing(before, "WmiError:" + error.ErrorCode); }
        catch (COMException error) { return Missing(before, "ComError:" + error.ErrorCode.ToString("X8", CultureInfo.InvariantCulture)); }
        catch (Win32Exception error) { return Missing(before, "NativeError:" + error.NativeErrorCode.ToString(CultureInfo.InvariantCulture)); }
        finally { CompletedQueryScopes++; Interlocked.Decrement(ref _active); }
    }
    internal static ContextObservation Missing(ProcessIdentity? expected, string reason) =>
        new(expected, false, false, reason, new("Unavailable", null), null, null, null, false, false, false);

    private static ParentObservation ReadParent(int? pid, ProcessIdentity child)
    {
        // Parent scope is the explicitly selected current experiment process, never arbitrary PID.
        if (pid != Environment.ProcessId) return new(pid, null, false, "NotInControlledParentScope");
        using var parent = new NativeProbe(Environment.ProcessId);
        if (!parent.Valid || !parent.Alive) return new(pid, null, false, "ParentUnavailable");
        var identity = parent.Read();
        return new(pid, identity, true, identity.CreatedAt <= child.CreatedAt ? "TemporalParentObserved" : "ParentNewerThanChild");
    }
    internal static DateTimeOffset? ParseCreation(string? value)
    {
        if (value is not { Length: 25 } || value[14] != '.' || value[21] is not ('+' or '-') ||
            value.Where((_, i) => i != 14 && i != 21).Any(c => !char.IsAsciiDigit(c))) return null;
        try
        {
            int Part(int start, int length) => int.Parse(value.AsSpan(start, length), NumberStyles.None, CultureInfo.InvariantCulture);
            int offset = Part(22, 3) * (value[21] == '+' ? 1 : -1);
            return new DateTimeOffset(Part(0, 4), Part(4, 2), Part(6, 2), Part(8, 2), Part(10, 2), Part(12, 2),
                TimeSpan.FromMinutes(offset)).AddTicks(Part(15, 6) * 10L).ToUniversalTime();
        }
        catch (ArgumentException) { return null; }
    }
    public void Dispose() => _gate.Dispose();
}
