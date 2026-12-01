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
using ProcBeacon.Core.Diagnostics;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Workspaces;

// Native WPF fixture renderer. No App.OnStartup, Show, HWND, desktop input,
// personal stores, live collector, network request, process action or benchmark.
internal static class PortsProbe
{
    internal static void Run(string directory)
    {
        var output = Path.GetFullPath(directory); if (Directory.Exists(output)) throw new IOException("Use a new output directory.");
        Directory.CreateDirectory(Path.Combine(output, "previews"));
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new() { Source = new Uri("/ProcBeacon.App;component/Themes/Dark.xaml", UriKind.Relative) });
        var appearance = new AppearanceService(app.Resources, () => new(false, true)); var bindingErrors = new BindingErrors();
        PresentationTraceSources.DataBindingSource.Listeners.Add(bindingErrors);
        var captures = new List<object>(); var boards = new List<(string Name, string Caption)>();
        try
        {
            foreach (var theme in new[] { AppearanceMode.Dark, AppearanceMode.Light })
            foreach (var size in new[] { new Size(1404, 841), new Size(964, 601) })
            foreach (string scene in new[] { "endpoint", "closed", "timeline", "probe", "many", "empty", "unknown", "previous", "error", "no-data", "lookup", "long-context" }) Capture(theme, size, scene);
            Require(bindingErrors.Errors.Count == 0, string.Join(Environment.NewLine, bindingErrors.Errors));
            File.WriteAllText(Path.Combine(output, "results.json"), JsonSerializer.Serialize(new {
                AppSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(MainWindow).Assembly.Location))),
                Scope = "48 authentic native WPF fixture scenes at 96 dpi; no HWND, desktop input, personal stores, live network or profiling",
                Passed = true, DesktopInput = false, Profiling = false, BindingErrors = bindingErrors.Errors, Captures = captures
            }, new JsonSerializerOptions { WriteIndented = true }));
            var figures = string.Join("\n", boards.Select(b => $"<figure><a href='previews/{b.Name}.png'><img src='previews/{b.Name}.png' alt='{b.Caption}'></a><figcaption>{b.Caption}</figcaption></figure>"));
            File.WriteAllText(Path.Combine(output, "index.html"), "<!doctype html><html lang='it'><meta charset='utf-8'><title>ProcBeacon B5 — Ports</title><style>body{font:15px Segoe UI,sans-serif;background:#191b1d;color:#edf0f2;max-width:1440px;margin:32px auto}img{max-width:100%;border:1px solid #78828b}figure{margin:32px 0}a{color:#9bc2ec}</style><h1>B5 — Ports e P1, WPF autentica</h1><p>48 catture con dati inventati. Dark/Light, largo/compatto; nessun input desktop, richiesta di rete, ritocco o profiling. Dimensioni DIP client; non prove DPI Windows. B6 non avviato.</p><p><a href='results.json'>Risultati e provenienza</a></p>" + figures + "</html>");
            Console.WriteLine($"Passed {captures.Count} B5 WPF scenes; zero binding errors or native action requests.");
        }
        finally { PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingErrors); app.Shutdown(); }

        void Capture(AppearanceMode theme, Size size, string scene)
        {
            appearance.Select(theme); var monitor = new Monitor(); var dispatcher = new WpfUiDispatcher(Dispatcher.CurrentDispatcher);
            var config = Configuration(scene == "long-context"); var provider = new DisabledWorkspaceProvider(); var store = new MemoryWorkspaceStore();
            store.SaveAsync(config, default).GetAwaiter().GetResult();
            var workspaces = new WorkspaceViewModel(new(provider, provider, provider), store, dispatcher);
            var vm = new MainViewModel(monitor, dispatcher, new InertActions(), workspaces: workspaces, portProbe: new InertProbe());
            var window = new MainWindow(vm); var root = (Grid)window.Content; root.SetResourceReference(Panel.BackgroundProperty, "CanvasBrush");
            var view = (PortsView)window.FindName("PortContent"); var grid = (DataGrid)view.FindName("PortsGrid");
            try
            {
                vm.Start(); workspaces.StartAsync().GetAwaiter().GetResult(); vm.ShowPortsCommand.Execute(null);
                var at = DateTimeOffset.UtcNow.AddSeconds(-3); var entries = Entries(scene == "many" ? 600 : 16, scene == "long-context");
                if (scene == "timeline") entries[1] = entries[1] with { Endpoint = entries[1].Endpoint with { State = TcpState.Listen } };
                var first = Snapshot(entries, at, scene == "timeline");
                if (scene != "no-data") monitor.Emit(1, first); Pump();
                if (scene == "timeline") { entries[0] = entries[0] with { Endpoint = entries[0].Endpoint with { State = TcpState.CloseWait } }; first = Snapshot(entries, at.AddSeconds(1), true); monitor.Emit(2, first); Pump(); }
                if (scene != "no-data")
                {
                    var process = entries[0].Process!;
                    var association = new WorkspaceAssociation(WorkspaceAssociationKind.Inferred, config.Workspaces[0].Id, config.Workspaces[0].Services[0].Id, "RegisteredServiceEntry", [], [new("RegisteredRootContainsEntry", "apps/api/server.cjs")]);
                    var observed = new WorkspaceObservedProcess(first.Processes!.Entries[0], new([entries[0]], true, false, "Fixture: letture non atomiche"), association);
                    vm.PortDiagnostics.ApplyProjection(new(100, 1, scene == "timeline" ? 2 : 1, config, [], [observed], first.Processes.CapturedAt, true, false, false, false));
                }
                vm.SelectedRow = vm.Ports.Cast<PortRowViewModel>().FirstOrDefault(r => r.ProcessId == 18000);
                if (scene == "unknown") vm.SelectedRow = vm.Ports.Cast<PortRowViewModel>().First(r => r.StateText == "Unknown");
                if (scene == "previous") monitor.Emit(2, state: MonitorState.Paused);
                if (scene == "error") { monitor.Emit(2, new([], [], at.AddSeconds(1), at.AddSeconds(1), networkError: "Errore fixture nella lettura rete"), MonitorState.Error); vm.IssuesExpanded = true; }
                if (scene == "no-data") monitor.Emit(1, state: MonitorState.Error);
                if (scene == "empty") vm.SearchText = "nessun-processo-fixture";
                if (scene == "lookup") { vm.SearchText = "pid:18002"; vm.PortDiagnostics.Query = "5173"; vm.PortDiagnostics.Selected = vm.PortDiagnostics.Endpoints.First(r => r.Port.ProcessId == 18001); }
                vm.PortsInspectorOpen = scene is not ("closed" or "many" or "empty" or "no-data");
                vm.PortsInspectorTab = scene == "timeline" ? 1 : scene == "probe" ? 2 : 0;
                if (scene == "probe") vm.PortDiagnostics.UseSelectedProbeCommand.Execute(null);
                Layout(); Require(new WindowInteropHelper(window).Handle == IntPtr.Zero, "Renderer created an HWND.");
                Require(grid.EnableRowVirtualization && grid.EnableColumnVirtualization, "Table virtualization lost.");
                Require(grid.ActualHeight >= grid.ColumnHeaderHeight + 3 * grid.RowHeight, $"Main table too short in {scene} at {size}: {grid.ActualHeight}");
                var scroll = Descendants(grid).OfType<ScrollViewer>().First(); Require(scroll.ScrollableWidth < 1, $"Unexpected default table overflow {scene}/{size}: {scroll.ScrollableWidth}");
                if (scene == "previous" || scene == "error") Require(vm.PortDiagnostics.Selected?.Previous == true, "Old endpoint missing stale label.");
                if (scene == "unknown") Require(vm.PortDiagnostics.Selected?.Port.StateText == "Unknown", "Native state changed.");
                if (scene == "probe")
                {
                    foreach (var button in Descendants(view).OfType<Button>().Where(b => b.Command == vm.PortDiagnostics.ProbeCommand || b.Command == vm.PortDiagnostics.CancelProbeCommand))
                    {
                        DependencyObject? parent = VisualTreeHelper.GetParent(button);
                        while (parent is not null && parent is not ScrollViewer) parent = VisualTreeHelper.GetParent(parent);
                        var viewport = (ScrollViewer)parent!; var bounds = button.TransformToAncestor(viewport).TransformBounds(new Rect(button.RenderSize));
                        Require(bounds.Top >= 0 && bounds.Bottom <= viewport.ActualHeight + 1, $"Probe action clipped at {size}: {bounds} / {viewport.ActualHeight}");
                    }
                }
                foreach (var control in Descendants(root).OfType<Button>().Where(b => Participates(b, root)))
                { var bounds = control.TransformToAncestor(root).TransformBounds(new Rect(control.RenderSize)); Require(bounds.Left >= -1 && bounds.Right <= size.Width + 1, $"Command outside frame {control.Content}: {bounds}"); }
                foreach (var element in Descendants(root).OfType<UIElement>().Prepend(root)) element.InvalidateVisual();
                Layout(); var warmup = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32); warmup.Render(root); Pump();
                var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(root);
                string name = $"{theme.ToString().ToLowerInvariant()}-{(int)size.Width}-{scene}";
                using var file = File.Create(Path.Combine(output, "previews", name + ".png")); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(file);
                boards.Add((name, $"{theme} · {size.Width}×{size.Height} DIP · {scene} · dati inventati"));
                captures.Add(new { Name = name, Scene = scene, Theme = theme.ToString(), Width = size.Width, Height = size.Height, GridWidth = grid.ActualWidth, GridHeight = grid.ActualHeight, HorizontalScroll = scroll.ScrollableWidth, Rows = grid.Items.Count, InspectorOpen = vm.PortsInspectorOpen });
            }
            finally { vm.StopAsync().GetAwaiter().GetResult(); view.StopViewport(); ((WorkspaceView)window.FindName("WorkspaceView")).StopViewport(); }
            void Layout() { for (int i = 0; i < 3; i++) { root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout(); Pump(); } }
        }
    }
    private static WorkspaceConfiguration Configuration(bool longText)
    {
        var service = new WorkspaceService(Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"), longText ? "Servizio di sincronizzazione incrementale e diagnostica dello sviluppo locale" : "API", @"apps\api");
        return new(1, true, [new(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), "Atlas", @"C:\Fixture\Atlas", [service])]);
    }
    private static PortEntry[] Entries(int count, bool longText) => Enumerable.Range(0, count).Select(i => {
        bool ipv6 = i % 3 == 1, udp = i % 5 == 3;
        TcpState? state = udp ? null : i == 1 ? TcpState.Unknown : i < 4 ? TcpState.Listen : TcpState.Established;
        var endpoint = new NetworkEndpoint(udp ? TransportProtocol.Udp : TransportProtocol.Tcp, ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback,
            i < 4 ? 5173 : 8000 + i, udp || state == TcpState.Listen ? null : ipv6 ? IPAddress.IPv6Any : IPAddress.Any,
            udp || state == TcpState.Listen ? null : i == 1 ? 0 : i == 4 ? 5173 : 443, state, 18000 + i);
        return new PortEntry(endpoint, new(18000 + i, longText && i == 0 ? "node-development-synchronization-worker-long-name" : i % 2 == 0 ? "node" : "dotnet", @"C:\Fixture\Runtime\node.exe", 42 * 1024 * 1024, DateTimeOffset.UtcNow.AddHours(-1).AddSeconds(i)));
    }).ToArray();
    private static PortSnapshot Snapshot(PortEntry[] entries, DateTimeOffset at, bool complete = false)
    {
        CollectionIssue[] issues = complete ? [] : [new("Tcp/IPv6.State", CollectionIssueKind.InformationUnavailable, "Fixture: stato nativo 0 conservato come Unknown.")];
        return new(entries, issues, at, at, new(entries.Select(e => new ProcessReading(e.Process!, new(null, "Fixture: primo campione"))).ToArray(), issues, at, at), complete);
    }
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static bool Participates(FrameworkElement control, Visual root)
    { if (control.ActualWidth <= 0) return false; DependencyObject? current = control; while (current is not null && current != root) { if (current is UIElement e && e.Visibility != Visibility.Visible) return false; current = VisualTreeHelper.GetParent(current); } return current == root; }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var nested in Descendants(child)) yield return nested; } }
    private sealed class BindingErrors : TraceListener
    { internal readonly List<string> Errors = []; public override void Write(string? message) { } public override void WriteLine(string? message) { if (!string.IsNullOrWhiteSpace(message)) Errors.Add(message); } }
    private sealed class InertActions : IProcessActions
    { public void Copy(string text) => throw new InvalidOperationException("No clipboard in render."); public Task OpenFolderAsync(string path, CancellationToken token) => throw new InvalidOperationException("No Explorer in render."); }
    private sealed class InertProbe : ILocalEndpointProbe
    { public Task<LocalProbeResult> RunAsync(LocalProbeRequest request, CancellationToken token) => throw new InvalidOperationException("No network in render."); }
    private sealed class Monitor : IPortMonitor
    {
        public event EventHandler<MonitorUpdate>? Updated;
        public long Generation => 1;
        public void Start() { } public void Refresh() { } public void Pause() { } public Task StopAsync() => Task.CompletedTask;
        internal void Emit(long sequence, PortSnapshot? snapshot = null, MonitorState state = MonitorState.Partial) => Updated?.Invoke(this, new(1, sequence, state, snapshot, state == MonitorState.Error ? "Errore fixture" : null));
    }
}
