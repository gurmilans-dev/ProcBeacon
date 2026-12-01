using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
using ProcBeacon.Core.Workspaces;

// Real WPF, invented facts. No App startup, HWND, desktop client/input or timing mode.
internal static class SearchProbe
{
    internal static void Run(string directory)
    {
        string output = Path.GetFullPath(directory); if (Directory.Exists(output)) throw new IOException("Use a fresh output directory.");
        Directory.CreateDirectory(Path.Combine(output, "previews"));
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new() { Source = new Uri("/ProcBeacon.App;component/Themes/Dark.xaml", UriKind.Relative) });
        var environment = new AppearanceEnvironment(false, true); var appearance = new AppearanceService(app.Resources, () => environment);
        var errors = new BindingErrors(); PresentationTraceSources.DataBindingSource.Listeners.Add(errors); var captures = new List<object>(); var boards = new List<string>();
        try
        {
            foreach (var theme in new[] { AppearanceMode.Dark, AppearanceMode.Light })
            foreach (var size in new[] { new Size(1404, 841), new Size(964, 601) })
            foreach (string scene in new[] { "initial", "ambiguous", "five-nodes", "project-node", "services", "unknown", "no-results", "invalid-prefix", "long", "long-path", "unavailable", "unobserved-port", "paused", "stale", "ports", "back" }) Capture(theme, size, scene);
            foreach (bool light in new[] { false, true }) { environment = new(false, light); Capture(AppearanceMode.System, new(964, 601), "five-nodes"); }
            foreach (double scale in new[] { 1.25, 1.5 }) Capture(AppearanceMode.Dark, new(964, 601), "long-path", scale);
            Require(errors.Errors.Count == 0, string.Join(Environment.NewLine, errors.Errors));
            File.WriteAllText(Path.Combine(output, "results.json"), JsonSerializer.Serialize(new {
                AppSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(MainWindow).Assembly.Location))), Passed = true,
                DesktopInput = false, Profiling = false, BindingErrors = errors.Errors, Captures = captures,
                Scope = "Native WPF with invented registrations, process identities, P0 context and endpoints. No HWND, input, native collection/actions or productivity measurement. 125/150% raster density is not native Windows DPI validation. Automatic appearance uses injected light/dark environment."
            }, new JsonSerializerOptions { WriteIndented = true }));
            File.WriteAllText(Path.Combine(output, "index.html"), "<!doctype html><html lang='it'><meta charset='utf-8'><title>ProcBeacon B8 — Vai a</title><style>body{font:15px Segoe UI,sans-serif;background:#191b1d;color:#edf0f2;max-width:1440px;margin:32px auto}img{max-width:100%;border:1px solid #78828b}figure{margin:32px 0}a{color:#9bc2ec}</style><h1>B8 — Ricerca globale e navigazione</h1><p>Render WPF autentici con fixture inventate. Nessun controllo desktop, HWND, collector reale, comando, ritocco o profiling. Densità raster ≠ DPI Windows; Automatico con ambiente iniettato. B9 non avviato.</p><p><a href='results.json'>Provenienza e verifiche</a></p>" + string.Join("\n", boards) + "</html>");
            Console.WriteLine($"Passed {captures.Count} B8 WPF scenes; zero binding errors, HWND, polls or native actions.");
        }
        finally { PresentationTraceSources.DataBindingSource.Listeners.Remove(errors); app.Shutdown(); }

        void Capture(AppearanceMode theme, Size size, string scene, double scale = 1)
        {
            appearance.Select(theme); var provider = new DisabledWorkspaceProvider(); var store = new MemoryWorkspaceStore();
            bool longer = scene.StartsWith("long", StringComparison.Ordinal);
            var config = Configuration(longer); store.SaveAsync(config, default).GetAwaiter().GetResult();
            var dispatcher = new WpfUiDispatcher(Dispatcher.CurrentDispatcher);
            var workspaces = new WorkspaceViewModel(new(provider, provider, provider), store, dispatcher);
            var monitor = new FixtureMonitor(); var inert = new Inert(); var vm = new MainViewModel(monitor, dispatcher, inert, inert, inert, workspaces);
            var window = new MainWindow(vm); var root = (Grid)window.Content; root.SetResourceReference(Panel.BackgroundProperty, "CanvasBrush");
            var palette = (SearchPaletteView)window.FindName("GlobalPalette"); var list = (ListBox)palette.FindName("SearchResults"); var input = (TextBox)palette.FindName("SearchInput");
            try
            {
                vm.Start(); workspaces.StartAsync().GetAwaiter().GetResult(); Pump();
                var snapshot = Snapshot(longer); monitor.Emit(1, snapshot); Pump();
                var rows = snapshot.Processes!.Entries.Select((reading, i) => new WorkspaceObservedProcess(reading, ProcessCorrelation.Associate(reading.Process, snapshot, snapshot.Entries),
                    new(i >= 3 ? WorkspaceAssociationKind.Unknown : WorkspaceAssociationKind.Inferred, i >= 3 ? null : config.Workspaces[i % 2].Id,
                        i >= 3 ? null : config.Workspaces[i % 2].Services[0].Id, i >= 3 ? "ContextUnavailable" : "RegisteredServiceEntry", [], i >= 3 ? [] : [new("RegisteredRootContainsEntry", "apps/api/server.cjs")]))).ToArray();
                vm.Processes.ApplyProjection(new(1000, 1, 1, config, [], rows, snapshot.Processes.CapturedAt, true, false, false, false));
                vm.ShowWorkspacesCommand.Execute(null); Layout();
                ApplicationCommands.Find.Execute(null, window); Wait();
                input.Text = scene switch { "ambiguous" => "5173", "five-nodes" or "stale" => "node", "project-node" => "node Notes", "services" => "Atlas API", "unknown" => "pid:18004", "no-results" => "missing-fixture-result", "invalid-prefix" => "port:65536", "long" => "sync", "long-path" => "node-sync", "unavailable" => "pid:5173", "unobserved-port" => "port:3000", "paused" or "ports" => "port:5173", "back" => "pid:18001", _ => "" }; Wait();
                if (scene == "unavailable") { monitor.Emit(2, null, MonitorState.Error); Wait(); Require(vm.GlobalSearch.Results.Count == 0 && vm.GlobalSearch.Status.Contains("sorgenti", StringComparison.Ordinal), "Unavailable data presented as empty complete data."); }
                if (scene == "paused") { monitor.Emit(2, null, MonitorState.Paused); Wait(); }
                if (scene == "stale") { vm.GlobalSearch.Selected = vm.GlobalSearch.Results.First(); var identity = vm.GlobalSearch.Selected.Target.Identity; monitor.Emit(2, Snapshot(false, identity)); Wait(); Require(vm.GlobalSearch.Selected is null && vm.GlobalSearch.Status.Contains("non è più disponibile", StringComparison.Ordinal), "Stale identity gained a selection."); }
                if (scene == "ports") { vm.GlobalSearch.OpenSelectedCommand.Execute(null); Pump(); Require(vm.IsPortsActive && vm.Ports.Cast<object>().Count() == 2 && vm.SelectedRow is null && !vm.PortsInspectorOpen, "Local port route lost multiplicity or selected an owner/empty inspector."); }
                if (scene == "back") { vm.GlobalSearch.OpenSelectedCommand.Execute(null); Pump(); Require(vm.IsProcessesActive && vm.Processes.SelectedRow?.ProcessId == 18001, "Wrong process route."); vm.SearchBackCommand.Execute(null); Pump(); Require(vm.IsWorkspacesActive && !vm.HasSearchBack, "Source context not restored."); }
                Layout(); Require(new WindowInteropHelper(window).Handle == IntPtr.Zero, "Unexpected HWND.");
                if (vm.GlobalSearch.IsOpen)
                {
                    Require(palette.ActualWidth >= 600 && palette.ActualHeight == 500 && list.ActualHeight >= 150, $"Unusable palette {size}/{scene}: {palette.RenderSize}/{list.ActualHeight}");
                    Require(Descendants(list).OfType<ScrollViewer>().First().ScrollableWidth < 1 && VirtualizingPanel.GetIsVirtualizing(list), "Result overflow/virtualization lost.");
                    var bounds = palette.TransformToAncestor(root).TransformBounds(new Rect(palette.RenderSize)); Require(bounds.Left >= 0 && bounds.Right <= size.Width && bounds.Bottom <= size.Height, "Palette outside shell.");
                    if (scene == "five-nodes") Require(vm.GlobalSearch.Results.Count == 5 && vm.GlobalSearch.Results.Select(r => r.Detail).Distinct().Count() == 5, "Duplicate processes indistinguishable.");
                    if (scene == "project-node") Require(vm.GlobalSearch.Results.Count == 1 && vm.GlobalSearch.Results[0].Target.ProcessId == 18001, "Wrong project node.");
                    if (scene == "ambiguous") Require(vm.GlobalSearch.Results.Any(r => r.Target.Kind == SearchTargetKind.Process) && vm.GlobalSearch.Results.Any(r => r.Target.Kind == SearchTargetKind.LocalPort), "Numeric ambiguity lost.");
                    if (scene == "unknown") Require(vm.GlobalSearch.Selected?.Target.Identity is null && vm.GlobalSearch.SelectedInformation.Contains("identità n/d", StringComparison.Ordinal), "Missing identity invented.");
                }
                Require(monitor.Refreshes == 0 && inert.Requests == 0, "Unexpected poll/native action.");
                string name = $"{theme.ToString().ToLowerInvariant()}-{appearance.EffectiveTheme.ToLowerInvariant()}-{(int)size.Width}-{scene}-{scale:0.00}".Replace(',', '.');
                foreach (var e in Descendants(root).OfType<UIElement>().Prepend(root)) e.InvalidateVisual(); root.UpdateLayout(); Pump();
                var warmup = new RenderTargetBitmap((int)(size.Width * scale), (int)(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32); warmup.Render(root); Pump();
                var bitmap = new RenderTargetBitmap((int)(size.Width * scale), (int)(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32); bitmap.Render(root);
                using (var stream = File.Create(Path.Combine(output, "previews", name + ".png"))) { var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(stream); }
                boards.Add($"<figure><a href='previews/{name}.png'><img src='previews/{name}.png' alt='{name}, dati inventati'></a><figcaption>{theme} ({appearance.EffectiveTheme}) · {size.Width}×{size.Height} DIP · {scene} · raster {scale} · fixture inventate</figcaption></figure>");
                captures.Add(new { Name = name, Theme = theme.ToString(), appearance.EffectiveTheme, Scene = scene, Width = size.Width, Height = size.Height, RasterScale = scale, PaletteOpen = vm.GlobalSearch.IsOpen, ListHeight = list.ActualHeight, Results = vm.GlobalSearch.Results.Count, Status = vm.GlobalSearch.Status });
            }
            finally
            {
                vm.StopAsync().GetAwaiter().GetResult(); ((PortsView)window.FindName("PortContent")).StopViewport(); ((ProcessManagerView)window.FindName("ProcessView")).StopViewport(); ((WorkspaceView)window.FindName("WorkspaceView")).StopViewport();
                Require(vm.Workspaces.Sessions.TryBeginClose(), "Fixture owns a task."); window.Close(); Pump();
            }
            void Layout() { for (int i = 0; i < 3; i++) { root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout(); Pump(); } }
            void Wait() { var deadline = Stopwatch.StartNew(); while (vm.GlobalSearch.IsSearching) { Pump(); if (deadline.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException("Search readiness"); Thread.Yield(); } Layout(); }
        }
    }
    private static WorkspaceConfiguration Configuration(bool longer) => new(1, false, [
        new(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), longer ? "Atlas — Local development synchronization and diagnostics workspace" : "Atlas", @"C:\Fixture\Atlas", [new(Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"), "API", @"apps\api")]),
        new(Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc"), "Notes", @"C:\Fixture\Notes", [new(Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd"), "Web", @"apps\web")])]);
    private static PortSnapshot Snapshot(bool longer, ProcessIdentity? restarted = null)
    {
        var at = DateTimeOffset.UtcNow; int[] pids = [5173, 18001, 18002, 18003, 18004];
        var readings = pids.Select((pid, i) => new ProcessReading(new(pid, i == 0 && longer ? "node-sync-development-worker-with-long-name" : "node", i == 4 ? null : @"C:\Fixture\" + (longer ? string.Join("\\", Enumerable.Repeat("workspace-with-a-long-directory-name", 10)) : "Runtime") + @"\node.exe", i == 4 ? null : 134217728 + i * 10485760, i == 4 ? null : DateTimeOffset.UnixEpoch.AddDays(500).AddMinutes(-10).AddTicks(pid == restarted?.ProcessId ? 1 : 0)), new(i == 4 ? null : i * .4, "Fixture: CPU macchina"))).ToArray();
        var entries = readings.Take(4).Select((r, i) => new PortEntry(new(TransportProtocol.Tcp, IPAddress.Loopback, i == 0 ? 5173 : 8000 + i, IPAddress.Any, 0, i == 0 ? TcpState.Unknown : TcpState.Listen, r.Process.ProcessId), r.Process))
            .Append(new(new(TransportProtocol.Udp, IPAddress.IPv6Loopback, 5173, null, null, null, 18001), readings[1].Process)).ToArray();
        CollectionIssue[] issues = [new("Tcp.State", CollectionIssueKind.InformationUnavailable, "Fixture: stato nativo 0 conservato come Unknown.")];
        return new(entries, issues, at, at, new(readings, issues, at, at), false);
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
        public void Copy(string text) { Requests++; throw new InvalidOperationException("No clipboard."); }
        public Task OpenFolderAsync(string path, CancellationToken token) { Requests++; throw new InvalidOperationException("No Explorer."); }
        public Task<ProcessPreparation> PrepareAsync(ProcessSnapshot observed, ProcessControlKind kind, CancellationToken token) { Requests++; throw new InvalidOperationException("No process control."); }
        public Task<bool> ConfirmAsync(ProcessActionTarget target, ProcessControlKind kind, CancellationToken token) { Requests++; throw new InvalidOperationException("No native dialog."); }
    }
}
