using ProcBeacon.Core.Actions;
using ProcBeacon.Core.Models;

namespace ProcBeacon.Core.Sessions;

public sealed record DevelopmentTask(Guid Id, Guid WorkspaceId, string Name, string Executable,
    IReadOnlyList<string> Arguments, string WorkingDirectory, bool AllowMultipleInstances = false);
public sealed record TaskRegistry(int SchemaVersion, IReadOnlyList<DevelopmentTask> Tasks)
{
    public const int CurrentSchema = 1;
    public static TaskRegistry Empty => new(CurrentSchema, []);
}
public enum ManagedSessionState { Starting, Running, Stopping, Exited, Failed, Unknown }
public enum TaskOutputStream { Stdout, Stderr }
public sealed record TaskOutput(long Sequence, DateTimeOffset At, TaskOutputStream Stream, string Text, bool Truncated, bool Partial = false);
public sealed record TaskOutputSnapshot(IReadOnlyList<TaskOutput> Lines, long DroppedLines, long TruncatedLines, bool Incomplete);
public sealed record ManagedTarget(Guid SessionId, Guid TaskId, ProcessIdentity Identity);
public sealed record ManagedSessionSnapshot(Guid SessionId, DevelopmentTask Definition, ManagedSessionState State,
    ProcessIdentity? Identity, DateTimeOffset RequestedAt, DateTimeOffset? StartedAt, DateTimeOffset? ExitedAt,
    int? ExitCode, bool Active, string Notice)
{
    public ManagedTarget? Target => Identity is { } identity ? new(SessionId, Definition.Id, identity) : null;
}
public sealed record TaskLaunchResult(Guid? SessionId, string Code);
public interface IManagedTaskService
{
    event EventHandler? Changed;
    IReadOnlyList<ManagedSessionSnapshot> Snapshot();
    TaskOutputSnapshot Output(Guid sessionId);
    void ClearOutput(Guid sessionId);
    Task<TaskLaunchResult> StartAsync(DevelopmentTask definition, bool explicitlyConfirmed, CancellationToken token);
    Task<ProcessControlResult> ForceTerminateAsync(ManagedTarget target, bool explicitlyConfirmed, CancellationToken token);
    bool TryBeginClose();
    Task CloseAsync();
}

public static class DevelopmentTaskRules
{
    public const int MaximumTasks = 128, MaximumArguments = 64;
    private static readonly HashSet<string> Shells = new(StringComparer.OrdinalIgnoreCase)
    { "cmd", "powershell", "pwsh", "wscript", "cscript", "mshta", "rundll32", "regsvr32", "taskkill", "explorer" };
    private static bool LocalPath(string? path) => path is { Length: > 3 and <= 1024 } &&
        char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' && !path[2..].Contains(':') &&
        !path.Any(char.IsControl) && !path.Contains('"') && !path.Contains('/') && !path.Contains('*') && !path.Contains('?') &&
        !path[3..].Split('\\').Any(p => p is "." or ".." || p.EndsWith('.') || p.EndsWith(' '));
    public static string? Validate(DevelopmentTask? task)
    {
        if (task is null || task.Id == Guid.Empty || task.WorkspaceId == Guid.Empty || task.Name is not { Length: > 0 and <= 100 } || task.Name != task.Name.Trim() || task.Name.Any(char.IsControl)) return "Identità o nome task non validi.";
        if (!LocalPath(task.Executable) || !task.Executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return "Usa un .exe locale assoluto; wrapper .cmd/.bat, script e shell non sono supportati.";
        string name = task.Executable.Split('\\')[^1][..^4];
        if (Shells.Contains(name) || ProcessControlPolicy.IsProtectedName(name)) return "Launcher shell o processo protetto non supportato.";
        if (!LocalPath(task.WorkingDirectory)) return "Working directory locale assoluta non valida.";
        if (task.Arguments is null || task.Arguments.Count > MaximumArguments || task.Arguments.Any(a => a is null || a.Length > 2048 || a.Contains('\0')) || task.Arguments.Sum(a => a.Length) > 8192) return "Argomenti non validi o oltre il limite (64 argomenti, 8.192 caratteri totali).";
        return null;
    }
    public static string? Validate(TaskRegistry registry) => registry.SchemaVersion != TaskRegistry.CurrentSchema || registry.Tasks is null || registry.Tasks.Count > MaximumTasks
        ? "Registro task non valido o versione non supportata." : registry.Tasks.Select(t => t?.Id).Distinct().Count() != registry.Tasks.Count
        ? "ID task duplicati." : registry.Tasks.Select(Validate).FirstOrDefault(error => error is not null);
    public static DevelopmentTask Freeze(DevelopmentTask task) => task with { Arguments = Array.AsReadOnly(task.Arguments.ToArray()) };
}

/// <summary>Bounded UTF-16 text records. Chunk readers never accumulate an unbounded line.</summary>
public sealed class TaskOutputBuffer
{
    public const int LineLimit = 500, CharacterLimit = 262144, LineLength = 4096;
    private readonly object _gate = new();
    private readonly Queue<TaskOutput> _lines = new();
    private int _characters;
    private long _sequence, _dropped, _truncated;
    private bool _incomplete;
    public void Append(TaskOutputStream stream, string text, bool truncated = false, bool partial = false)
    {
        lock (_gate)
        {
            truncated |= text.Length > LineLength;
            text = text[..Math.Min(text.Length, LineLength)];
            _lines.Enqueue(new(++_sequence, DateTimeOffset.UtcNow, stream, text, truncated, partial)); _characters += text.Length;
            if (truncated) _truncated++;
            while (_lines.Count > LineLimit || _characters > CharacterLimit) { _characters -= _lines.Dequeue().Text.Length; _dropped++; }
        }
    }
    public TaskOutputSnapshot Snapshot() { lock (_gate) return new(_lines.ToArray(), _dropped, _truncated, _incomplete); }
    public void MarkIncomplete() { lock (_gate) _incomplete = true; }
    public void Clear() { lock (_gate) { _lines.Clear(); _characters = 0; _dropped = _truncated = 0; } }
}
