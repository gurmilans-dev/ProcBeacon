using ProcBeacon.Core.Models;

namespace ProcBeacon.Core.Actions;

public enum ProcessControlKind { CloseGracefully, ForceTerminate }
public enum ProcessControlOutcome { Blocked, IdentityChanged, AccessDenied, Unavailable, Unsupported, Cancelled, Failed, AlreadyExited, Exited, RequestUnverified }
public sealed record ProcessControlResult(ProcessControlOutcome Outcome, string Message, bool RequestIssued = false, int? NativeErrorCode = null)
{
    public bool ExitConfirmed => Outcome is ProcessControlOutcome.Exited or ProcessControlOutcome.AlreadyExited;
}
public sealed record ProcessActionTarget(ProcessIdentity Identity, string Name, string ExecutablePath);
public sealed record ProcessPreparation(IProcessControlSession? Session, ProcessControlResult? Failure);

public interface IProcessControlService
{
    Task<ProcessPreparation> PrepareAsync(ProcessSnapshot observed, ProcessControlKind kind, CancellationToken cancellationToken);
}
public interface IProcessControlSession : IDisposable
{
    ProcessActionTarget Target { get; }
    Task<ProcessControlResult> ExecuteAsync(bool explicitlyConfirmed, CancellationToken cancellationToken);
}

public static class ProcessControlPolicy
{
    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Registry", "Secure System", "MemCompression", "smss", "csrss", "wininit", "winlogon",
        "services", "lsass", "lsaiso", "svchost", "fontdrvhost", "dwm", "logonui", "sihost", "ProcBeacon.App"
    };
    public static string? PreflightBlock(ProcessSnapshot observed, int selfPid)
    {
        if (observed.ProcessId <= 4 || observed.ProcessId == selfPid) return "PID riservato, System o processo ProcBeacon: azione bloccata.";
        if (observed.Identity is null) return "Tempo di creazione non disponibile: il solo PID non identifica il target.";
        if (IsProtectedName(observed.Name)) return "Nome di processo protetto dalla policy conservativa Windows/ProcBeacon.";
        return null;
    }
    public static bool IsProtectedName(string? name) => name is not null &&
        ProtectedNames.Contains(name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name);
}
