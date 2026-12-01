using ProcBeacon.Core.Models;

namespace ProcBeacon.AttributionExperiment;

internal sealed record IdentityComparison(bool Accepted, bool NativeStable, string Reason);

// Informational WMI correlation only. Never replaces ProcessIdentity equality or an action check.
internal static class InformationalIdentityMatcher
{
    internal static string CompareCreation(DateTimeOffset? native, DateTimeOffset? wmi)
    {
        if (native is null || wmi is null) return "CreationMissingOrInvalid";
        // The strict CIM parser supplies whole microseconds, not an arbitrary lower precision.
        if (wmi.Value.UtcTicks % 10 != 0) return "UnexpectedWmiPrecision";
        if (native.Value == wmi.Value) return "Exact";
        // Equality after truncation to the documented six-digit CIM representation.
        // This is directional: the next microsecond and even a 1-tick boundary crossing fail.
        return native.Value.UtcTicks / 10 == wmi.Value.UtcTicks / 10
            ? "SameUtcMicrosecond" : "DifferentUtcMicrosecond";
    }

    internal static IdentityComparison Match(ProcessIdentity expected, ProcessIdentity before,
        ProcessIdentity after, bool alive, int? wmiPid, DateTimeOffset? wmiCreation)
    {
        if (!alive) return new(false, false, "Exited");
        // Native incarnation remains exact even for a 1-tick change in the same microsecond.
        if (before != expected || after != expected) return new(false, false, "NativeIdentityChanged");
        if (wmiPid != expected.ProcessId) return new(false, true, "WmiPidMismatchOrMissing");
        string comparison = CompareCreation(before.CreatedAt, wmiCreation);
        return new(comparison is "Exact" or "SameUtcMicrosecond", true, comparison);
    }
}
