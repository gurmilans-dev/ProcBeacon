using ProcBeacon.Core.Models;

namespace ProcBeacon.AttributionExperiment;

public enum AttributionState { Confirmed, Inferred, Unknown }
public sealed record ServiceRoot(string Id, string Directory);
public sealed record ProjectRoot(string Id, string Directory, IReadOnlyList<ServiceRoot> Services);
public sealed record Evidence(string Source, string Code, string? Project = null, string? Service = null, string? RelativePath = null);
public sealed record Attribution(AttributionState State, string Reason, string? Project, string? Service, IReadOnlyList<Evidence> Evidence);
public sealed record ManualBinding(ProcessIdentity Identity, string Project, string? Service);
public sealed record ParentObservation(int? ProcessId, ProcessIdentity? Identity, bool Alive, string Status);

// Absolute paths exist only inside the experimental reader/algorithm, not in report DTOs.
internal sealed record EntryPoint(string Status, string? AbsolutePath)
{
    public override string ToString() => $"EntryPoint({Status}, path omitted)";
}
internal sealed record ContextObservation(ProcessIdentity? Expected, bool NativeStable, bool ExactWmiIdentity,
    string Status, EntryPoint Entry, long? CreationDeltaTicks, int? ParentPid, ParentObservation? Parent,
    bool NameAvailable, bool CommandLineAvailable, bool CreationAvailable)
{
    internal TimestampDiagnostic? Timestamp { get; init; }
    internal bool InformationalWmiIdentity { get; init; }
    public bool Trusted => NativeStable && (ExactWmiIdentity || InformationalWmiIdentity) && Status == "Available";
    public override string ToString() => $"ContextObservation({Status}, raw metadata omitted)";
}

public sealed record ScenarioResult(int Repetition, string Scenario, string Source, AttributionState State,
    string Reason, string? Project, string? Service, IReadOnlyList<Evidence> Evidence,
    bool NativeIdentityStable, bool WmiExactIdentity, long? CreationDeltaTicks,
    bool NameAvailable, bool ImageAvailable, bool CommandLineAvailable, bool CreationAvailable,
    bool ParentPidAvailable, string ParentStatus, bool MatchesGroundTruth, double QueryMilliseconds)
{
    public TimestampDiagnostic? Timestamp { get; init; }
}

// No raw date, PID, argv or absolute path is persisted in timestamp diagnostics.
public sealed record TimestampDiagnostic(bool NativePresent, bool WmiPresent, long? NativeMinusWmiTicks,
    long NativeSubMicrosecondTicks, int? WmiOffsetMinutes, bool Exact, bool SameUtcMicrosecond,
    string Comparison, bool InformationalMatchAccepted);

public sealed record CheckResult(string Name, bool Passed, string EvidenceKind);

public sealed record RestartResult(int Repetition, AttributionState State, string Reason,
    string? Project, string? Service, IReadOnlyList<Evidence> Evidence, bool NativeIdentityStable,
    bool WmiExactIdentity, TimestampDiagnostic? Timestamp, bool MatchesGroundTruth);
