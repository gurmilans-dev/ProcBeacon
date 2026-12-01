using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProcBeacon.AttributionExperiment;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        try
        {
            if (!OperatingSystem.IsWindows() || !File.Exists("ProcBeacon.sln")) throw new InvalidOperationException("RunFromWindowsRepositoryRoot");
            string? node = null; string output = Path.Combine(".tools", "e1", "results.json"); int repetitions = 10;
            for (int index = 0; index < args.Length; index++)
            {
                string value = index + 1 < args.Length ? args[++index] : throw new ArgumentException("MissingOptionValue");
                switch (args[index - 1])
                {
                    case "--node": node = value; break;
                    case "--output": output = value; break;
                    case "--repeat" when int.TryParse(value, out int count) && count is >= 1 and <= 10: repetitions = count; break;
                    default: throw new ArgumentException("UnsupportedOption");
                }
            }
            if (node is null || !SafePath.IsLocalAbsolute(node) || !File.Exists(node) || !Path.GetFileName(node).Equals("node.exe", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("ExplicitAbsoluteNodeExecutableRequired");
            string destination = Path.GetFullPath(output), allowed = Path.GetFullPath(Path.Combine(".tools", "e1"));
            if (!SafePath.Contains(allowed, destination)) throw new ArgumentException("OutputMustRemainInsideToolsE1");
            using var cancellation = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
            var report = await ExperimentRunner.RunAsync(node, repetitions, cancellation.Token);
            string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } });
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await File.WriteAllTextAsync(destination, json + Environment.NewLine);
            using var parsed = JsonDocument.Parse(json);
            Console.WriteLine($"E1.1 completed: {parsed.RootElement.GetProperty("Decision").GetString()}; report sanitized; controlled fixtures cleaned up.");
            return 0; // Completed experiment, not an assertion that the feasibility gate passed.
        }
        catch (OperationCanceledException) { Console.Error.WriteLine("E1 canceled; cooperative fixture cleanup attempted."); return 2; }
        catch (Exception error)
        {
            // Exception messages can contain paths/argv: never print them or stack traces.
            Console.Error.WriteLine("E1 failed: " + error.GetType().Name + "; no raw metadata emitted."); return 1;
        }
    }
}
