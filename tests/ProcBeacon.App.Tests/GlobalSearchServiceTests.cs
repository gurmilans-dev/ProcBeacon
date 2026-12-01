using System.Net;
using System.Net.NetworkInformation;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.App.Tests;

public sealed class GlobalSearchServiceTests
{
    internal static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch.AddDays(500);
    internal static readonly WorkspaceRegistration Atlas = new(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), "Atlas", @"C:\Fixture\Atlas", [new(Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"), "API", @"apps\api")]);
    internal static SearchProcess Process(int pid = 5173, string name = "node", string workspace = "Atlas / API") =>
        new(new(pid, name, @"C:\Fixture\" + new string('x', 260) + @"\node.exe", 134217728, At.AddMinutes(-10)), workspace, "Inferito", "128 MiB");
    internal static GlobalSearchSource Source() => new([Atlas], [Process()],
        [new(TransportProtocol.Tcp, IPAddress.Loopback, 5173, IPAddress.Any, 0, TcpState.Unknown, 5173),
         new(TransportProtocol.Udp, IPAddress.IPv6Loopback, 5173, null, null, null, 5173),
         new(TransportProtocol.Tcp, IPAddress.Loopback, 9000, IPAddress.Loopback, 5173, TcpState.Established, 99)],
        true, true, true, true, false, At, At, "Fixture · inventario/rete parziali");
    private static GlobalSearchResponse Search(GlobalSearchSource source, string query) => new GlobalSearchService().Search(source, query, default);

    [Fact]
    public void RegisteredNamesAndServicesAreTypedAndDoNotClaimRunningProcesses()
    {
        var source = Source() with { Processes = [] };
        var workspace = Assert.Single(Search(source, "atL").Results, r => r.Target.Kind == SearchTargetKind.Workspace);
        Assert.Equal(Atlas.Id, workspace.Target.WorkspaceId); Assert.Contains(Atlas.Directory, workspace.Information);
        var service = Assert.Single(Search(source, "atlas ap").Results);
        Assert.Equal(SearchTargetKind.Service, service.Target.Kind); Assert.Equal(Atlas.Services[0].Id, service.Target.ServiceId);
        Assert.Contains("non dimostra", service.Information);
        Assert.DoesNotContain(Search(source, "arbitrary-unregistered-directory").Results, r => r.Target.Kind == SearchTargetKind.Workspace);
    }
    [Fact]
    public void DuplicateNamesRemainDistinctAndNumbersDisambiguatePidAndLocalPort()
    {
        var processes = Enumerable.Range(0, 5).Select(i => Process(5173 + i, workspace: i == 0 ? "Atlas / API" : "Other / Web")).ToArray();
        var source = Source() with { Processes = processes.Append(processes[0]).ToArray() };
        var nodes = Search(source, "NODE").Results;
        Assert.Equal(5, nodes.Count); Assert.Equal(5, nodes.Select(r => r.Key).Distinct().Count());
        Assert.All(nodes, r => { Assert.Contains("PID", r.Detail); Assert.Contains("Working Set", r.Detail); Assert.Contains("Creazione:", r.Information); });
        Assert.Single(Search(source, "node Atlas").Results);
        var numeric = Search(source, "5173").Results;
        Assert.Equal(SearchTargetKind.LocalPort, numeric[0].Target.Kind);
        Assert.Contains(numeric, r => r.Target.Kind == SearchTargetKind.Process && r.Target.ProcessId == 5173);
        var pid = Assert.Single(Search(source, "PID: 5173").Results); Assert.Equal(SearchTargetKind.Process, pid.Target.Kind);
        Assert.Equal(processes[0].Process.Identity, pid.Target.Identity);
        Assert.Equal(SearchTargetKind.LocalPort, Assert.Single(Search(source, "port:5173").Results).Target.Kind);
    }
    [Fact]
    public void LocalPortAggregatesEveryLocalProtocolFamilyAndPreservesUnknownWithoutUsingRemotePorts()
    {
        var port = Assert.Single(Search(Source(), "port:5173").Results);
        Assert.Contains("2 endpoint", port.Detail); Assert.Contains("TCP/IPv4", port.Detail); Assert.Contains("UDP/IPv6", port.Detail); Assert.Contains("Unknown", port.Detail);
        Assert.Contains("Nessuna prova di porta libera", port.Information);
        var unobserved = Assert.Single(Search(Source(), "port:3000").Results); Assert.Contains("Nessun endpoint osservato", unobserved.Detail);
        var missing = Assert.Single(Search(Source() with { NetworkAvailable = false }, "port:5173").Results);
        Assert.Contains("non disponibili", missing.Detail); Assert.DoesNotContain("0 endpoint", missing.Detail);
    }
    [Fact]
    public void PrefixValidationDoesNotFallBackToTextAndLongPathsAreDisplayOnly()
    {
        foreach (string query in new[] { "pid:", "pid:-1", "pid:2147483648", "pid:+4", "port:", "port:0", "port:65536", "port:abc" })
        { var response = Search(Source(), query); Assert.Empty(response.Results); Assert.Contains("valid", response.Status); }
        Assert.Contains(Search(Source() with { Processes = [Process(0)] }, "pid:0").Results, r => r.Target.ProcessId == 0);
        Assert.Equal(65535, Assert.Single(Search(Source(), "port:65535").Results).Target.LocalPort);
        Assert.Empty(Search(Source(), new string('n', GlobalSearchService.QueryLimit + 1)).Results);
        var process = Assert.Single(Search(Source(), "node").Results); Assert.Contains(new string('x', 260), process.Information);
        Assert.Empty(Search(Source(), new string('x', 50)).Results); // No path/argv/filesystem search.
    }
    [Fact]
    public void UnavailablePreviousAndPartialSourcesRemainDistinctFromAnEmptyCompleteSearch()
    {
        var unavailable = Source() with { CatalogAvailable = false, ProcessesAvailable = false, NetworkAvailable = false, Previous = true };
        var response = Search(unavailable, "not-found"); Assert.Empty(response.Results); Assert.Contains("sorgenti", response.Status);
        Assert.Empty(Search(unavailable, "pid:5173").Results);
        var port = Assert.Single(Search(unavailable, "port:5173").Results); Assert.Contains("parziale", port.Detail); Assert.Contains("precedenti", port.Detail);
        Assert.DoesNotContain("sorgenti non", Search(Source(), "not-found").Status);
        var unverified = Process() with { Process = Process().Process with { CreatedAt = null, Name = null, ExecutablePath = null } };
        var result = Assert.Single(Search(Source() with { Processes = [unverified] }, "pid:5173").Results);
        Assert.Null(result.Target.Identity); Assert.Contains("identità n/d", result.Detail); Assert.Contains("nessuna selezione automatica", result.Information);
    }
    [Fact]
    public void GroupLimitsOrderingAndCancellationAreExplicit()
    {
        var source = Source() with { Processes = Enumerable.Range(100, 12).Select(i => Process(i)).ToArray() };
        var response = Search(source, "node"); Assert.Equal(8, response.Results.Count); Assert.True(response.Results[0].StartsGroup); Assert.False(response.Results[1].StartsGroup);
        Assert.Contains("limitati", response.Status); Assert.Equal(100, response.Results[0].Target.ProcessId);
        var initial = Search(source, ""); Assert.Equal(12, initial.Results.Count);
        Assert.Equal(SearchSection.Workspaces, initial.Results[0].Target.Section); Assert.Equal(8, initial.Results.Count(r => r.Target.Kind == SearchTargetKind.LocalPort));
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => new GlobalSearchService().Search(source, "node", cancel.Token));
    }
}
