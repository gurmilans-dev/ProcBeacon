using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using ProcBeacon.Cli;
using ProcBeacon.Core.Models;
using ProcBeacon.Windows.Collectors;

const string help = """
ProcBeacon — verifica di porte e processi Windows (Fase 0)

  ProcBeacon.Cli [--port 0..65535] [--pid PID] [--protocol tcp|udp] [--ipv4|--ipv6] [--json]
  ProcBeacon.Cli --processes [--pid PID] [--json]
  ProcBeacon.Cli --help

Il filtro --port riguarda la porta locale. I filtri combinati sono in AND.
Senza filtri vengono elencati tutti gli endpoint e i relativi processi.
Memoria: working set fisico in MiB. '-' indica un dato non disponibile.
Exit code: 0=raccolta completa, 1=risultato parziale, 2=argomenti/errore fatale, 130=annullata.
""";

CliOptions options;
try { options = CliOptions.Parse(args); }
catch (ArgumentException exception)
{
    Console.Error.WriteLine(exception.Message);
    Console.Error.WriteLine(help);
    return 2;
}
if (options.Help) { Console.WriteLine(help); return 0; }
if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("ProcBeacon richiede Windows.");
    return 2;
}

using var cancellation = new CancellationTokenSource();
ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
Console.CancelKeyPress += handler;
try
{
    var processCollector = new WindowsProcessCollector();
    var jsonOptions = new JsonSerializerOptions { WriteIndented = true };
    jsonOptions.Converters.Add(new JsonStringEnumConverter());
    if (options.Processes)
    {
        var result = await processCollector.CollectAsync(options.Filter.ProcessId, cancellation.Token);
        if (options.Json)
            Console.WriteLine(JsonSerializer.Serialize(result, jsonOptions));
        else
        {
            Console.WriteLine($"Processi: {result.Items.Count} | inizio raccolta UTC: {result.CapturedAt:O}");
            foreach (var process in result.Items) PrintProcess(process);
            PrintIssues(result.Issues);
        }
        return result.IsComplete ? 0 : 1;
    }

    var endpoints = await new WindowsPortCollector().CollectAsync(options.Filter, cancellation.Token);
    // Read only owners actually present in this endpoint snapshot. Avoid unrelated access-denied noise.
    var owners = new Dictionary<int, ProcessSnapshot>();
    var issues = new List<CollectionIssue>(endpoints.Issues);
    foreach (int pid in endpoints.Items.Where(e => e.OwnerProcessId.HasValue)
        .Select(e => e.OwnerProcessId!.Value).Distinct())
    {
        var result = await processCollector.CollectAsync(pid, cancellation.Token);
        foreach (var process in result.Items) owners[process.ProcessId] = process;
        issues.AddRange(result.Issues);
    }

    if (options.Json)
    {
        // Explicit DTO: IPAddress itself is not a suitable System.Text.Json contract.
        var data = new
        {
            endpoints.CapturedAt,
            IsComplete = issues.Count == 0,
            Items = endpoints.Items.Select(e => new
            {
                e.Protocol, AddressFamily = e.LocalAddress.AddressFamily.ToString(),
                LocalAddress = e.LocalAddress.ToString(), e.LocalPort,
                RemoteAddress = e.RemoteAddress?.ToString(), e.RemotePort, e.State, e.OwnerProcessId,
                Process = e.OwnerProcessId is int pid ? owners.GetValueOrDefault(pid) : null
            }),
            Issues = issues
        };
        Console.WriteLine(JsonSerializer.Serialize(data, jsonOptions));
    }
    else
    {
        Console.WriteLine($"Endpoint: {endpoints.Items.Count} | inizio raccolta UTC: {endpoints.CapturedAt:O}");
        Console.WriteLine($"{"PROTO",-5} {"LOCALE",-30} {"REMOTO",-30} {"STATO",-13} {"PID",7}  PROCESSO");
        foreach (var e in endpoints.Items)
        {
            string name = e.OwnerProcessId is int pid ? owners.GetValueOrDefault(pid)?.Name ?? "-" : "-";
            Console.WriteLine($"{e.Protocol,-5} {Endpoint(e.LocalAddress, e.LocalPort),-30} " +
                $"{Endpoint(e.RemoteAddress, e.RemotePort),-30} {e.State?.ToString() ?? "-",-13} " +
                $"{e.OwnerProcessId?.ToString(CultureInfo.InvariantCulture) ?? "-",7}  {name}");
        }
        foreach (var process in owners.Values.OrderBy(p => p.ProcessId)) PrintProcess(process);
        PrintIssues(issues);
    }
    return issues.Count == 0 ? 0 : 1;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Raccolta annullata.");
    return 130;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"Errore: {exception.Message}");
    return 2;
}
finally { Console.CancelKeyPress -= handler; }

static string Endpoint(IPAddress? address, int? port) => address is null || port is null
    ? "-" : new IPEndPoint(address, port.Value).ToString();

static void PrintProcess(ProcessSnapshot process)
{
    string memory = process.WorkingSetBytes is long bytes
        ? (bytes / 1048576.0).ToString("F1", CultureInfo.InvariantCulture) : "-";
    Console.WriteLine($"PID {process.ProcessId}: {process.Name ?? "-"} | {memory} MiB | " +
        $"creato UTC: {process.CreatedAt?.ToString("O") ?? "-"}\n  {process.ExecutablePath ?? "-"}");
}

static void PrintIssues(IReadOnlyList<CollectionIssue> issues)
{
    foreach (var issue in issues)
        Console.Error.WriteLine($"[{issue.Kind}] {issue.Source} PID={issue.ProcessId?.ToString() ?? "-"} " +
            $"Win32={issue.NativeErrorCode?.ToString() ?? "-"}: {issue.Message}");
}
