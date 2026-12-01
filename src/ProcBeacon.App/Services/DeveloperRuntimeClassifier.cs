using System.IO;
using System.Text.RegularExpressions;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.Services;

public sealed record RuntimeIdentification(ProcessSnapshot Process, string Runtime, string Confidence, string Detail)
{
    public int ProcessId => Process.ProcessId;
    public string Name => Process.Name ?? "n/d";
    public string Path => Process.ExecutablePath ?? "n/d";
}

public static partial class DeveloperRuntimeClassifier
{
    public static RuntimeIdentification? Identify(ProcessSnapshot process)
    {
        string name = Normalize(process.Name);
        string pathName = Normalize(Path.GetFileName(process.ExecutablePath));
        string? fromPath = Match(pathName), fromName = Match(name);
        if (fromPath is null && fromName is null) return null;
        bool aligned = fromPath is not null && ExecutablePathPolicy.NormalizeLocalExecutable(process.ExecutablePath) is not null
            && (name.Length == 0 || pathName == name);
        return new(process, aligned ? fromPath! : fromName ?? fromPath!, aligned ? "Eseguibile riconosciuto" : "Indizio",
            aligned ? "Regola esplicita sul nome finale del percorso eseguibile. Versione, firma e contenuto del binario non verificati."
            : "Solo nome accessibile o metadati discordanti: identificazione indicativa, non attestazione del runtime. Nessuna deduzione dalla porta.");
    }
    private static string Normalize(string? value)
    {
        string name = value?.Trim().ToLowerInvariant() ?? string.Empty;
        return name.EndsWith(".exe", StringComparison.Ordinal) ? name[..^4] : name;
    }
    private static string? Match(string name) => name switch
    {
        "node" => "Node.js", "java" or "javaw" => "Java", "dotnet" => ".NET host",
        "postgres" => "PostgreSQL", "mysqld" => "MySQL", "redis-server" => "Redis",
        "mongod" => "MongoDB", "php" or "php-cgi" => "PHP", "ruby" => "Ruby",
        _ => PythonName().IsMatch(name) ? "Python" : null
    };
    [GeneratedRegex(@"^python(?:w|\d+(?:\.\d+)*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex PythonName();
}
