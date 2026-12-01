using System.Globalization;
using ProcBeacon.Core.Models;

namespace ProcBeacon.Core.Workspaces;

// E1.1 rule, deliberately independent from exact ProcessIdentity and process action checks.
public static class InformationalCreationMatcher
{
    public static string Compare(DateTimeOffset? native, DateTimeOffset? wmi)
    {
        if (native is null || wmi is null) return "CreationMissingOrInvalid";
        if (wmi.Value.UtcTicks % 10 != 0) return "UnexpectedWmiPrecision";
        if (native.Value == wmi.Value) return "Exact";
        return native.Value.UtcTicks / 10 == wmi.Value.UtcTicks / 10 ? "SameUtcMicrosecond" : "DifferentUtcMicrosecond";
    }
    public static bool Matches(ProcessIdentity expected, ProcessIdentity before, ProcessIdentity after,
        bool alive, int? wmiPid, DateTimeOffset? wmiCreation) => alive && expected == before && expected == after &&
        wmiPid == expected.ProcessId && Compare(before.CreatedAt, wmiCreation) is "Exact" or "SameUtcMicrosecond";

    public static DateTimeOffset? ParseCimCreation(string? value)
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
}
