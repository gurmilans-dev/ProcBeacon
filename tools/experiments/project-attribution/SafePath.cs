using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ProcBeacon.AttributionExperiment;

internal static class SafePath
{
    internal static bool IsLocalAbsolute(string value) => value.Length > 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' &&
        value[2] == '\\' && !value[2..].Contains(':') && !value.Any(char.IsControl) && !value.Contains('"');

    internal static string? Canonical(string path)
    {
        if (!IsLocalAbsolute(path)) return null;
        try
        {
            string full = Path.GetFullPath(path);
            string current = Path.GetPathRoot(full)!;
            foreach (string component in full[current.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, component);
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return null;
            }
            using var handle = Native.CreateFileW(full, 0x80, 7, 0, 3, 0x02000000, 0);
            if (handle.IsInvalid) return null;
            var buffer = new StringBuilder(32768);
            uint size = Native.GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
            if (size == 0 || size >= buffer.Capacity) return null;
            string final = buffer.ToString();
            if (final.StartsWith("\\\\?\\", StringComparison.Ordinal)) final = final[4..];
            return IsLocalAbsolute(final) ? final.TrimEnd('\\') : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    // Ordinal component comparison is conservative on case-sensitive Windows directories.
    internal static bool Contains(string root, string path) => path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.Ordinal);

    private static class Native
    {
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint length, uint flags);
    }
}
