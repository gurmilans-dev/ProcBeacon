using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ProcBeacon.Windows.Interop;

internal sealed class SafePdhQuery : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafePdhQuery() : base(true) { }
    protected override bool ReleaseHandle() => PerformanceNative.PdhCloseQuery(handle) == 0;
}

internal static class PerformanceNative
{
    internal const uint MoreData = 0x800007D2, NoObject = 0xC0000BB8, NoCounter = 0xC0000BB9;
    internal const uint FormatDouble = 0x200 | 0x8000; // PDH_FMT_DOUBLE | PDH_FMT_NOCAP100
    [StructLayout(LayoutKind.Sequential)]
    internal struct FormattedValue { internal uint Status; internal double Value; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct FormattedItem { internal IntPtr Name; internal FormattedValue Value; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct CounterInfoPrefix
    {
        internal uint Length, Type, Version, Status;
        internal int Scale, DefaultScale;
        internal UIntPtr UserData, QueryUserData;
        internal IntPtr FullPath;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct MemoryStatus
    {
        internal uint Length, MemoryLoad;
        internal ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile,
            TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern uint PdhOpenQueryW(string? source, UIntPtr userData, out SafePdhQuery query);
    [DllImport("pdh.dll", ExactSpelling = true)]
    internal static extern uint PdhCloseQuery(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern uint PdhAddEnglishCounterW(SafePdhQuery query, string path, UIntPtr userData, out IntPtr counter);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern uint PdhAddCounterW(SafePdhQuery query, string path, UIntPtr userData, out IntPtr counter);
    [DllImport("pdh.dll", ExactSpelling = true)]
    internal static extern uint PdhRemoveCounter(IntPtr counter);
    [DllImport("pdh.dll", ExactSpelling = true)]
    internal static extern uint PdhCollectQueryData(SafePdhQuery query);
    [DllImport("pdh.dll", ExactSpelling = true)]
    internal static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out FormattedValue value);
    [DllImport("pdh.dll", ExactSpelling = true)]
    internal static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bytes, out uint count, IntPtr buffer);
    [DllImport("pdh.dll", ExactSpelling = true)]
    internal static extern uint PdhGetCounterInfoW(IntPtr counter, [MarshalAs(UnmanagedType.Bool)] bool explain, ref uint bytes, IntPtr buffer);
}
