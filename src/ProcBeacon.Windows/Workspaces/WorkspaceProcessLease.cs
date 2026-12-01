using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using ProcBeacon.Core.Models;

namespace ProcBeacon.Windows.Workspaces;

// Separate query-only implementation: never shares a normalization rule with process actions.
internal sealed class WorkspaceProcessLease : IDisposable
{
    private readonly SafeProcessHandle _handle;
    internal WorkspaceProcessLease(int pid) => _handle = Native.OpenProcess(0x1000 | 0x100000, false, pid);
    internal bool Valid => !_handle.IsInvalid;
    internal bool Alive => Native.WaitForSingleObject(_handle, 0) switch
    { 258 => true, 0 => false, _ => throw new Win32Exception(Marshal.GetLastWin32Error()) };
    internal ProcessIdentity Read()
    {
        uint pid = Native.GetProcessId(_handle);
        if (pid == 0 || !Native.GetProcessTimes(_handle, out long created, out _, out _, out _)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return new(checked((int)pid), DateTimeOffset.FromFileTime(created).ToUniversalTime());
    }
    internal bool IsCurrentAccount()
    {
        if (!Native.OpenProcessToken(_handle, 8, out var token)) return false;
        using (token)
        using (var owner = new WindowsIdentity(token.DangerousGetHandle()))
        using (var current = WindowsIdentity.GetCurrent())
            return owner.User is { } sid && sid == current.User;
    }
    internal bool IsNodeImage()
    {
        var buffer = new StringBuilder(32768); uint size = (uint)buffer.Capacity;
        return Interop.NativeMethods.QueryFullProcessImageNameW(_handle, 0, buffer, ref size) &&
            Path.GetFileName(buffer.ToString()).Equals("node.exe", StringComparison.OrdinalIgnoreCase);
    }
    public void Dispose() => _handle.Dispose();
    private static class Native
    {
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)] internal static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)] internal static extern uint GetProcessId(SafeProcessHandle process);
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)] internal static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
        [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    }
}
