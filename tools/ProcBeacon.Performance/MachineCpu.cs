using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ProcBeacon.Performance;

internal static class MachineCpu
{
    internal readonly record struct Times(ulong Idle, ulong Kernel, ulong User);
    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        internal uint Low, High;
        internal readonly ulong Value => ((ulong)High << 32) | Low;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    internal static Times Read()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return new(idle.Value, kernel.Value, user.Value);
    }

    internal static double Busy(Times first, Times last)
    {
        double total = (double)(last.Kernel - first.Kernel) + (last.User - first.User);
        // Kernel time already includes idle time. This is machine utilization,
        // not process CPU divided by the logical processor count.
        return total > 0 ? 100 * (1 - (last.Idle - first.Idle) / total) : 0;
    }
}
