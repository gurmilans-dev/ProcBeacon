using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ProcBeacon.App;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Models;

internal static class LoadProbe
{
    private const int ProcessCount = 512;
    private const int EndpointCount = 2048;
    private const int Cycles = 12;

    internal static void Run(string destination)
    {
        long started = Stopwatch.GetTimestamp();
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new() { Source = new Uri("/ProcBeacon.App;component/Themes/Dark.xaml", UriKind.Relative) });
        var dispatcher = Dispatcher.CurrentDispatcher;
        var monitor = new FixtureMonitor();
        var vm = new MainViewModel(monitor, new WpfUiDispatcher(dispatcher));
        var window = new MainWindow(vm);
        var root = (Grid)window.Content;
        root.SetResourceReference(Panel.BackgroundProperty, "CanvasBrush");
        var size = new Size(964, 601);
        var ports = (DataGrid)((FrameworkElement)window.FindName("PortContent")).FindName("PortsGrid");
        var processes = (DataGrid)((FrameworkElement)window.FindName("ProcessView")).FindName("ProcessesGrid");
        var timings = new Dictionary<string, List<double>>
        {
            ["Workspaces"] = [], ["Ports"] = [], ["Processes"] = [], ["System"] = []
        };
        var time = DateTimeOffset.UtcNow;
        var sampler = new SystemPerformanceSampler();
        double firstRender = 0;
        int maxPortRows = 0, maxProcessRows = 0;
        using var process = Process.GetCurrentProcess();
        long allocationStart = 0;
        TimeSpan cpuStart = default;
        long privateStart = 0;
        try
        {
            vm.Start();
            for (int cycle = 0; cycle <= Cycles; cycle++)
            {
                var snapshot = Snapshot(cycle);
                Frame("Workspaces", () => { vm.ShowWorkspacesCommand.Execute(null); monitor.Emit(snapshot); });
                if (cycle == 0) firstRender = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                Frame("Ports", () =>
                {
                    vm.ShowPortsCommand.Execute(null);
                    vm.SearchText = cycle % 2 == 0 ? "" : "port:5173";
                });
                if (ports.Items.Count != (cycle % 2 == 0 ? EndpointCount : 1)) throw new InvalidOperationException("Incorrect fixture port filter.");
                maxPortRows = Math.Max(maxPortRows, VisibleRows(ports));
                Frame("Processes", () =>
                {
                    vm.ShowProcessesCommand.Execute(null);
                    vm.Processes.SearchText = cycle % 2 == 0 ? "" : "node";
                    vm.Processes.Processes.SortDescriptions.Clear();
                    vm.Processes.Processes.SortDescriptions.Add(new(nameof(ProcessRowViewModel.WorkingSetBytes), ListSortDirection.Descending));
                });
                if (processes.Items.Count != ProcessCount) throw new InvalidOperationException("Fixture process rows lost.");
                maxProcessRows = Math.Max(maxProcessRows, VisibleRows(processes));
                Frame("System", () => { vm.ShowPerformanceCommand.Execute(null); vm.Performance.SelectedResource = cycle % 4; });
                if (cycle == 0)
                {
                    process.Refresh();
                    privateStart = process.PrivateMemorySize64;
                    allocationStart = GC.GetTotalAllocatedBytes();
                    cpuStart = process.TotalProcessorTime;
                }

                void Frame(string area, Action apply)
                {
                    long before = Stopwatch.GetTimestamp();
                    apply();
                    for (int pass = 0; pass < 2; pass++)
                    {
                        root.Measure(size);
                        root.Arrange(new Rect(size));
                        root.UpdateLayout();
                        dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    }
                    var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    if (cycle > 0) timings[area].Add(Stopwatch.GetElapsedTime(before).TotalMilliseconds);
                }
            }

            if (maxPortRows is < 1 or >= EndpointCount / 4 || maxProcessRows is < 1 or >= ProcessCount / 4 ||
                new WindowInteropHelper(window).Handle != IntPtr.Zero || monitor.Starts != 1 || monitor.Refreshes != 0)
                throw new InvalidOperationException($"Virtualization, monitor or HWND regression ({maxPortRows} port rows, {maxProcessRows} process rows).");
            process.Refresh();
            JsonSerializer.Serialize(output, new
            {
                AppSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(MainWindow).Assembly.Location))),
                ProcessCount, EndpointCount, Cycles, FirstSoftwareRenderMs = firstRender,
                ProcessCpuSeconds = (process.TotalProcessorTime - cpuStart).TotalSeconds,
                AllocatedBytes = GC.GetTotalAllocatedBytes() - allocationStart,
                PrivateStartBytes = privateStart, PrivateEndBytes = process.PrivateMemorySize64,
                MaxRealizedPortRows = maxPortRows, MaxRealizedProcessRows = maxProcessRows,
                monitor.Starts, monitor.Refreshes,
                Frames = timings.Select(pair => new { Area = pair.Key, MeanMs = pair.Value.Average(),
                    P95Ms = pair.Value.Order().ElementAt((int)Math.Ceiling(pair.Value.Count * .95) - 1) }),
                Scope = "Invented data, navigation, layout and software rendering without a shown window. No desktop input or OS collectors."
            }, new JsonSerializerOptions { WriteIndented = true });
        }
        finally
        {
            vm.StopAsync().GetAwaiter().GetResult();
            app.Shutdown();
        }

        PortSnapshot Snapshot(int cycle)
        {
            var at = time.AddSeconds(cycle);
            var readings = Enumerable.Range(0, ProcessCount).Select(index => new ProcessReading(
                new(10000 + index, "node", @"C:\Fixture\node.exe", (long)(512 + index + cycle) << 20, time),
                new((index + cycle) % 20, "Fixture CPU"))).ToArray();
            var endpoints = Enumerable.Range(0, EndpointCount).Select(index =>
            {
                var owner = readings[index % ProcessCount].Process;
                return new PortEntry(new(TransportProtocol.Tcp, IPAddress.Loopback, 5000 + index,
                    IPAddress.Any, 0, TcpState.Listen, owner.ProcessId), owner);
            });
            var sample = new SystemPerformanceSample(at, (cycle + 1L) * Stopwatch.Frequency,
                MetricReading.Known(20 + cycle, "Fixture CPU"), new(32UL << 30, 12UL << 30, MetricStatus.Available, "Fixture RAM"),
                [], [], new("CPU fixture", 16, "Windows fixture", "X64"), []);
            return new(endpoints, [], at, at, new(readings, [], at, at), performance: sampler.Sample(sample, default));
        }
    }

    private static int VisibleRows(DependencyObject root)
    {
        if (root is DataGridRow) return 1;
        int rows = 0;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            rows += VisibleRows(VisualTreeHelper.GetChild(root, index));
        return rows;
    }

    private sealed class FixtureMonitor : IPortMonitor
    {
        public event EventHandler<MonitorUpdate>? Updated;
        public long Generation => 1;
        private long _sequence;
        public int Starts { get; private set; }
        public int Refreshes { get; private set; }
        public void Start() => Starts++;
        public void Refresh() => Refreshes++;
        public void Pause() { }
        public Task StopAsync() => Task.CompletedTask;
        public void Emit(PortSnapshot snapshot) => Updated?.Invoke(this, new(1, ++_sequence, MonitorState.Complete, snapshot));
    }
}
