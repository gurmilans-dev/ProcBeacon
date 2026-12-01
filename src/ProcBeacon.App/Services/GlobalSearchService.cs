using System.Globalization;
using System.Net.NetworkInformation;
using ProcBeacon.App.Models;

namespace ProcBeacon.App.Services;

public interface IGlobalSearchService
{
    Task<GlobalSearchResponse> SearchAsync(GlobalSearchSource source, string query, CancellationToken token);
}

/// <summary>Only immutable in-memory facts; no WPF, filesystem, native queries or I/O.</summary>
public sealed class GlobalSearchService : IGlobalSearchService
{
    public const int QueryLimit = 256, ProcessLimit = 32768, EndpointLimit = 262144, PerGroupLimit = 8;
    private static readonly (int Port, string Usage)[] ConventionalPorts = [(3000, "Web dev"), (5173, "Vite"), (5432, "PostgreSQL"), (8000, "HTTP dev"), (8080, "HTTP alternativo"), (3306, "MySQL"), (6379, "Redis"), (9229, "Debugger Node")];
    public Task<GlobalSearchResponse> SearchAsync(GlobalSearchSource source, string query, CancellationToken token) =>
        Task.Run(() => Search(source, query, token), token);

    public GlobalSearchResponse Search(GlobalSearchSource source, string query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); string text = query.Trim();
        if (text.Length > QueryLimit) return new([], $"Usa al massimo {QueryLimit} caratteri.");
        bool pidOnly = text.StartsWith("pid:", StringComparison.OrdinalIgnoreCase), portOnly = text.StartsWith("port:", StringComparison.OrdinalIgnoreCase);
        string numberText = pidOnly ? text[4..].Trim() : portOnly ? text[5..].Trim() : text;
        int? number = int.TryParse(numberText, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) ? parsed : null;
        if (pidOnly && number is null) return new([], "PID non valido: usa pid: seguito da un numero fra 0 e 2147483647.");
        if (portOnly && number is not (>= 1 and <= 65535)) return new([], "Porta locale non valida: usa port: seguito da un numero fra 1 e 65535.");
        string[] terms = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        bool Matches(string value) => terms.All(term => value.Contains(term, StringComparison.OrdinalIgnoreCase));
        var results = new List<GlobalSearchResult>();
        bool capped = source.Processes.Count > ProcessLimit || source.Endpoints.Count > EndpointLimit;
        string quality = (source.Partial || capped ? " · parziale" : "") + (source.Previous ? " · dati precedenti" : "");
        if (!pidOnly && number is >= 1 and <= 65535) AddPort(number.Value, false);
        if (text.Length == 0)
        {
            AddSections(true);
            foreach (var port in ConventionalPorts) { token.ThrowIfCancellationRequested(); AddPort(port.Port, true, port.Usage); }
        }
        else
        {
            if (!pidOnly && !portOnly)
            foreach (var workspace in source.Workspaces)
            {
                token.ThrowIfCancellationRequested();
                if (Matches(workspace.Name)) results.Add(new("workspace:" + workspace.Id, "Workspace", workspace.Name,
                    workspace.Directory + " · registrato", workspace.Directory + "\nRegistrazione locale, non prova di esecuzione.", new(SearchTargetKind.Workspace, workspace.Id)));
                foreach (var service in workspace.Services)
                {
                    token.ThrowIfCancellationRequested();
                    if (Matches(workspace.Name + " " + service.Name)) results.Add(new($"service:{workspace.Id}:{service.Id}", "Servizi registrati", workspace.Name + " / " + service.Name,
                        service.RelativeDirectory + " · registrato, attività non dedotta", workspace.Directory + "\n" + service.RelativeDirectory + "\nLa registrazione non dimostra un processo attivo.",
                        new(SearchTargetKind.Service, workspace.Id, service.Id)));
                }
            }
            if (!portOnly && source.ProcessesAvailable)
            foreach (var candidate in source.Processes.Take(ProcessLimit))
            {
                token.ThrowIfCancellationRequested(); var process = candidate.Process;
                bool exactPid = number == process.ProcessId;
                if (!exactPid && (pidOnly || !Matches((process.Name ?? "") + " " + (candidate.WorkspaceService == "n/d" ? "" : candidate.WorkspaceService)))) continue;
                string identity = process.Identity is { } id ? id.CreatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture) : "unverified:" + source.InventoryTime?.UtcTicks;
                string context = candidate.WorkspaceService == "n/d" ? "Contesto n/d" : candidate.WorkspaceService + " · " + candidate.Attribution;
                string detail = $"PID {process.ProcessId} · {context} · Working Set {candidate.Memory}" + (process.Identity is null ? " · identità n/d" : "") + quality;
                results.Add(new($"process:{process.ProcessId}:{identity}", "Processi osservati", process.Name ?? "Nome non disponibile", detail,
                    detail + "\nCreazione: " + (process.CreatedAt?.ToString("O", CultureInfo.InvariantCulture) ?? "non verificabile; nessuna selezione automatica dal solo PID") +
                    "\n" + (process.ExecutablePath ?? "Percorso non disponibile"), new(SearchTargetKind.Process, ProcessId: process.ProcessId, Identity: process.Identity, InventoryTime: source.InventoryTime)));
            }
            if (!pidOnly && !portOnly) AddSections(false);
        }
        var grouped = results.DistinctBy(r => r.Key).GroupBy(r => r.Group).ToArray();
        capped |= grouped.Any(g => g.Count() > PerGroupLimit);
        var ordered = grouped.OrderBy(g => Order(g.Key)).SelectMany(g => g
            .OrderBy(r => r.Target.Section is { } section ? (int)section : r.Target.ProcessId == number ? 0 : 1).ThenBy(r => r.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Target.ProcessId).ThenBy(r => r.Key, StringComparer.Ordinal)
            .Take(PerGroupLimit).Select((r, index) => r with { StartsGroup = index == 0 })).ToArray();
        token.ThrowIfCancellationRequested();
        string status = text.Length == 0 ? "Vai a una sezione o cerca nei dati disponibili. Porte suggerite: usi convenzionali, non runtime."
            : ordered.Length == 0 ? "Nessun risultato nei dati disponibili." : $"{ordered.Length} {(ordered.Length == 1 ? "risultato" : "risultati")} · Invio apre la destinazione selezionata.";
        if (!source.CatalogAvailable || !source.ProcessesAvailable || !source.NetworkAvailable) status += " Alcune sorgenti non sono disponibili.";
        if (capped) status += $" Risultati limitati a {PerGroupLimit} per gruppo; affina la ricerca. Limiti sorgente: {ProcessLimit:N0} processi / {EndpointLimit:N0} endpoint.";
        return new(ordered, status);

        int Order(string group) => text.Length == 0 ? group == "Sezioni" ? 0 : 1 : number is >= 1 and <= 65535
            ? group switch { "Porte locali" => 0, "Processi osservati" => 1, "Workspace" => 2, "Servizi registrati" => 3, _ => 4 }
            : group switch { "Workspace" => 0, "Servizi registrati" => 1, "Processi osservati" => 2, "Porte locali" => 3, _ => 4 };
        void AddSections(bool all)
        {
            foreach (var (section, name, alias) in new[] { (SearchSection.Workspaces, "Workspaces", "workspace progetti"), (SearchSection.Ports, "Ports", "porte endpoint"), (SearchSection.Processes, "Processes", "processi"), (SearchSection.System, "System", "sistema performance risorse") })
                if (all || Matches(name + " " + alias)) results.Add(new("section:" + section, "Sezioni", name, "Vai alla sezione", "Navigazione nella stessa applicazione; nessuna raccolta aggiuntiva.", new(SearchTargetKind.Section, Section: section)));
        }
        void AddPort(int port, bool conventional, string? usage = null)
        {
            int count = 0; var protocols = new HashSet<string>(); bool unknown = false;
            if (source.NetworkAvailable)
            foreach (var endpoint in source.Endpoints.Take(EndpointLimit))
            {
                token.ThrowIfCancellationRequested(); if (endpoint.LocalPort != port) continue;
                count++; protocols.Add(endpoint.Protocol.ToString().ToUpperInvariant() + "/" + (endpoint.LocalAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? "IPv4" : "IPv6"));
                unknown |= endpoint.Protocol == ProcBeacon.Core.Models.TransportProtocol.Tcp && (endpoint.State is null or TcpState.Unknown || !Enum.IsDefined(endpoint.State.Value));
            }
            string observations = !source.NetworkAvailable ? "Endpoint non disponibili" : count == 0 ? "Nessun endpoint osservato" : $"{count} endpoint osservati · {string.Join(", ", protocols.Order())}";
            observations += (unknown ? " · Unknown presente" : "") + quality;
            if (usage is not null) observations = $"Uso comune: {usage} · " + observations;
            results.Add(new("port:" + port, conventional ? "Porte convenzionali" : "Porte locali", $"Porta locale {port}", observations,
                observations + "\nFiltro locale esatto, tutti i protocolli e famiglie. Nessuna prova di porta libera, runtime o proprietà.\n" + (conventional ? "Suggerimento convenzionale, non rilevamento di un servizio." : "Destinazione di lookup, anche senza osservazioni."), new(SearchTargetKind.LocalPort, LocalPort: port)));
        }
    }
}
