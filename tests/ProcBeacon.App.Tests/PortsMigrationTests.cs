using System.Net;
using System.Net.NetworkInformation;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Diagnostics;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.Tests;
public sealed class PortsMigrationTests
{
    private sealed class Actions : IProcessActions
    {
        internal string? Text;
        public void Copy(string text) => Text = text;
        public Task OpenFolderAsync(string path, CancellationToken token) => throw new InvalidOperationException();
    }
    private sealed class Probe : ILocalEndpointProbe
    {
        internal int Calls;
        internal CancellationToken Token;
        internal TaskCompletionSource<LocalProbeResult> Completion = new();
        internal LocalProbeRequest? Request;
        public Task<LocalProbeResult> RunAsync(LocalProbeRequest request, CancellationToken token)
        { Calls++; Token = token; Request = request; return Completion.Task; }
        internal void Complete() => Completion.SetResult(new(Request!, DateTimeOffset.UtcNow, TimeSpan.FromMilliseconds(1), LocalProbeOutcome.Connected));
    }
    [Fact] public Task TableAndLocalLookupKeepDifferentScopesAndShareOneDiagnosticInstance() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var probe = new Probe(); var vm = new MainViewModel(monitor, new TestDispatcher(), portProbe: probe);
        var remote = Samples.Entry(9100) with { Endpoint = Samples.Entry(9100).Endpoint with { RemotePort = 5173 } };
        var local = Samples.Entry(5173, pid: 99, ipv6: true, state: TcpState.Unknown);
        monitor.Emit(1, new([remote, local, Samples.Entry(5173, protocol: TransportProtocol.Udp)], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, endpointsComplete: false));
        vm.SearchText = "port:5173"; Assert.Equal(3, vm.Ports.Cast<object>().Count());
        vm.PortDiagnostics.Query = "5173"; vm.LookupLocalPortCommand.Execute(null);
        Assert.Equal("5173", vm.PortDiagnostics.Query);
        Assert.Equal(2, vm.PortDiagnostics.Endpoints.Count);
        vm.SelectedRow = vm.Ports.Cast<PortRowViewModel>().Single(r => r.LocalPort == 9100);
        Assert.Equal("9100", vm.PortDiagnostics.Query); Assert.Equal(remote.Process?.Identity, vm.PortDiagnostics.Selected?.Entry.Process?.Identity);
        Assert.True(vm.IsPortsActive); Assert.Equal("9100", vm.PortDiagnostics.Query); Assert.Equal(9100, Assert.Single(vm.PortDiagnostics.Endpoints).Port.LocalPort);
        vm.ShowPortsCommand.Execute(null);
        vm.SearchText = "pid:42"; vm.PortDiagnostics.Query = "5173";
        vm.PortDiagnostics.Selected = vm.PortDiagnostics.Endpoints.Single(r => r.Port.ProcessId == 99);
        Assert.Null(vm.SelectedRow); Assert.Equal("pid:42", vm.SearchText); Assert.Equal(99, vm.PortDiagnostics.Selected?.Port.ProcessId);
        vm.PortDiagnostics.OpenPortsCommand.Execute(null); Assert.Equal("port:5173", vm.SearchText); Assert.Equal(3, vm.Ports.Cast<object>().Count());
        Assert.Equal(99, vm.PortDiagnostics.Selected?.Port.ProcessId);
        Assert.Equal(0, monitor.Refreshes); Assert.Equal(0, probe.Calls);
        vm.StopAsync().GetAwaiter().GetResult();
    });
    [Fact] public Task RefreshKeepsClosedInspectorButReuseCannotInheritSelectionOrWorkspaceContext() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var vm = new MainViewModel(monitor, new TestDispatcher());
        var entry = Samples.Entry(5173, state: (TcpState)1337); var at = DateTimeOffset.UtcNow;
        monitor.Emit(1, new([entry], [], at, at)); vm.SelectedRow = Assert.Single(vm.Ports.Cast<PortRowViewModel>());
        Assert.True(vm.PortsInspectorOpen); vm.PortsInspectorTab = 1; vm.PortsInspectorOpen = false;
        monitor.Emit(2, new([entry], [], at.AddSeconds(1), at.AddSeconds(1)));
        Assert.NotNull(vm.SelectedRow); Assert.NotNull(vm.PortDiagnostics.Selected); Assert.False(vm.PortsInspectorOpen); Assert.Equal(1, vm.PortsInspectorTab);
        var reused = entry with { Process = entry.Process! with { CreatedAt = entry.Process.CreatedAt!.Value.AddTicks(1) } };
        monitor.Emit(3, new([reused], [], at.AddSeconds(2), at.AddSeconds(2)));
        Assert.Null(vm.SelectedRow); Assert.Null(vm.PortDiagnostics.Selected); Assert.False(vm.PortsInspectorOpen);
        Assert.Equal("Unknown (1337)", Assert.Single(vm.PortDiagnostics.Endpoints).Port.StateText);
        Assert.Contains(vm.PortDiagnostics.Timeline, e => e.Kind == DiagnosticEventKind.ProcessChanged);
        vm.StopAsync().GetAwaiter().GetResult();
    });
    [Fact] public Task ProbeTargetRemainsExplicitAcrossCandidateAndPageChangesAndPauseRejectsLateSuccess() => Sta.Run(() =>
    {
        var monitor = new TestMonitor(); var probe = new Probe(); var vm = new MainViewModel(monitor, new TestDispatcher(), portProbe: probe);
        var at = DateTimeOffset.UtcNow;
        monitor.Emit(1, new([Samples.Entry(5173), Samples.Entry(8080, ipv6: true)], [], at, at));
        vm.SelectedRow = vm.Ports.Cast<PortRowViewModel>().First(r => r.LocalPort == 5173);
        vm.PreparePortProbeCommand.Execute(null); Assert.Equal(2, vm.PortsInspectorTab); Assert.Equal(0, probe.Calls);
        var running = vm.PortDiagnostics.ProbeCommand.ExecuteAsync(null);
        vm.SelectedRow = vm.Ports.Cast<PortRowViewModel>().First(r => r.LocalPort == 8080); vm.ShowProcessesCommand.Execute(null);
        Assert.Equal(5173, probe.Request?.Port); Assert.Equal(IPAddress.Loopback.ToString(), probe.Request?.Address);
        Assert.False(probe.Token.IsCancellationRequested); Assert.Equal(1, probe.Calls);
        vm.ShowPortsCommand.Execute(null); Assert.False(vm.PortDiagnostics.CanEditProbe);
        monitor.Emit(2, state: MonitorState.Paused); Assert.True(probe.Token.IsCancellationRequested);
        probe.Complete(); running.GetAwaiter().GetResult(); Assert.DoesNotContain("riuscita", vm.PortDiagnostics.ProbeResult);
        Assert.Contains("pausa", vm.PortDiagnostics.ProbeResult); Assert.Contains("precedenti", vm.PortDiagnostics.Summary);
        Assert.Contains(vm.PortDiagnostics.Timeline, e => e.Kind == DiagnosticEventKind.CollectionGap);
        vm.StopAsync().GetAwaiter().GetResult();
    });
    [Fact] public void IndividualCopiesUseTheInspectedCandidateAndMissingDataStaysDisabled()
    {
        var actions = new Actions(); var vm = new PortDiagnosticsViewModel(new TestMonitor(), actions, new Probe(), (_, _) => { }, _ => { }, _ => { });
        vm.Query = "5173"; var at = DateTimeOffset.UtcNow;
        vm.Apply(new(1, 1, MonitorState.Complete, new([Samples.Entry(5173, pid: null)], [], at, at)));
        vm.Selected = Assert.Single(vm.Endpoints); Assert.False(vm.CopyPidCommand.CanExecute(null)); Assert.False(vm.CopyPathCommand.CanExecute(null));
        vm.CopyPortCommand.Execute(null); Assert.Equal("5173", actions.Text); vm.CopyAddressCommand.Execute(null); Assert.Equal("127.0.0.1", actions.Text);
        Assert.Contains("PID solo consultivo", vm.Selected.Identity); Assert.False(vm.OpenWorkspaceCommand.CanExecute(null));
        Assert.Contains("Prima osservazione:", vm.Selected.Details); Assert.Contains("Percorso: n/d", vm.Selected.Details);
    }
}
