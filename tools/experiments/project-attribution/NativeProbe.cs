using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using ProcBeacon.Core.Models;

namespace ProcBeacon.AttributionExperiment;

// Additional query-only lease is necessary for a stable handle before/after WMI.
// Existing collector remains unchanged and supplies the executable path/name.
internal sealed class NativeProbe : IDisposable
{
    private readonly SafeProcessHandle _handle;
    internal NativeProbe(int pid) => _handle = Native.OpenProcess(0x1000 | 0x100000, false, pid);
    internal bool Valid => !_handle.IsInvalid;
    internal bool Closed => _handle.IsClosed;
    internal ProcessIdentity Read()
    {
        if (!Valid) throw new Win32Exception(Marshal.GetLastWin32Error());
        uint pid = Native.GetProcessId(_handle);
        if (pid == 0 || !Native.GetProcessTimes(_handle, out long created, out _, out _, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return new(checked((int)pid), DateTimeOffset.FromFileTime(created).ToUniversalTime());
    }
    internal bool Alive => Native.WaitForSingleObject(_handle, 0) switch
    {
        258 => true, 0 => false, _ => throw new Win32Exception(Marshal.GetLastWin32Error())
    };
    internal static ProcessIdentity ReadCreatedHandle(SafeProcessHandle handle)
    {
        uint pid = Native.GetProcessId(handle);
        if (pid == 0 || !Native.GetProcessTimes(handle, out long created, out _, out _, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return new(checked((int)pid), DateTimeOffset.FromFileTime(created).ToUniversalTime());
    }
    internal static async Task<bool> WaitForExitSignalAsync(SafeProcessHandle handle, TimeSpan budget)
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            uint result = Native.WaitForSingleObject(handle, 0);
            if (result == 0) return true;
            if (result != 258) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (timer.Elapsed >= budget) return false;
            await Task.Delay(10).ConfigureAwait(false);
        }
    }
    public void Dispose() => _handle.Dispose();

    private static class Native
    {
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        internal static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        internal static extern uint GetProcessId(SafeProcessHandle process);
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        internal static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
    }
}
