using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ProcBeacon.Windows.Collectors;

public static class WindowsProcessorCapacity
{
    /// <summary>All active logical processors, across groups; independent of this process's affinity.</summary>
    public static int GetLogicalProcessorCount()
    {
        uint count = GetActiveProcessorCount(ushort.MaxValue);
        if (count == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        return checked((int)count);
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint GetActiveProcessorCount(ushort groupNumber);
}
