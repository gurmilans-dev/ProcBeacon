using System.Net;
using System.Net.NetworkInformation;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Diagnostics;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.App.Tests;
public sealed class PortDiagnosticsViewModelTests
{
    private sealed class Actions : IProcessActions
    {
        internal string? Copied;
        public void Copy(string text) => Copied = text;
        public Task OpenFolderAsync(string path, CancellationToken token) => Task.CompletedTask;
    }
    private sealed class Probe : ILocalEndpointProbe
    {
        internal TaskCompletionSource<LocalProbeResult> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal LocalProbeRequest? Request;
        internal CancellationToken Token;
        internal int Calls;
        public Task<LocalProbeResult> RunAsync(LocalProbeRequest request, CancellationToken token) { Calls++; Request = request; Token = token; return Completion.Task; }
        internal void Complete() => Completion.SetResult(new(Request!, DateTimeOffset.UtcNow, TimeSpan.FromMilliseconds(1), LocalProbeOutcome.Connected));
    }
    [Fact] public void LookupPreservesMultipleProtocolsFamiliesWildcardAndUnknownWithoutInferringAProject()
    {
        var actions = new Actions(); var probe = new Probe(); var monitor = new TestMonitor();
        var vm = new PortDiagnosticsViewModel(monitor, actions, probe, (_, _) => { }, _ => { }, _ => { }) { Query = "5173" };
        var one = Samples.Entry(5173, state: (TcpState)1337);
        var two = Samples.Entry(5173, pid: 99, ipv6: true);
        var udp = Samples.Entry(5173, protocol: TransportProtocol.Udp);
        var wildcard = one with { Endpoint = one.Endpoint with { LocalAddress = IPAddress.Any } };
        vm.Apply(new(1, 1, MonitorState.Partial, new([one, two, udp, wildcard], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, endpointsComplete: false)));
        Assert.Equal(4, vm.Endpoints.Count); Assert.All(vm.Endpoints, e => Assert.Equal("Sconosciuto", e.Workspace));
        Assert.Equal("Unknown (1337)", vm.Endpoints[0].Port.StateText);
        vm.Protocol = ProtocolFilter.Udp; Assert.Single(vm.Endpoints);
        vm.Protocol = ProtocolFilter.All; vm.AddressFilter = "::1"; Assert.Equal(99, Assert.Single(vm.Endpoints).Port.ProcessId);
        vm.AddressFilter = "0.0.0.0"; vm.Selected = Assert.Single(vm.Endpoints);
        vm.UseSelectedProbeCommand.Execute(null); Assert.Equal("127.0.0.1", vm.ProbeAddress); Assert.Equal(0, probe.Calls);
        vm.CopyCommand.Execute(null); Assert.Contains("1337", actions.Copied);
        vm.AddressFilter = "localhost"; Assert.Empty(vm.Endpoints); Assert.Contains("non valido", vm.Summary);
        vm.AddressFilter = ""; vm.Query = "8000"; Assert.Empty(vm.Endpoints); Assert.Contains("non garantisce", vm.Summary);
        Assert.Equal(0, monitor.Refreshes); vm.RefreshCommand.Execute(null); Assert.Equal(1, monitor.Refreshes);
    }
    [Fact] public void EnrichmentRequiresMatchingSnapshotAndExactIdentityAndNavigationPreservesIt()
    {
        var actions = new Actions(); ProcessIdentity? requested = null, workspace = null; int? opened = null;
        var vm = new PortDiagnosticsViewModel(new TestMonitor(), actions, new Probe(), (_, id) => requested = id, port => opened = port, id => workspace = id) { Query = "3001" };
        var process = WorkspaceCoordinatorTests.Process(); var snapshot = WorkspaceCoordinatorTests.Snapshot(process);
        vm.Apply(new(1, 1, MonitorState.Partial, snapshot));
        var association = new WorkspaceAssociation(WorkspaceAssociationKind.Inferred, WorkspaceCoordinatorTests.Atlas.Id, WorkspaceCoordinatorTests.Atlas.Services[0].Id, "RegisteredServiceEntry", [], [new("RegisteredRootContainsEntry", "apps/api/server.cjs")]);
        var observed = new WorkspaceObservedProcess(snapshot.Processes!.Entries[0], new(snapshot.Entries, true, false, "parziale"), association);
        var projection = new WorkspaceProjection(1, 1, 1, WorkspaceCoordinatorTests.Config(), [], [observed], snapshot.Processes.CapturedAt, true, false, false, false);
        vm.ApplyProjection(projection); vm.Selected = Assert.Single(vm.Endpoints);
        Assert.Equal("Atlas", vm.Selected.Workspace); Assert.Equal("API", vm.Selected.Service);
        vm.OpenProcessCommand.Execute(null); vm.OpenWorkspaceCommand.Execute(null); vm.OpenPortsCommand.Execute(null);
        Assert.Equal(process.Identity, requested); Assert.Equal(process.Identity, workspace); Assert.Equal(3001, opened);
        Assert.Contains(vm.Timeline, e => e.Kind == DiagnosticEventKind.WorkspaceChanged);
        vm.Apply(new(2, 2, MonitorState.Complete, WorkspaceCoordinatorTests.Snapshot(process with { CreatedAt = process.CreatedAt!.Value.AddTicks(1) })));
        vm.ApplyProjection(projection with { Revision = 99 });
        Assert.Null(vm.Selected); Assert.All(vm.Endpoints, row => Assert.Equal("Sconosciuto", row.Workspace));
    }
    [Fact] public void FailedNetworkRetainsRowsWithStaleLabelButDoesNotKeepCurrentWorkspaceClaims()
    {
        var vm = new PortDiagnosticsViewModel(new TestMonitor(), new Actions(), new Probe(), (_, _) => { }, _ => { }, _ => { }) { Query = "8080" };
        vm.Apply(new(1, 1, MonitorState.Complete, Samples.Snapshot()));
        vm.Apply(new(2, 2, MonitorState.Partial, new([], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, networkError: "private details")));
        Assert.Single(vm.Endpoints); Assert.Contains("precedenti", vm.Summary); Assert.DoesNotContain("private details", vm.Summary);
    }
    [Fact] public async Task ExplicitProbeDoesNotRunFromSelectionAndLateResultsCannotReplaceChangedInputs()
    {
        var probe = new Probe(); var vm = new PortDiagnosticsViewModel(new TestMonitor(), new Actions(), probe, (_, _) => { }, _ => { }, _ => { });
        vm.Query = "8080"; vm.Apply(new(1, 1, MonitorState.Complete, Samples.Snapshot())); vm.Selected = Assert.Single(vm.Endpoints);
        vm.UseSelectedProbeCommand.Execute(null); Assert.Equal(0, probe.Calls);
        var running = vm.ProbeCommand.ExecuteAsync(null); Assert.False(vm.CanEditProbe); Assert.False(vm.ProbeCommand.CanExecute(null));
        vm.ProbePort = "5173"; Assert.True(probe.Token.IsCancellationRequested);
        probe.Complete(); await running;
        Assert.Contains("modificata", vm.ProbeResult); Assert.DoesNotContain("riuscita", vm.ProbeResult);
        await vm.StopAsync(); Assert.False(vm.ProbeCommand.CanExecute(null));
    }
    [Fact] public async Task PauseCancelsAndStopAwaitsTheOneOutstandingAttempt()
    {
        var probe = new Probe(); var vm = new PortDiagnosticsViewModel(new TestMonitor(), new Actions(), probe, (_, _) => { }, _ => { }, _ => { });
        var running = vm.ProbeCommand.ExecuteAsync(null); vm.Apply(new(2, 1, MonitorState.Paused));
        Assert.True(probe.Token.IsCancellationRequested); Assert.Contains("pausa", vm.ProbeResult);
        var stop = vm.StopAsync(); Assert.False(stop.IsCompleted); probe.Complete(); await Task.WhenAll(stop, running);
        Assert.DoesNotContain("riuscita", vm.ProbeResult); Assert.Equal(1, probe.Calls);
    }
    [Fact] public void RefreshPreservesTheChosenPanelAndExactSelectionButRejectsRegressingTimestamps()
    {
        var vm = new PortDiagnosticsViewModel(new TestMonitor(), new Actions(), new Probe(), (_, _) => { }, _ => { }, _ => { }) { Query = "8080", Compact = true };
        var initial = Samples.Snapshot(); vm.Apply(new(1, 1, MonitorState.Complete, initial)); vm.Selected = Assert.Single(vm.Endpoints);
        vm.TimelineExpanded = true; Assert.False(vm.DetailsExpanded);
        vm.Apply(new(2, 2, MonitorState.Complete, Samples.Snapshot()));
        Assert.NotNull(vm.Selected); Assert.True(vm.TimelineExpanded); Assert.False(vm.DetailsExpanded);
        vm.Apply(new(3, 3, MonitorState.Complete, new([], [], initial.CapturedAt.AddMinutes(-1), initial.CompletedAt.AddMinutes(-1))));
        Assert.Single(vm.Endpoints); Assert.Contains("precedenti", vm.Summary);
    }
}
