using System.IO;
using System.Net.NetworkInformation;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Diagnostics;

namespace ProcBeacon.App.Tests;

public sealed class DeveloperToolsTests
{
    [Theory]
    [InlineData("node", "Node.js")]
    [InlineData("python", "Python")]
    [InlineData("python3.11", "Python")]
    [InlineData("pythonw", "Python")]
    [InlineData("javaw", "Java")]
    [InlineData("dotnet", ".NET host")]
    [InlineData("postgres", "PostgreSQL")]
    [InlineData("mysqld", "MySQL")]
    [InlineData("redis-server", "Redis")]
    public void RuntimeRulesUseExactExecutableNamesAndExposeEvidence(string name, string runtime)
    {
        var process = ProcessCpuSamplerTests.Sample() with { Name = name.ToUpperInvariant(), ExecutablePath = $@"C:\Fixture QA\{name}.exe" };
        var identified = DeveloperRuntimeClassifier.Identify(process);
        Assert.Equal(runtime, identified!.Runtime);
        Assert.Equal("Eseguibile riconosciuto", identified.Confidence);
        Assert.Contains("non verificati", identified.Detail);
        Assert.Equal("Indizio", DeveloperRuntimeClassifier.Identify(process with { ExecutablePath = null })!.Confidence);
    }
    [Theory]
    [InlineData("node-helper")]
    [InlineData("pythonicious")]
    [InlineData("java-service")]
    [InlineData("worker")]
    public void PortOrLooseNameSimilarityDoesNotIdentifyARuntime(string name) =>
        Assert.Null(DeveloperRuntimeClassifier.Identify(ProcessCpuSamplerTests.Sample() with { Name = name, ExecutablePath = $@"C:\Fixture QA\{name}.exe" }));

    [Fact]
    public void ConflictingOrUntrustedPathsAreOnlyHints()
    {
        var process = ProcessCpuSamplerTests.Sample() with { Name = "node", ExecutablePath = @"C:\Fixture QA\python.exe" };
        Assert.Equal("Indizio", DeveloperRuntimeClassifier.Identify(process)!.Confidence);
        Assert.Equal("Indizio", DeveloperRuntimeClassifier.Identify(process with { ExecutablePath = "https://example.org/node.exe" })!.Confidence);
        Assert.Null(DeveloperRuntimeClassifier.Identify(process with { Name = null, ExecutablePath = null }));
    }

    [Theory]
    [InlineData("3000", 3000)]
    [InlineData("5173", 5173)]
    [InlineData("5432", 5432)]
    [InlineData("8000", 8000)]
    [InlineData("8080", 8080)]
    [InlineData("65535", 65535)]
    [InlineData(" 8080 ", 8080)]
    [InlineData("0", null)]
    [InlineData("65536", null)]
    [InlineData("-1", null)]
    [InlineData("port:3000", null)]
    [InlineData("3e3", null)]
    public void LookupMatchesExactLocalPortWithoutRefreshing(string query, int? expected)
    {
        var monitor = new TestMonitor(); var vm = Create(monitor);
        var entries = new[] { Samples.Entry(3000), Samples.Entry(5173), Samples.Entry(5432), Samples.Entry(8000), Samples.Entry(8080), Samples.Entry(65535) };
        vm.Apply(new(1, 1, MonitorState.Complete, new(entries, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)));
        vm.Query = query;
        Assert.Equal(expected, vm.PortNumber);
        Assert.Equal(expected is null ? 0 : 1, vm.Endpoints.Count);
        Assert.Equal(0, monitor.Refreshes);
        vm.RefreshCommand.Execute(null); Assert.Equal(1, monitor.Refreshes);
    }

    [Fact]
    public void AmbiguousOwnersUnknownStatesAndPartialSnapshotsRemainExplicit()
    {
        var vm = Create(new()); vm.Query = "8080";
        CollectionIssue issue = new("Tcp.State", CollectionIssueKind.InformationUnavailable, "native state 0");
        var snapshot = new PortSnapshot([Samples.Entry(state: TcpState.Unknown), Samples.Entry(pid: 99, protocol: TransportProtocol.Udp)],
            [issue], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, endpointsComplete: false);
        vm.Apply(new(1, 1, MonitorState.Partial, snapshot));
        Assert.Equal(2, vm.Endpoints.Count); Assert.Equal("Unknown", vm.Endpoints[0].Port.StateText);
        Assert.Contains("parziale", vm.Summary);
        vm.Query = "5432"; Assert.Empty(vm.Endpoints); Assert.Contains("non garantisce", vm.Summary);
        vm.Apply(new(1, 2, MonitorState.Error, Error: "fixture read failed"));
        Assert.Contains("precedenti", vm.Summary);
    }

