using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ProcBeacon.App;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Models;

// Explicit fixture-only software rendering probe. Never calls Show or EnsureHandle,
// collects real endpoints, inspects another app, or sends desktop input.
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--b3-refinement", var destination]) { WorkspaceRefinementProbe.Run(destination); return; }
        if (args is ["--b4", var b4Destination]) { TaskSessionProbe.Run(b4Destination); return; }
        if (args is ["--b5", var b5Destination]) { PortsProbe.Run(b5Destination); return; }
        if (args is ["--b6", var b6Destination]) { ProcessProbe.Run(b6Destination); return; }
        if (args is ["--b6-smoke", var b6Smoke]) { ProcessProbe.Run(b6Smoke, true); return; }
        if (args is ["--b7", var b7Destination]) { SystemProbe.Run(b7Destination); return; }
        if (args is ["--b7-smoke", var b7Smoke]) { SystemProbe.Run(b7Smoke, true); return; }
        if (args is ["--b8", var b8Destination]) { SearchProbe.Run(b8Destination); return; }
        if (args is ["--b9", var b9Destination]) { ParityProbe.Run(b9Destination); return; }
        if (args is ["--b10", var b10Destination]) { ParityProbe.Run(b10Destination, finalValidation: true); return; }
        if (args is ["--ux-review", var uxDestination]) { ParityProbe.Run(uxDestination, finalValidation: true, includeForms: true); return; }
        if (args is ["--phase7", var packageDestination]) { ParityProbe.Run(packageDestination, finalValidation: true, packaged: true); return; }
        if (args is ["--phase6-load", var loadDestination]) { LoadProbe.Run(loadDestination); return; }
        string output = Path.GetFullPath(args.Single());
        if (Directory.Exists(output)) throw new IOException("Use a new output directory.");
        Directory.CreateDirectory(output);
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/ProcBeacon.App;component/Themes/Dark.xaml", UriKind.Relative) });
        var monitor = new FixtureMonitor();
        var vm = new MainViewModel(monitor, new WpfUiDispatcher(Dispatcher.CurrentDispatcher));
        var window = new MainWindow(vm);
        var root = (FrameworkElement)window.Content;
        if (root is Panel panel) panel.Background = window.Background;
        var ports = (DataGrid)((ProcBeacon.App.Views.PortsView)window.FindName("PortContent")).FindName("PortsGrid");
        var results = new List<object>();
        try
        {
            monitor.Emit(Snapshot());
            vm.IssuesExpanded = true;
            foreach (var size in new[] { new Size(964,601), new Size(1404,841) })
            foreach (double scale in new[] { 1.0, 1.25, 1.5 })
            {
                Layout(size);
                string file = $"fixture-{size.Width}-{scale:0.00}.png".Replace(',', '.');
                using var stream = File.Create(Path.Combine(output, file));
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(Render(size, scale))); encoder.Save(stream);
                results.Add(new { Size = size.ToString(), RasterScale = scale, PortsHeight = ports.ActualHeight, SearchWidth = ((TextBox)((ProcBeacon.App.Views.PortsView)window.FindName("PortContent")).FindName("SearchBox")).ActualWidth });
                if (ports.ActualHeight < ports.ColumnHeaderHeight + ports.RowHeight) throw new InvalidOperationException("Ports lost its usable row.");
            }
            var fixtureSize = new Size(1404,841);
            Layout(fixtureSize);
            for (int index = 0; index < 5; index++) { monitor.Emit(Snapshot()); Layout(fixtureSize); _ = Render(fixtureSize, 1); }
            using var process = Process.GetCurrentProcess();
            double cpu = process.TotalProcessorTime.TotalSeconds;
            long allocated = GC.GetTotalAllocatedBytes();
            var times = new List<double>();
            var total = Stopwatch.StartNew();
            for (int index = 0; index < 40; index++)
            {
                var timer = Stopwatch.StartNew(); monitor.Emit(Snapshot()); Layout(fixtureSize); _ = Render(fixtureSize, 1); times.Add(timer.Elapsed.TotalMilliseconds);
            }
            total.Stop(); process.Refresh();
            var timing = times.Order().ToArray();
            File.WriteAllText(Path.Combine(output,"summary.json"), JsonSerializer.Serialize(new {
                Kind="Controlled fixture, offscreen software rendering; not desktop CPU or native DPI validation", DesktopInput=false,
                Assembly=typeof(MainWindow).Assembly.GetName().Version?.ToString(), Frames=times.Count,
                ElapsedSeconds=total.Elapsed.TotalSeconds, CpuSeconds=process.TotalProcessorTime.TotalSeconds-cpu,
                AllocatedBytes=GC.GetTotalAllocatedBytes()-allocated, PrivateBytes=process.PrivateMemorySize64,
                MeanFrameMs=times.Average(), P95FrameMs=timing[(int)Math.Ceiling(times.Count*.95)-1], Layouts=results
            }, new JsonSerializerOptions { WriteIndented=true }));
            foreach (string state in new[] { "paused", "error", "empty", "complete" })
            {
                monitor.Emit(Snapshot());
                vm.SearchText = string.Empty;
                if (state == "paused") monitor.State(MonitorState.Paused);
                if (state == "error") monitor.State(MonitorState.Error, "Fixture QA: raccolta non disponibile; ultimo snapshot conservato.");
                if (state == "empty") vm.SearchText = "fixture-no-match";
                if (state == "complete")
                {
                    // Build a separate, known-state fixture before removing its issues.
                    // This does not normalize or change any production collector data.
                    var snapshot = Snapshot();
                    var known = snapshot.Entries.Select(entry => entry.Endpoint.State == TcpState.Unknown
                        ? entry with { Endpoint = entry.Endpoint with { State = TcpState.Established } }
                        : entry);
                    monitor.Emit(new(known, [], snapshot.CapturedAt, snapshot.CompletedAt));
                }
                Layout(fixtureSize);
                // Settle template/layout invalidations after switching fixture states.
                root.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                root.UpdateLayout();
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(Render(fixtureSize,1)));
                using var stream=File.Create(Path.Combine(output,$"fixture-{state}.png")); encoder.Save(stream);
            }
        }
        finally { application.Shutdown(); }

        void Layout(Size size) { root.Measure(size); root.Arrange(new Rect(size)); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle); root.Measure(size); root.Arrange(new Rect(size)); }
        RenderTargetBitmap Render(Size size, double scale) { var bitmap=new RenderTargetBitmap((int)(size.Width*scale),(int)(size.Height*scale),96*scale,96*scale,PixelFormats.Pbgra32); bitmap.Render(root); return bitmap; }
    }
    private static PortSnapshot Snapshot()
    {
        var entries=Enumerable.Range(0,160).Select(index => new PortEntry(new NetworkEndpoint(index%3==0?TransportProtocol.Udp:TransportProtocol.Tcp,
            index%4==0?IPAddress.IPv6Loopback:IPAddress.Loopback, 3000+index, index%3==0?null:IPAddress.Loopback, index%3==0?null:443,
            index%3==0?null:index%7==0?TcpState.Unknown:TcpState.Established, index%9==0?null:1200+index%5),
            index%9==0?null:new ProcessSnapshot(1200+index%5,new[]{"gateway.exe","dotnet.exe","code.exe","worker.exe","postgres.exe"}[index%5],"C:\\Fixture QA\\service.exe",1234,DateTimeOffset.UnixEpoch)));
        return new(entries, new[] {new CollectionIssue("Tcp/IPv6.State",CollectionIssueKind.InformationUnavailable,"Fixture QA: stato TCP nativo 0 non documentato; consultare la segnalazione senza dedurre LISTEN.",null,0)},DateTimeOffset.UtcNow,DateTimeOffset.UtcNow);
    }
    private sealed class FixtureMonitor : IPortMonitor
    {
        public event EventHandler<MonitorUpdate>? Updated;
        public long Generation => 1;
        private long _sequence;
        public void Emit(PortSnapshot snapshot) => Updated?.Invoke(this,new(1,++_sequence,snapshot.IsComplete ? MonitorState.Complete : MonitorState.Partial,snapshot));
        public void State(MonitorState state, string? error = null) => Updated?.Invoke(this,new(1,++_sequence,state,null,error));
        public void Start() { } public void Refresh() { } public void Pause() { } public Task StopAsync() => Task.CompletedTask;
    }
}
