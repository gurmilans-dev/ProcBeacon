using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using ProcBeacon.Core.Actions;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Sessions;
using ProcBeacon.Windows.Interop;
using ProcBeacon.Windows.Services;
using ProcBeacon.Windows.Workspaces;

namespace ProcBeacon.Windows.Sessions;

/// <summary>Owns only process handles returned by its own explicit launches. No process enumeration or child adoption.</summary>
public sealed class WindowsManagedTaskService : IManagedTaskService, IDisposable
{
    public const int ActiveLimit = 8, HistoryLimit = 32;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Session> _sessions = [];
    private bool _closing, _notifying;
    public event EventHandler? Changed;
    public IReadOnlyList<ManagedSessionSnapshot> Snapshot() { lock (_gate) return _sessions.Values.Select(s => s.Value).OrderByDescending(s => s.RequestedAt).ToArray(); }
    public TaskOutputSnapshot Output(Guid id) { lock (_gate) return _sessions.GetValueOrDefault(id)?.Output.Snapshot() ?? new([], 0, 0, false); }
    public void ClearOutput(Guid id) { lock (_gate) _sessions.GetValueOrDefault(id)?.Output.Clear(); Notify(); }
    public Task<TaskLaunchResult> StartAsync(DevelopmentTask definition, bool explicitlyConfirmed, CancellationToken token)
    {
        if (!explicitlyConfirmed) return Task.FromResult(new TaskLaunchResult(null, "ConfirmationRequired"));
        if (DevelopmentTaskRules.Validate(definition) is not null) return Task.FromResult(new TaskLaunchResult(null, "InvalidDefinition"));
        definition = DevelopmentTaskRules.Freeze(definition);
        if (DevelopmentTaskRules.Validate(definition) is not null) return Task.FromResult(new TaskLaunchResult(null, "InvalidDefinition"));
        lock (_gate)
        {
            if (_closing || token.IsCancellationRequested) return Task.FromResult(new TaskLaunchResult(null, "ClosingOrCancelled"));
            if (_sessions.Values.Count(s => s.Value.Active) >= ActiveLimit) return Task.FromResult(new TaskLaunchResult(null, "ActiveLimit"));
            if (!definition.AllowMultipleInstances && _sessions.Values.Any(s => s.Value.Active && s.Value.Definition.Id == definition.Id)) return Task.FromResult(new TaskLaunchResult(null, "DuplicateSession"));
            while (_sessions.Count >= HistoryLimit)
            {
                var old = _sessions.Values.Where(s => !s.Value.Active && !s.ForceBusy && s.Worker.IsCompleted).OrderBy(s => s.Value.RequestedAt).FirstOrDefault();
                if (old is null) return Task.FromResult(new TaskLaunchResult(null, "HistoryBusy"));
                _sessions.Remove(old.Value.SessionId); old.Process?.Dispose(); old.Readers.Dispose();
            }
            Guid id = Guid.NewGuid();
            var session = new Session(new(id, definition, ManagedSessionState.Starting, null, DateTimeOffset.UtcNow, null, null, null, true, "Avvio richiesto; il servizio non è ancora dichiarato pronto."));
            _sessions.Add(id, session); session.Worker = Task.Run(() => RunAsync(session, token));
            Notify(); return Task.FromResult(new TaskLaunchResult(id, "Starting"));
        }
    }
    private async Task RunAsync(Session session, CancellationToken startToken)
    {
        Process? process = null;
        try
        {
            startToken.ThrowIfCancellationRequested();
            var definition = session.Value.Definition;
            // Resolve only the explicitly selected executable/cwd; reject reparse components conservatively.
            string? executable = SafePath.Canonical(definition.Executable), cwd = SafePath.Canonical(definition.WorkingDirectory);
            if (executable is null || !File.Exists(executable) || cwd is null || !Directory.Exists(cwd)) throw new InvalidOperationException("ResourcesUnavailable");
            var info = new ProcessStartInfo(executable)
            { UseShellExecute = false, WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
            foreach (string argument in definition.Arguments) info.ArgumentList.Add(argument);
            startToken.ThrowIfCancellationRequested();
            process = new() { StartInfo = info };
            if (!process.Start()) throw new InvalidOperationException("StartFailed");
            // After creation cancellation never abandons the new process or silently terminates it.
            lock (_gate) session.Process = process;
            process.StandardInput.Close(); // No interactive terminal or generic graceful-stop protocol in P2.
            Task stdout = ReadAsync(process.StandardOutput, TaskOutputStream.Stdout, session);
            Task stderr = ReadAsync(process.StandardError, TaskOutputStream.Stderr, session);
            ProcessIdentity? identity = null;
            if (ProcessControlNative.GetProcessTimes(process.SafeHandle, out long created, out _, out _, out _) && ProcessControlNative.GetProcessId(process.SafeHandle) is > 0 and <= int.MaxValue)
                identity = new((int)ProcessControlNative.GetProcessId(process.SafeHandle), DateTimeOffset.FromFileTime(created));
            lock (_gate)
                session.Value = session.Value with { Identity = identity, StartedAt = identity?.CreatedAt, State = identity.HasValue ? ManagedSessionState.Running : ManagedSessionState.Unknown,
                    Notice = identity.HasValue ? "Managed: solo processo iniziale. Running non prova disponibilità HTTP o gestione dei figli." : "Handle creato, identità non verificabile; nessuna azione per il solo PID." };
            Notify();
            // Lifecycle wait for this owned handle only, not a second general process poller.
            while (true)
            {
                uint wait = ProcessControlNative.WaitForSingleObject(process.SafeHandle, 0);
                if (wait == 0) break;
                if (wait != 258) throw new Win32Exception(Marshal.GetLastWin32Error());
                await Task.Delay(50).ConfigureAwait(false);
            }
            int? exit = Native.GetExitCodeProcess(process.SafeHandle, out uint code) ? unchecked((int)code) : null;
            lock (_gate) session.Value = session.Value with { State = ManagedSessionState.Exited, ExitedAt = DateTimeOffset.UtcNow, ExitCode = exit, Notice = "Uscita confermata sull'handle originale; nessuna continuità dedotta per i figli." };
            Notify();
            Task readers = Task.WhenAll(stdout, stderr);
            if (await Task.WhenAny(readers, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false) != readers)
            {
                session.Output.MarkIncomplete(); session.Readers.Cancel();
                lock (_gate) session.Value = session.Value with { Notice = "Processo iniziale uscito; output incompleto: pipe ancora aperte o ereditate. Figli non gestiti; chiusura dei flussi può essere visibile ai figli." };
            }
            await readers.ConfigureAwait(false);
            lock (_gate) session.Value = session.Value with { Active = false };
        }
        catch (Exception error)
        {
            // Never publish exception messages, arguments or output to diagnostics/reporting.
            bool created = process is not null && session.Process is not null;
            lock (_gate) session.Value = session.Value with { State = created ? ManagedSessionState.Unknown : ManagedSessionState.Failed,
                Active = created, Notice = error is OperationCanceledException && !created ? "Avvio annullato prima della creazione." : created ? "Supervisione non verificabile: handle conservato, chiusura bloccata; nessun successo o arresto dichiarato." : "Avvio non riuscito: controlla eseguibile, cartella e permessi. Nessun dettaglio sensibile registrato." };
            if (!created) process?.Dispose();
        }
        finally { Notify(); }
    }
    private async Task ReadAsync(StreamReader reader, TaskOutputStream stream, Session session)
    {
        var text = new StringBuilder(TaskOutputBuffer.LineLength); int lineLength = 0; bool reportedTruncation = false;
        char[] buffer = new char[4096];
        try
        {
            while (true)
            {
                int count = await reader.ReadAsync(buffer.AsMemory(), session.Readers.Token).ConfigureAwait(false); if (count == 0) break;
                for (int i = 0; i < count; i++)
                {
                    char character = buffer[i];
                    if (character == '\n')
                    {
                        if (text.Length > 0 || lineLength == 0) session.Output.Append(stream, text.ToString().TrimEnd('\r'));
                        text.Clear(); lineLength = 0; reportedTruncation = false; Notify();
                    }
                    else if (lineLength < TaskOutputBuffer.LineLength) { text.Append(character); lineLength++; }
                    else if (!reportedTruncation) { session.Output.Append(stream, "", truncated: true, partial: true); reportedTruncation = true; Notify(); }
                }
                // Flush bounded fragments, including writers that don't end their progress output with a newline.
                if (text.Length > 0) { session.Output.Append(stream, text.ToString(), partial: true); text.Clear(); Notify(); }
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { session.Output.MarkIncomplete(); }
        finally { reader.Dispose(); }
    }
    public async Task<ProcessControlResult> ForceTerminateAsync(ManagedTarget target, bool explicitlyConfirmed, CancellationToken token)
    {
        if (!explicitlyConfirmed) return new(ProcessControlOutcome.Blocked, "Conferma esplicita assente.");
        Session? session; Process? process; ProcessSnapshot observed;
        lock (_gate)
        {
            session = _sessions.GetValueOrDefault(target.SessionId); process = session?.Process;
            if (session is null || process is null || session.Value.Target != target || session.ForceBusy) return new(ProcessControlOutcome.Blocked, "Sessione o incarnazione non gestita, cambiata o azione già in corso.");
            session.ForceBusy = true;
            observed = new(target.Identity.ProcessId, Path.GetFileNameWithoutExtension(session.Value.Definition.Executable), session.Value.Definition.Executable, null, target.Identity.CreatedAt);
        }
        try
        {
            var prepared = await WindowsProcessControlService.ForOwnedHandle(process.SafeHandle).PrepareAsync(observed, ProcessControlKind.ForceTerminate, token).ConfigureAwait(false);
            if (prepared.Session is not { } owned) return prepared.Failure!;
            using (owned)
            {
                ManagedSessionState previousState;
                lock (_gate)
                {
                    previousState = session.Value.State;
                    // Active also covers pipe draining after the worker records exit.
                    if (session.Value.Active && previousState is ManagedSessionState.Running or ManagedSessionState.Unknown)
                        session.Value = session.Value with { State = ManagedSessionState.Stopping };
                }
                Notify();
                var result = await owned.ExecuteAsync(true, token).ConfigureAwait(false);
                lock (_gate) if (session.Value.State == ManagedSessionState.Stopping)
                    session.Value = session.Value with { State = result.RequestIssued ? ManagedSessionState.Unknown : previousState,
                        Notice = result.RequestIssued ? "Richiesta inviata; attendi l'esito sull'handle originale." : "Richiesta non inviata; sessione ancora osservata tramite handle." };
                return result;
            }
        }
        catch (OperationCanceledException) { return new(ProcessControlOutcome.Cancelled, "Annullato prima della richiesta."); }
        finally { lock (_gate) session.ForceBusy = false; Notify(); }
    }
    public bool TryBeginClose()
    {
        lock (_gate) { if (_sessions.Values.Any(s => s.Value.Active || s.ForceBusy)) return false; _closing = true; return true; }
    }
    public async Task CloseAsync()
    {
        if (!TryBeginClose()) throw new InvalidOperationException("ActiveManagedSessions");
        Task[] workers; lock (_gate) workers = _sessions.Values.Select(s => s.Worker).ToArray();
        await Task.WhenAll(workers).ConfigureAwait(false);
        lock (_gate) foreach (var session in _sessions.Values) { session.Process?.Dispose(); session.Readers.Dispose(); }
    }
    public void Dispose() { if (!TryBeginClose()) throw new InvalidOperationException("ActiveManagedSessions"); CloseAsync().GetAwaiter().GetResult(); }
    private void Notify()
    {
        lock (_gate)
        {
            if (_notifying || _closing) return;
            _notifying = true;
        }
        _ = PublishAsync();
    }
    private async Task PublishAsync()
    {
        await Task.Delay(250).ConfigureAwait(false);
        lock (_gate) { _notifying = false; if (_closing) return; }
        Changed?.Invoke(this, EventArgs.Empty); // Metadata signal only; no output in event payloads.
    }
    private sealed class Session(ManagedSessionSnapshot value)
    {
        internal ManagedSessionSnapshot Value = value;
        internal Process? Process;
        internal bool ForceBusy;
        internal Task Worker = Task.CompletedTask;
        internal TaskOutputBuffer Output { get; } = new();
        internal CancellationTokenSource Readers { get; } = new();
    }
    private static class Native
    {
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetExitCodeProcess(Microsoft.Win32.SafeHandles.SafeProcessHandle process, out uint code);
    }
}