    [Fact]
    public Task NetworkFailureKeepsOldRowsWithNewIssuesAndFreshRuntimeWithoutAccumulatingErrors() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var main = new MainViewModel(monitor, new TestDispatcher()); var vm = main.PortDiagnostics; vm.Query = "8080";
        var old = Samples.Snapshot(8080);
        monitor.Emit(1, old);
        var process = ProcessCpuSamplerTests.Sample() with { Name = "python", ExecutablePath = @"C:\Fixture QA\python.exe" };
        var inventory = ProcessManagerTests.Snapshot([process]).Processes;
        for (int index = 0; index < 100; index++)
        {
            var issue = new CollectionIssue("Network.Collect", CollectionIssueKind.NativeError, "fixture failure " + index);
            monitor.Emit(index + 2, new([], [issue], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, inventory, false, issue.Message), MonitorState.Partial);
        }
        Assert.Single(vm.Endpoints); Assert.Contains("precedenti", vm.Summary);
        Assert.Equal("Python", Assert.Single(main.Processes.ObservedProcesses).Runtime);
        Assert.Equal("fixture failure 99", Assert.Single(main.Issues).Message);
        var failedInventory = new ProcessInventory([], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "process enumeration failed");
        monitor.Emit(200, new([], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, failedInventory), MonitorState.Partial);
        Assert.True(main.Processes.HasError); Assert.Contains("process enumeration failed", main.Processes.StatusDescription); Assert.Contains("precedenti", main.Processes.QualitySummary);
        main.StopAsync().GetAwaiter().GetResult();
    });
    [Fact]
    public Task QuickActionsUseSelectedValuesAndReportErrorsWithoutTouchingClipboardOrExplorer() => Sta.Run(() =>
    {
        var actions = new Actions(); var monitor = new TestMonitor();
        var main = new MainViewModel(monitor, new TestDispatcher(), actions); var vm = main.PortDiagnostics;
        var entry = Samples.Entry(5173) with { Process = Samples.Entry().Process! with { ExecutablePath = @"C:\Fixture QA\node.exe" } };
        vm.Query = "5173";
        monitor.Emit(1, new([entry], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, ProcessManagerTests.Snapshot([entry.Process!]).Processes));
        vm.Selected = Assert.Single(vm.Endpoints);
        vm.CopyPidCommand.Execute(null); Assert.Equal("42", actions.Copied);
        vm.CopyPortCommand.Execute(null); Assert.Equal("5173", actions.Copied);
        vm.CopyAddressCommand.Execute(null); Assert.Equal(entry.Endpoint.LocalAddress.ToString(), actions.Copied);
        vm.CopyPathCommand.Execute(null); Assert.Equal(entry.Process!.ExecutablePath, actions.Copied);
        vm.OpenPortsCommand.Execute(null); Assert.Equal("port:5173", main.SearchText);
        vm.OpenProcessCommand.Execute(null); Assert.True(main.IsProcessesActive); Assert.Equal(42, main.Processes.SelectedRow?.ProcessId);
        main.Processes.ShowPortsCommand.Execute(null); Assert.True(main.IsPortsActive); Assert.Equal(entry.Process?.Identity, Assert.Single(main.Ports.Cast<PortRowViewModel>()).ObservedProcess?.Identity);
        main.Processes.OpenFolderCommand.ExecuteAsync(null).GetAwaiter().GetResult(); Assert.Contains("non riuscita", main.Processes.ActionStatus);
        actions.FailCopy = true; vm.CopyPidCommand.Execute(null); Assert.Contains("non disponibili", vm.Status);
        vm.Selected = null; Assert.False(vm.CopyPathCommand.CanExecute(null));
        main.StopAsync().GetAwaiter().GetResult(); Assert.Equal(0, monitor.Refreshes);
    });

    private static PortDiagnosticsViewModel Create(TestMonitor monitor) => new(monitor, new Actions(), new NoProbe(), (_, _) => { }, _ => { }, _ => { });
    private sealed class NoProbe : ILocalEndpointProbe
    { public Task<LocalProbeResult> RunAsync(LocalProbeRequest request, CancellationToken token) => throw new InvalidOperationException("No probe during lookup tests."); }
    private sealed class Actions : IProcessActions
    {
        internal string? Copied; internal bool FailCopy;
        public void Copy(string text) { if (FailCopy) throw new IOException("fixture clipboard unavailable"); Copied = text; }
        public Task OpenFolderAsync(string executablePath, CancellationToken cancellationToken) => Task.FromException(new IOException("fixture folder unavailable"));
    }
}
