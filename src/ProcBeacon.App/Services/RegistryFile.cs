using System.IO;

namespace ProcBeacon.App.Services;

internal static class RegistryFile
{
    internal static FileStream AcquireWriteLease(string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        // Hold this lease from the fingerprint read through replacement and cleanup.
        // Keeping the empty lock file avoids a close/delete race between writers.
        return new FileStream(destination + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    internal static bool HasRecovery(string destination)
    {
        string directory = Path.GetDirectoryName(destination)!;
        return Directory.Exists(directory) && Directory.EnumerateFiles(directory,
            Path.GetFileName(destination) + ".*.recovery").Any();
    }

    internal static void Replace(string source, string destination, Action<string, string, string> replace)
    {
        string backup = destination + "." + Guid.NewGuid().ToString("N") + ".recovery";
        try { replace(source, destination, backup); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Windows can report failure after moving the original. Restore only
            // into a missing destination and retain the backup if that fails.
            if (!File.Exists(destination) && File.Exists(backup))
            {
                try { File.Move(backup, destination); }
                catch (Exception restore) when (restore is IOException or UnauthorizedAccessException) { }
            }
            throw;
        }
        DeleteIfPossible(backup);
    }

    internal static void DeleteIfPossible(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
