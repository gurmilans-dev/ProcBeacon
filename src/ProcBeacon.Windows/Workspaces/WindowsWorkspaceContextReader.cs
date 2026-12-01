using System.ComponentModel;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.Windows.Workspaces;

public sealed class WindowsWorkspaceContextReader : IWorkspaceContextReader, IWorkspaceIdentityVerifier
{
    private readonly SemaphoreSlim _query = new(1, 1);
    public static bool IsNodeCandidate(ProcessSnapshot process) => process.Name is { } name &&
        (name.Equals("node", StringComparison.OrdinalIgnoreCase) || name.Equals("node.exe", StringComparison.OrdinalIgnoreCase));

    public async Task<WorkspaceProcessContext> ReadAsync(ProcessSnapshot process, IReadOnlyList<WorkspaceRoot> roots, CancellationToken cancellationToken)
    {
        if (process.Identity is not { } identity) throw new ArgumentException("ExactIdentityRequired", nameof(process));
        if (!IsNodeCandidate(process)) return WorkspaceProcessContext.Missing(identity, WorkspaceContextStatus.Unsupported, "UnsupportedRuntime");
        if (!roots.Any(r => r.CanonicalDirectory is not null)) return WorkspaceProcessContext.Missing(identity, WorkspaceContextStatus.Unavailable, "NoAvailableRoot");
        await _query.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await Task.Run(() => Read(identity, roots, cancellationToken), cancellationToken).ConfigureAwait(false); }
        finally { _query.Release(); }
    }
    private static WorkspaceProcessContext Read(ProcessIdentity expected, IReadOnlyList<WorkspaceRoot> roots, CancellationToken token)
    {
        WorkspaceProcessContext Missing(WorkspaceContextStatus state, string reason) => WorkspaceProcessContext.Missing(expected, state, reason);
        try
        {
            token.ThrowIfCancellationRequested();
            using var lease = new WorkspaceProcessLease(expected.ProcessId);
            if (!lease.Valid) return Missing(WorkspaceContextStatus.AccessDenied, "NativeUnavailable");
            if (!lease.Alive) return Missing(WorkspaceContextStatus.Exited, "Exited");
            var before = lease.Read();
            if (before != expected) return Missing(WorkspaceContextStatus.IdentityChanged, "NativeIdentityChanged");
            if (!lease.IsCurrentAccount()) return Missing(WorkspaceContextStatus.OtherAccount, "AccountScopeUnavailable");
            if (!lease.IsNodeImage()) return Missing(WorkspaceContextStatus.Unsupported, "UnsupportedRuntime");
            // Only snapshot-derived numeric candidates of the current account; no full WMI enumeration.
            string query = $"SELECT ProcessId, CreationDate, CommandLine FROM Win32_Process WHERE ProcessId = {expected.ProcessId.ToString(CultureInfo.InvariantCulture)}";
            using var searcher = new ManagementObjectSearcher(new ManagementScope("\\\\.\\root\\cimv2", new ConnectionOptions { EnablePrivileges = false }),
                new ObjectQuery(query), new System.Management.EnumerationOptions { ReturnImmediately = true, Rewindable = false, Timeout = TimeSpan.FromSeconds(5) });
            using var rows = searcher.Get();
            foreach (ManagementObject row in rows)
            {
                using (row)
                {
                    token.ThrowIfCancellationRequested();
                    int? pid = row["ProcessId"] is uint id ? checked((int)id) : null;
                    var created = InformationalCreationMatcher.ParseCimCreation(row["CreationDate"] as string);
                    var after = lease.Read();
                    if (!InformationalCreationMatcher.Matches(expected, before, after, lease.Alive, pid, created))
                        return Missing(WorkspaceContextStatus.IdentityChanged, "IdentityUnverifiable");
                    var entry = NodeEntryParser.Extract(row["CommandLine"] as string);
                    if (entry.Status != "AbsoluteEntry" || entry.AbsolutePath is null)
                        return Missing(WorkspaceContextStatus.Unsupported, entry.Status);
                    var claims = WindowsWorkspacePathResolver.Claims(entry.AbsolutePath, roots);
                    token.ThrowIfCancellationRequested();
                    if (!lease.Alive || lease.Read() != expected) return Missing(WorkspaceContextStatus.Exited, "IdentityChangedOrExited");
                    return new(expected, WorkspaceContextStatus.Available, "Available",
                        InformationalCreationMatcher.Compare(before.CreatedAt, created), claims, DateTimeOffset.UtcNow);
                }
            }
            return Missing(WorkspaceContextStatus.Unavailable, "NoWmiRow");
        }
        catch (ManagementException error) { return Missing(error.ErrorCode == ManagementStatus.AccessDenied ? WorkspaceContextStatus.AccessDenied : WorkspaceContextStatus.Unavailable, "WmiUnavailable"); }
        catch (Exception error) when (error is Win32Exception or COMException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException)
        { return Missing(WorkspaceContextStatus.Unavailable, "ContextUnavailable"); }
    }
    public Task<bool> VerifyAsync(ProcessIdentity identity, CancellationToken cancellationToken) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var lease = new WorkspaceProcessLease(identity.ProcessId);
            bool verified = lease.Valid && lease.Alive && lease.Read() == identity && lease.IsCurrentAccount() && lease.Alive;
            cancellationToken.ThrowIfCancellationRequested(); return verified;
        }
        catch (Exception error) when (error is Win32Exception or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException) { return false; }
    }, cancellationToken);
}
