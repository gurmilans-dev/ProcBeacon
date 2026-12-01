using System.Runtime.InteropServices;

namespace ProcBeacon.AttributionExperiment;

internal static class NodeEntryParser
{
    internal static EntryPoint Extract(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return new("MissingCommandLine", null);
        if (commandLine.Length > 32768 || commandLine.Contains('\0') || !QuotesBalanced(commandLine)) return new("InvalidCommandLine", null);
        nint buffer = Native.CommandLineToArgvW(commandLine, out int count);
        if (buffer == 0) return new("ArgumentParsingFailed", null);
        try
        {
            string image = Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer)) ?? "";
            if (!string.Equals(Path.GetFileName(image), "node.exe", StringComparison.OrdinalIgnoreCase)) return new("UnsupportedRuntime", null);
            bool positional = false;
            for (int index = 1; index < count; index++)
            {
                string argument = Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, index * nint.Size)) ?? "";
                if (!positional && argument == "--") { positional = true; continue; }
                if (!positional && argument is "--no-warnings" or "--trace-warnings" or "--watch") continue;
                if (argument.StartsWith('-') || argument.Length == 0) return new("UnsupportedOptionOrMode", null);
                // Do not materialize or preserve any arguments following the entrypoint.
                if (!SafePath.IsLocalAbsolute(argument)) return new("RelativeOrUnsupportedEntry", null);
                if (Path.GetExtension(argument).ToLowerInvariant() is not (".js" or ".mjs" or ".cjs")) return new("UnsupportedEntryType", null);
                return new("AbsoluteEntry", argument);
            }
            return new("NoEntryPoint", null);
        }
        finally { _ = Native.LocalFree(buffer); }
    }

    private static bool QuotesBalanced(string text)
    {
        bool quoted = false; int slashes = 0;
        foreach (char c in text)
        {
            if (c == '"' && slashes % 2 == 0) quoted = !quoted;
            slashes = c == '\\' ? slashes + 1 : 0;
        }
        return !quoted;
    }
    private static class Native
    {
        [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern nint CommandLineToArgvW(string commandLine, out int count);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        internal static extern nint LocalFree(nint memory);
    }
}
