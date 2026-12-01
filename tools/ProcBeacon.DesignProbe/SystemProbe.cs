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
using ProcBeacon.App.Views;
using ProcBeacon.Core.Actions;
using ProcBeacon.Core.Models;

// Rendering only, with invented samples and inert actions. Never runs the
// historical timing mode, App.OnStartup, collectors, input or a desktop client.
internal static class SystemProbe
{
    internal static void Run(string directory, bool smoke = false)
    {
        string output = Path.GetFullPath(directory); if (Directory.Exists(output)) throw new IOException("Use a fresh output directory.");
        Directory.CreateDirectory(Path.Combine(output, "previews"));
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new() { Source = new Uri("/ProcBeacon.App;component/Themes/Dark.xaml", UriKind.Relative) });
        var appearance = new AppearanceService(app.Resources, () => new(false, true)); var errors = new BindingErrors();
        PresentationTraceSources.DataBindingSource.Listeners.Add(errors); var captures = new List<object>(); var boards = new List<string>();
        try
        {
            foreach (var theme in smoke ? new[] { AppearanceMode.Dark } : new[] { AppearanceMode.Dark, AppearanceMode.Light })
            foreach (var size in new[] { new Size(1404, 841), new Size(964, 601) })
            foreach (string scene in smoke ? new[] { "overview", "cpu", "memory", "disk", "network" }
                : new[] { "overview", "overview-empty", "overview-paused", "cpu", "memory", "disk", "network", "first-cpu", "first-network",
                    "first-error", "partial-network", "total-disk", "missing-disk", "paused", "error", "missing-memory", "technical", "unknown-cpu" }) Capture(theme, size, scene);
            Require(errors.Errors.Count == 0, string.Join(Environment.NewLine, errors.Errors));
            File.WriteAllText(Path.Combine(output, "results.json"), JsonSerializer.Serialize(new {
                AppSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(MainWindow).Assembly.Location))),
                Passed = true, DesktopInput = false, Profiling = false, BindingErrors = errors.Errors, Captures = captures,
                Scope = "Native WPF at 96 dpi; invented samples, hardware, identities and history with gaps. No live collectors, HWND, input or native actions. Not Windows DPI or desktop validation."
            }, new JsonSerializerOptions { WriteIndented = true }));
            File.WriteAllText(Path.Combine(output, "index.html"), "<!doctype html><html lang='it'><meta charset='utf-8'><title>ProcBeacon — System</title><style>body{font:15px Segoe UI,sans-serif;background:#191b1d;color:#edf0f2;max-width:1440px;margin:32px auto}img{max-width:100%;border:1px solid #78828b}figure{margin:32px 0}a{color:#9bc2ec}</style><h1>ProcBeacon — System</h1><p>Render WPF autentici con dati inventati e gap dichiarati, 96 dpi. Nessun input desktop, HWND, collector reale, azione nativa, ritocco o profiling.</p><p><a href='results.json'>Provenienza e verifiche</a></p>" + string.Join("\n", boards) + "</html>");
            Console.WriteLine($"Passed {captures.Count} B7 native WPF scenes; zero binding errors, HWND or native actions.");
        }
        finally { PresentationTraceSources.DataBindingSource.Listeners.Remove(errors); app.Shutdown(); }

        void Capture(AppearanceMode theme, Size size, string scene)
        {
            appearance.Select(theme); var monitor = new FixtureMonitor(); var inert = new Inert();
            var vm = new MainViewModel(monitor, new WpfUiDispatcher(Dispatcher.CurrentDispatcher), inert, inert, inert);
            var window = new MainWindow(vm); var root = (Grid)window.Content; root.SetResourceReference(Panel.BackgroundProperty, "CanvasBrush");
            var view = (PerformanceView)window.FindName("PerformanceView"); var chart = (TimeSeriesChart)view.FindName("ResourceChart");
            var sampler = new SystemPerformanceSampler(); var start = DateTimeOffset.UtcNow.AddSeconds(-120);
            try
            {
                vm.ShowPerformanceCommand.Execute(null);
                bool overview = scene.StartsWith("overview", StringComparison.Ordinal);
                int count = scene is "first-error" or "overview-empty" ? 0 : scene.StartsWith("first-", StringComparison.Ordinal) ? 1 : 120;
                for (int second = 1; second <= count; second++)
                {
                    if (second is >= 46 and <= 51) continue; // Real fixture gap, not zero samples.
                    monitor.Emit(second, Snapshot(second, start, sampler, scene == "first-cpu" ? scene : ""));
                }
                if (scene is "partial-network" or "missing-memory" or "missing-disk" or "unknown-cpu")
                {
                    if (scene == "partial-network") vm.Performance.Interfaces.Single(r => r.Id == "fixture-virtual").IsSelected = true;
                    monitor.Emit(121, Snapshot(121, start, sampler, scene));
                }
                if (scene is "paused" or "overview-paused") monitor.Emit(121, null, MonitorState.Paused);
                if (scene == "error") monitor.Emit(121, null, MonitorState.Error);
                if (scene == "first-error") monitor.Emit(1, null, MonitorState.Error);
                if (scene == "total-disk") vm.Performance.SelectedDisk = "_Total";
                vm.Performance.SelectedResource = overview ? PerformanceViewModel.OverviewResource
                    : scene.Contains("network", StringComparison.Ordinal) || scene == "technical" ? 3
                    : scene.Contains("disk", StringComparison.Ordinal) ? 2 : scene is "memory" or "missing-memory" or "error" ? 1 : 0;
                Layout();
                if (scene == "technical")
                {
                    ((DataGrid)view.FindName("InterfacesGrid")).SelectedIndex = 0;
                    ((Expander)view.FindName("ResourceTechnical")).IsExpanded = true; ((Expander)view.FindName("SystemIssues")).IsExpanded = true;
                    Layout(); ((ScrollViewer)view.FindName("PerformanceScroll")).ScrollToEnd(); Layout();
                }
                Require(new WindowInteropHelper(window).Handle == IntPtr.Zero, "Unexpected HWND.");
                var activeCharts = overview
                    ? Descendants((ItemsControl)view.FindName("OverviewGrid")).OfType<TimeSeriesChart>().ToArray()
                    : [chart];
                Require(activeCharts.Length == (overview ? 4 : 1) &&
                    activeCharts.All(c => ReferenceEquals(c.History, vm.Performance.History)), "Lost shared history.");
                foreach (var activeChart in activeCharts)
                    Require(activeChart.ActualWidth >= (overview ? 350 : 500) && activeChart.ActualHeight >= (overview ? 64 : 180),
                        $"Tiny chart {size}/{scene}: {activeChart.RenderSize}");
                var page = (ScrollViewer)view.FindName("PerformanceScroll"); Require(page.ScrollableWidth < 1 && page.ActualHeight >= 200, $"Resource viewport clipped {scene}/{size}.");
                var grid = (DataGrid)view.FindName(vm.Performance.IsNetwork ? "InterfacesGrid" : "ResourceProcesses");
                Require(grid.EnableRowVirtualization && grid.EnableColumnVirtualization, "Lost table virtualization.");
                if (vm.Performance.IsNetwork) Require(Descendants(grid).OfType<ScrollViewer>().First().ScrollableWidth < 1, "Avoidable NIC overflow.");
                if (scene == "first-cpu") Require(vm.Performance.CpuText.Contains("Primo campione", StringComparison.Ordinal) && vm.Performance.History[0].Cpu is null, "Fake first CPU.");
                if (scene == "first-network" || scene == "partial-network") Require(vm.Performance.History[^1].Receive is null && vm.Performance.Receive.Contains("n/d", StringComparison.Ordinal), "Fake RX.");
                if (scene == "total-disk") Require(vm.Performance.DiskBusy.Contains("Non supportato", StringComparison.Ordinal), "Invented aggregate activity.");
                if (scene == "missing-disk") Require(vm.Performance.SelectedDisk == "0 Fixture SSD" && vm.Performance.DiskRead.Contains("n/d", StringComparison.Ordinal), "Disk selection reassigned.");
                if (scene == "missing-memory") Require(vm.Performance.MemoryText.Contains("n/d", StringComparison.Ordinal), "Fake memory.");
                if (scene == "unknown-cpu") Require(vm.Performance.CpuText.Contains("Sconosciuto", StringComparison.Ordinal), "Unknown hidden.");
                if (scene == "first-error") Require(vm.Performance.History.Count == 0 && vm.Performance.Status.Contains("nessun campione", StringComparison.Ordinal), "Invented previous data.");
                if (scene == "overview-empty") Require(vm.Performance.OverviewMetrics.All(m => m.PrimaryValue == "n/d"), "Invented overview values.");
                if (scene is "paused" or "overview-paused" or "error") Require(vm.Performance.Status.Contains("dati precedenti", StringComparison.Ordinal), "Stale samples unlabelled.");
                Require(inert.Requests == 0 && monitor.Refreshes == 0, "Unexpected action or poll from resource choice.");
                string name = $"{theme.ToString().ToLowerInvariant()}-{(int)size.Width}-{scene}";
                foreach (var element in Descendants(root).OfType<UIElement>().Prepend(root)) element.InvalidateVisual(); root.UpdateLayout(); Pump();
                var warmup = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32); warmup.Render(root); Pump();
                var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(root);
                using (var stream = File.Create(Path.Combine(output, "previews", name + ".png"))) { var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(stream); }
                boards.Add($"<figure><a href='previews/{name}.png'><img src='previews/{name}.png' alt='{name}, dati inventati'></a><figcaption>{theme} · {size.Width}×{size.Height} DIP · {scene} · fixture inventate</figcaption></figure>");
                captures.Add(new { Name = name, Theme = theme.ToString(), Scene = scene, Width = size.Width, Height = size.Height,
                    ChartCount = activeCharts.Length, ChartWidth = activeCharts[0].ActualWidth, ChartHeight = activeCharts[0].ActualHeight,
                    HistoryCount = vm.Performance.History.Count, HorizontalScroll = page.ScrollableWidth, InspectorExpanded = scene == "technical" });
            }
            finally
            {
                vm.StopAsync().GetAwaiter().GetResult(); ((PortsView)window.FindName("PortContent")).StopViewport(); ((ProcessManagerView)window.FindName("ProcessView")).StopViewport(); ((WorkspaceView)window.FindName("WorkspaceView")).StopViewport();
                // Close only this unshown, task-free fixture; no external app/input.
                // This releases its logical tree instead of retaining every scene.
                Require(vm.Workspaces.Sessions.TryBeginClose(), "Fixture unexpectedly owns a task."); window.Close(); Pump();
            }
            void Layout() { for (int i = 0; i < 3; i++) { root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout(); Pump(); } }
        }
    }
    private static PortSnapshot Snapshot(int second, DateTimeOffset start, SystemPerformanceSampler sampler, string scene = "")
    {
        long stamp = (long)second * Stopwatch.Frequency; var at = start.AddSeconds(second);
        var issue = new CollectionIssue("Fixture.System", CollectionIssueKind.InformationUnavailable, "Fixture dichiarata: una sorgente o un campo non disponibile.");
        var cpu = scene == "first-cpu" ? MetricReading.Missing(MetricStatus.FirstSample, "Fixture PDH: prima raccolta senza baseline")
            : scene == "unknown-cpu" ? MetricReading.Missing(MetricStatus.Unknown, "Fixture CPU sconosciuta") : MetricReading.Known(32 + Math.Sin(second * .21) * 14, "Fixture: media macchina su 16 processori logici, non un core.");
        var memory = scene == "missing-memory" ? new PhysicalMemory(null, null, MetricStatus.Error, "Fixture memoria non accessibile") : new PhysicalMemory(32UL << 30, 12UL << 30, MetricStatus.Available, "Fixture: memoria fisica, totale meno disponibile.");
        DiskActivity[] disks = [new("0 Fixture SSD", MetricReading.Known(1048576 + second * 1024, "Fixture byte/s"), MetricReading.Known(524288, "Fixture byte/s"), MetricReading.Known(12, "Fixture attività, non saturazione")), new("1 Fixture HDD", MetricReading.Known(1048576, "Fixture byte/s"), MetricReading.Known(524288, "Fixture byte/s"), MetricReading.Known(3, "Fixture attività")), new("_Total", MetricReading.Known(2097152 + second * 1024, "Fixture totale byte/s"), MetricReading.Known(1048576, "Fixture totale byte/s"), MetricReading.Missing(MetricStatus.Unsupported, "Attività aggregata non supportata"))];
        if (scene == "missing-disk") disks = disks.Where(d => d.Instance != "0 Fixture SSD").ToArray();
        NetworkCounters[] nics = [new("fixture-ethernet", "Fixture Ethernet", "Scheda inventata per la galleria WPF", "Ethernet", true, true, (ulong)second * 1048576, (ulong)second * 131072, stamp, MetricStatus.Available, "Fixture counters"), new("fixture-virtual", "Fixture vEthernet / VPN", "Livello virtuale inventato; può duplicare traffico", "Ethernet", true, false, (ulong)second * 1048576, (ulong)second * 131072, stamp, MetricStatus.Available, "Fixture counters"), new("fixture-bluetooth", "Fixture Bluetooth", "Interfaccia disconnessa inventata", "Wireless80211", false, false, null, null, stamp, MetricStatus.Disconnected, "Fixture disconnessa")];
        if (scene == "partial-network") nics[1] = nics[1] with { Status = MetricStatus.Error, ReceivedBytes = null, SentBytes = null, Detail = "Fixture contatori non disponibili" };
        var sample = new SystemPerformanceSample(at, stamp, cpu, memory, disks, nics, new("CPU dimostrativa · dati inventati", 16, "Windows fixture", "X64"), scene.Length == 0 ? [] : [issue]);
        var readings = Enumerable.Range(1, 10).Select(i => new ProcessReading(new(18000 + i, "fixture-worker-" + i, @"C:\Fixture\worker.exe", i == 10 ? null : (long)i << 27, start.AddMinutes(-20)), new(i == 10 ? null : i * 1.1, "Fixture CPU macchina"))).ToArray();
        var entries = readings.Select((r, i) => new PortEntry(new(TransportProtocol.Tcp, IPAddress.Loopback, 5173 + i, IPAddress.Any, 0, i == 9 ? TcpState.Unknown : TcpState.Established, r.Process.ProcessId), r.Process)).ToArray();
        return new(entries, [issue], at, at, new(readings, [issue], at, at), false, performance: sampler.Sample(sample, default));
    }
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var nested in Descendants(child)) yield return nested; } }
    private sealed class BindingErrors : TraceListener
    { internal readonly List<string> Errors = []; public override void Write(string? message) { } public override void WriteLine(string? message) { if (!string.IsNullOrWhiteSpace(message)) Errors.Add(message); } }
    private sealed class FixtureMonitor : IPortMonitor
    {
        public event EventHandler<MonitorUpdate>? Updated; public long Generation => 1; internal int Refreshes;
        public void Start() { } public void Pause() { } public void Refresh() => Refreshes++; public Task StopAsync() => Task.CompletedTask;
        internal void Emit(long sequence, PortSnapshot? snapshot, MonitorState state = MonitorState.Partial) => Updated?.Invoke(this, new(1, sequence, state, snapshot));
    }
    private sealed class Inert : IProcessActions, IProcessControlService, IProcessActionConfirmation
    {
        internal int Requests;
        public void Copy(string text) { Requests++; throw new InvalidOperationException("No clipboard in renderer."); }
        public Task OpenFolderAsync(string path, CancellationToken token) { Requests++; throw new InvalidOperationException("No Explorer in renderer."); }
        public Task<ProcessPreparation> PrepareAsync(ProcessSnapshot observed, ProcessControlKind kind, CancellationToken token) { Requests++; throw new InvalidOperationException("No process control in renderer."); }
        public Task<bool> ConfirmAsync(ProcessActionTarget target, ProcessControlKind kind, CancellationToken token) { Requests++; throw new InvalidOperationException("No visible dialog in renderer."); }
    }
}
