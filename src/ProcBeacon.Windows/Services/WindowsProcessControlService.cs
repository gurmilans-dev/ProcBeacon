using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using ProcBeacon.Core.Actions;
using ProcBeacon.Core.Models;
using ProcBeacon.Windows.Interop;

namespace ProcBeacon.Windows.Services;

internal sealed record ProcessFacts(ProcessIdentity Identity, string Path, bool Critical);
internal interface IProcessActionHandle : IDisposable
{
    bool WaitForExit(uint milliseconds);
    ProcessFacts ReadFacts();
    void Terminate();
}
internal interface IProcessActionHandleFactory { IProcessActionHandle Open(int pid); }

public sealed class WindowsProcessControlService : IProcessControlService
{
    private readonly IProcessActionHandleFactory _factory;
    public WindowsProcessControlService() : this(new NativeHandleFactory()) { }
    internal WindowsProcessControlService(IProcessActionHandleFactory factory) => _factory = factory;
    // P2 only: borrow the originally created process object; never reopen a PID from a snapshot.
    internal static WindowsProcessControlService ForOwnedHandle(SafeProcessHandle owned) => new(new OwnedHandleFactory(owned));

    public Task<ProcessPreparation> PrepareAsync(ProcessSnapshot observed, ProcessControlKind kind, CancellationToken cancellationToken) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ProcessControlPolicy.PreflightBlock(observed, Environment.ProcessId) is { } blocked)
            return new ProcessPreparation(null, new(ProcessControlOutcome.Blocked, blocked));
        if (kind != ProcessControlKind.ForceTerminate)
            return new(null, new(ProcessControlOutcome.Unsupported,
                "Chiusura ordinata disabilitata: WM_CLOSE richiede un HWND non vincolabile atomicamente all'handle processo verificato. Nessun fallback forzato."));
        IProcessActionHandle? handle = null;
        try
        {
            handle = _factory.Open(observed.ProcessId);
            var validation = Validate(handle, observed.Identity!.Value, observed.ExecutablePath);
            if (validation.Error is { } error) { handle.Dispose(); return new(null, error); }
            cancellationToken.ThrowIfCancellationRequested();
            var target = new ProcessActionTarget(validation.Facts!.Identity, Path.GetFileNameWithoutExtension(validation.Facts.Path), validation.Facts.Path);
            return new(new Session(handle, target), null); // Ownership passes to the one-shot session.
        }
        catch (OperationCanceledException) { handle?.Dispose(); throw; }
        catch (Exception error) { handle?.Dispose(); return new(null, Failure(error)); }
    }, cancellationToken);

    private static (ProcessFacts? Facts, ProcessControlResult? Error) Validate(IProcessActionHandle handle, ProcessIdentity expected, string? expectedPath)
    {
        if (handle.WaitForExit(0)) return (null, new(ProcessControlOutcome.AlreadyExited, "Il processo dell'handle è già terminato; nessuna richiesta inviata."));
        var facts = handle.ReadFacts();
        if (facts.Identity != expected) return (null, new(ProcessControlOutcome.IdentityChanged, "PID o creazione diversi dallo snapshot confermato: azione bloccata."));
        if (facts.Critical || facts.Identity.ProcessId <= 4 || facts.Identity.ProcessId == Environment.ProcessId ||
            ProcessControlPolicy.IsProtectedName(Path.GetFileNameWithoutExtension(facts.Path)))
            return (null, new(ProcessControlOutcome.Blocked, "Processo critico, riservato o protetto: azione bloccata."));
        if (string.IsNullOrWhiteSpace(facts.Path) || !Path.IsPathFullyQualified(facts.Path) || facts.Path.Any(char.IsControl))
            return (null, new(ProcessControlOutcome.Blocked, "Percorso corrente non verificabile: azione bloccata."));
        if (expectedPath is not null && !string.Equals(expectedPath, facts.Path, StringComparison.OrdinalIgnoreCase))
            return (null, new(ProcessControlOutcome.IdentityChanged, "Percorso corrente diverso da quello osservato/confermato: azione bloccata."));
        return (facts, null);
    }
    private static ProcessControlResult Failure(Exception error, bool requested = false) => error is Win32Exception native
        ? new(native.NativeErrorCode == 5 ? ProcessControlOutcome.AccessDenied : native.NativeErrorCode == 87 ? ProcessControlOutcome.Unavailable : ProcessControlOutcome.Failed,
            (requested ? "Richiesta inviata, risultato non verificato. " : "Nessuna richiesta inviata. ") + error.Message, requested, native.NativeErrorCode)
        : new(requested ? ProcessControlOutcome.RequestUnverified : ProcessControlOutcome.Failed,
            (requested ? "Richiesta inviata, risultato non verificato. " : "Azione bloccata. ") + error.Message, requested);

    private sealed class Session(IProcessActionHandle handle, ProcessActionTarget target) : IProcessControlSession
    {
        private readonly object _gate = new();
        private bool _used, _disposed;
        public ProcessActionTarget Target { get; } = target;
        // Let the delegate report cancellation as an outcome even before it runs.
        // The P2 caller needs that result to leave the Stopping state.
        public Task<ProcessControlResult> ExecuteAsync(bool explicitlyConfirmed, CancellationToken cancellationToken) => Task.Run(() =>
        {
            lock (_gate)
            {
                if (_disposed || _used) return new ProcessControlResult(ProcessControlOutcome.Blocked, "Sessione chiusa o già utilizzata: serve una nuova conferma.");
                _used = true;
                if (!explicitlyConfirmed) return new(ProcessControlOutcome.Blocked, "Conferma esplicita assente: nessuna richiesta inviata.");
                bool requested = false;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var validation = Validate(handle, Target.Identity, Target.ExecutablePath);
                    if (validation.Error is { } error) return error;
                    cancellationToken.ThrowIfCancellationRequested();
                    // The same owned handle is used for facts, termination and exit verification.
                    // No PID lookup, process tree, shell, privilege change or automatic retry.
                    handle.Terminate(); requested = true;
                    var elapsed = Stopwatch.StartNew();
                    do
                    {
                        if (handle.WaitForExit(50)) return new(ProcessControlOutcome.Exited, "Uscita del processo confermata sullo stesso handle dopo terminazione forzata.", true);
                        if (cancellationToken.IsCancellationRequested) return new(ProcessControlOutcome.RequestUnverified, "Richiesta già inviata; attesa annullata, uscita non verificata. L'azione non è annullabile.", true);
                    } while (elapsed.Elapsed < TimeSpan.FromSeconds(2));
                    return new(ProcessControlOutcome.RequestUnverified, "Richiesta inviata; uscita non confermata entro 2 s. Non viene dichiarato successo.", true);
                }
                catch (OperationCanceledException) { return new(ProcessControlOutcome.Cancelled, "Annullato prima dell'invio della richiesta."); }
                catch (Win32Exception error) when (!requested)
                {
                    // The target can exit between validation and TerminateProcess.
                    try { if (handle.WaitForExit(0)) return new(ProcessControlOutcome.AlreadyExited, "Uscita del target confermata; richiesta API non accettata.", false, error.NativeErrorCode); }
                    catch (Exception) { /* Preserve the original native error if the wait also fails. */ }
                    return Failure(error);
                }
                catch (Exception error) { return Failure(error, requested); }
            }
        });
        public void Dispose() { lock (_gate) { if (!_disposed) { _disposed = true; handle.Dispose(); } } }
    }

    private sealed class NativeHandleFactory : IProcessActionHandleFactory
    {
        public IProcessActionHandle Open(int pid)
        {
            const uint access = 0x1000 | 0x100000 | 0x0001; // QUERY_LIMITED_INFORMATION | SYNCHRONIZE | TERMINATE
            var handle = NativeMethods.OpenProcess(access, false, pid);
            if (handle.IsInvalid) { int code = Marshal.GetLastWin32Error(); handle.Dispose(); throw new Win32Exception(code); }
            return new NativeHandle(handle);
        }
    }
    private sealed class OwnedHandleFactory(SafeProcessHandle owned) : IProcessActionHandleFactory
    {
        public IProcessActionHandle Open(int pid)
        {
            if (ProcessControlNative.GetProcessId(owned) != pid) throw new InvalidOperationException("OwnedIdentityMismatch");
            return new BorrowedHandle(owned);
        }
    }
    private sealed class BorrowedHandle : IProcessActionHandle
    {
        private readonly SafeProcessHandle _owned;
        private readonly NativeHandle _native;
        private bool _added, _disposed;
        internal BorrowedHandle(SafeProcessHandle owned)
        { _owned = owned; owned.DangerousAddRef(ref _added); _native = new(owned); }
        public bool WaitForExit(uint milliseconds) => _native.WaitForExit(milliseconds);
        public ProcessFacts ReadFacts() => _native.ReadFacts();
        public void Terminate() => _native.Terminate();
        public void Dispose() { if (!_disposed) { _disposed = true; if (_added) _owned.DangerousRelease(); } }
    }
    private sealed class NativeHandle(SafeProcessHandle handle) : IProcessActionHandle
    {
        public bool WaitForExit(uint milliseconds) => ProcessControlNative.WaitForSingleObject(handle, milliseconds) switch
        { 0 => true, 258 => false, _ => throw new Win32Exception(Marshal.GetLastWin32Error()) };
        public ProcessFacts ReadFacts()
        {
            uint pid = ProcessControlNative.GetProcessId(handle);
            if (pid == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!ProcessControlNative.GetProcessTimes(handle, out long created, out _, out _, out _)) throw new Win32Exception(Marshal.GetLastWin32Error());
            var path = new StringBuilder(32768); uint size = (uint)path.Capacity;
            if (!NativeMethods.QueryFullProcessImageNameW(handle, 0, path, ref size)) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!ProcessControlNative.IsProcessCritical(handle, out bool critical)) throw new Win32Exception(Marshal.GetLastWin32Error());
            return new(new(checked((int)pid), DateTimeOffset.FromFileTime(created)), path.ToString(), critical);
        }
        public void Terminate() { if (!ProcessControlNative.TerminateProcess(handle, 1)) throw new Win32Exception(Marshal.GetLastWin32Error()); }
        public void Dispose() => handle.Dispose();
    }
}
