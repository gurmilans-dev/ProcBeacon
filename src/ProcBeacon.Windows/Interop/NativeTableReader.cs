using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ProcBeacon.Windows.Interop;

internal delegate uint TableQuery(IntPtr buffer, ref uint size);

internal static class NativeTableReader
{
    internal const uint InsufficientBuffer = 122;
    private const uint MaxBufferBytes = 64 * 1024 * 1024;

    internal static byte[] Read(TableQuery query, CancellationToken cancellationToken)
    {
        uint size = 0;
        cancellationToken.ThrowIfCancellationRequested();
        uint status = query(IntPtr.Zero, ref size);
        cancellationToken.ThrowIfCancellationRequested();
        if (status != 0 && status != InsufficientBuffer)
            throw new Win32Exception(unchecked((int)status));

        // A network table can grow between the sizing call and the data call.
        for (int attempt = 0; attempt < 5; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (size < sizeof(uint) || size > MaxBufferBytes)
                throw new InvalidDataException($"Invalid native table size: {size}.");

            int capacity = checked((int)size);
            IntPtr buffer = Marshal.AllocHGlobal(capacity);
            try
            {
                status = query(buffer, ref size);
                cancellationToken.ThrowIfCancellationRequested();
                if (status == InsufficientBuffer)
                    continue;
                if (status != 0)
                    throw new Win32Exception(unchecked((int)status));
                if (size > capacity || size < sizeof(uint))
                    throw new InvalidDataException("Native table size exceeds its allocated buffer.");

                byte[] bytes = new byte[size];
                Marshal.Copy(buffer, bytes, 0, bytes.Length);
                cancellationToken.ThrowIfCancellationRequested();
                return bytes;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        throw new Win32Exception(1237, "The endpoint table kept growing; retry collection.");
    }
}
