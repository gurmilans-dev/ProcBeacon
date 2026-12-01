using System.Diagnostics;
using System.IO;
using System.Windows;

namespace ProcBeacon.App.Services;

public interface IProcessActions
{
    void Copy(string text);
    Task OpenFolderAsync(string executablePath, CancellationToken cancellationToken);
}

public static class ExecutablePathPolicy
{
    // Lexical validation only; filesystem validation runs on a worker at action time.
    public static string? NormalizeLocalExecutable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length < 4 || !char.IsAsciiLetter(path[0]) ||
            path[1] != ':' || path[2] != '\\' || path.AsSpan(2).Contains(':') ||
            path.Any(char.IsControl) || path.Contains('"') || path.IndexOfAny(['*', '?', '<', '>', '|']) >= 0)
            return null;
        try
        {
            string full = Path.GetFullPath(path);
            return string.Equals(Path.GetExtension(full), ".exe", StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    public static string ValidateExistingFolder(string path)
    {
        string full = NormalizeLocalExecutable(path) ?? throw new ArgumentException("Percorso eseguibile locale non valido.");
        if (!File.Exists(full)) throw new FileNotFoundException("Eseguibile non disponibile o non accessibile.", full);
        string folder = Path.GetDirectoryName(full) ?? throw new ArgumentException("Cartella non disponibile.");
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Cartella non disponibile o non accessibile.");
        return folder;
    }
}

public sealed class WindowsProcessActions : IProcessActions
{
    public void Copy(string text) => Clipboard.SetText(text);

    public Task OpenFolderAsync(string executablePath, CancellationToken cancellationToken) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        string folder = ExecutablePathPolicy.ValidateExistingFolder(executablePath);
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        { UseShellExecute = false };
        start.ArgumentList.Add(folder); // Fixed executable and one argument; no shell or executable launch from collected data.
        cancellationToken.ThrowIfCancellationRequested();
        using var explorer = Process.Start(start);
    }, cancellationToken);
}
