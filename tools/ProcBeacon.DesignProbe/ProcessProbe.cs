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
using ProcBeacon.Core.Workspaces;

// Fixture-only native WPF rendering. No Show/EnsureHandle, App.OnStartup,
// desktop input, live collectors, process control, Clipboard/Explorer or profiling.
internal static class ProcessProbe
{
    internal static void Run(string directory, bool smoke = false)
    {
        var output = Path.GetFullPath(directory); if (Directory.Exists(output)) throw new IOException("Use a new output directory.");
        Directory.CreateDirectory(Path.Combine(output, "previews"));
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new() { Source = new Uri("/ProcBeacon.App;component/Themes/Dark.xaml", UriKind.Relative) });
        var appearance = new AppearanceService(app.Resources, () => new(false, true)); var errors = new BindingErrors();
        PresentationTraceSources.DataBindingSource.Listeners.Add(errors); var rows = new List<object>(); var boards = new List<(string Name, string Caption)>();
        try
        {
            foreach (var theme in smoke ? new[] { AppearanceMode.Dark } : new[] { AppearanceMode.Dark, AppearanceMode.Light })
            foreach (var size in new[] { new Size(1404, 841), new Size(964, 601) })
            foreach (string scene in smoke ? new[] { "detail", "endpoints", "actions" } : new[] { "detail", "explicit", "closed", "endpoints", "actions", "unknown", "unknown-attribution", "unknown-endpoints", "partial", "previous", "error", "empty", "many", "long-context" }) Capture(theme, size, scene);
            foreach (var theme in smoke ? new[] { AppearanceMode.Dark } : new[] { AppearanceMode.Dark, AppearanceMode.Light })
            foreach (bool acknowledged in new[] { false, true }) Dialog(theme, acknowledged);
            Require(errors.Errors.Count == 0, string.Join(Environment.NewLine, errors.Errors));
            File.WriteAllText(Path.Combine(output, "results.json"), JsonSerializer.Serialize(new {
                AppSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(MainWindow).Assembly.Location))),
                Passed = true, DesktopInput = false, Profiling = false, BindingErrors = errors.Errors, Captures = rows,
                Scope = "Authentic WPF fixtures at 96 dpi. Invented processes, P0 projections and risk target; no HWND, desktop input or native action."
            }, new JsonSerializerOptions { WriteIndented = true }));
            string figures = string.Join("\n", boards.Select(b => $"<figure><a href='previews/{b.Name}.png'><img src='previews/{b.Name}.png' alt='{b.Caption}'></a><figcaption>{b.Caption}</figcaption></figure>"));
            File.WriteAllText(Path.Combine(output, "index.html"), "<!doctype html><html lang='it'><meta charset='utf-8'><title>ProcBeacon B6 — Processes</title><style>body{font:15px Segoe UI,sans-serif;background:#191b1d;color:#edf0f2;max-width:1440px;margin:32px auto}img{max-width:100%;border:1px solid #78828b}figure{margin:32px 0}a{color:#9bc2ec}</style><h1>B6 — Processes e dialogo di rischio</h1><p>WPF autentica con dati inventati. Dark/Light, largo/compatto. Nessun input desktop, HWND, azione nativa, ritocco o profiling. DIP client, non prove DPI Windows. B7 non avviato.</p><p><a href='results.json'>Provenienza e verifiche</a></p>" + figures + "</html>");
            Console.WriteLine($"Passed {rows.Count} B6 native WPF scenes; no binding errors or native actions.");
        }
        finally { PresentationTraceSources.DataBindingSource.Listeners.Remove(errors); app.Shutdown(); }

        void Capture(AppearanceMode theme, Size size, string scene)
        {
            appearance.Select(theme); var monitor = new FixtureMonitor(); var inert = new Inert(); var dispatcher = new WpfUiDispatcher(Dispatcher.CurrentDispatcher);
            var config = Configuration(scene == "long-context"); var store = new MemoryWorkspaceStore(); store.SaveAsync(config, default).GetAwaiter().GetResult();
            var provider = new DisabledWorkspaceProvider(); var workspace = new WorkspaceViewModel(new(provider, provider, provider), store, dispatcher);
            var vm = new MainViewModel(monitor, dispatcher, inert, inert, inert, workspace); var window = new MainWindow(vm);
            var root = (Grid)window.Content; root.SetResourceReference(Panel.BackgroundProperty, "CanvasBrush"); var view = (ProcessManagerView)window.FindName("ProcessView");
            var grid = (DataGrid)view.FindName("ProcessesGrid"); var at = DateTimeOffset.UtcNow.AddSeconds(-2); var snapshot = Snapshot(scene == "many" ? 600 : 16, at, scene == "long-context");
            try
            {
                vm.Start(); workspace.StartAsync().GetAwaiter().GetResult(); vm.ShowProcessesCommand.Execute(null); monitor.Emit(1, snapshot); Pump();
                var association = new WorkspaceAssociation(scene == "unknown-attribution" ? WorkspaceAssociationKind.Unknown : scene == "explicit" ? WorkspaceAssociationKind.Explicit : WorkspaceAssociationKind.Inferred, scene == "unknown-attribution" ? null : config.Workspaces[0].Id, scene == "unknown-attribution" ? null : config.Workspaces[0].Services[0].Id,
                    "RegisteredServiceEntry", [], [new("RegisteredRootContainsEntry", "apps/api/server.cjs")]);
                var observed = new WorkspaceObservedProcess(snapshot.Processes!.Entries[0], ProcessCorrelation.Associate(snapshot.Processes.Entries[0].Process, snapshot, snapshot.Entries.Where(e => e.Endpoint.OwnerProcessId == 18000)), association);
                vm.Processes.ApplyProjection(new(100, 1, 1, config, [], [observed], snapshot.Processes.CapturedAt, true, false, false, false));
                vm.Processes.SelectedRow = vm.Processes.Processes.Cast<ProcessRowViewModel>().Single(p => p.ProcessId == (scene is "unknown" or "unknown-endpoints" ? 18001 : 18000));
                if (scene == "partial") vm.Processes.ApplyProjection(new(101, 1, 1, config, [], [], at.AddMinutes(-1), true, false, false, false));
                if (scene == "previous") monitor.Emit(2, null, MonitorState.Paused);
                if (scene == "error") { var failed = new ProcessInventory([], [], at.AddSeconds(1), at.AddSeconds(1), "Errore fixture: inventario non disponibile"); monitor.Emit(2, new([], [], at.AddSeconds(1), at.AddSeconds(1), failed), MonitorState.Error); vm.Processes.IssuesExpanded = true; }
                if (scene == "empty") vm.Processes.SearchText = "nessun-processo-fixture";
                vm.Processes.InspectorTab = scene is "endpoints" or "unknown-endpoints" ? 1 : scene == "actions" ? 2 : 0;
                vm.Processes.DetailsExpanded = scene is not ("closed" or "many" or "empty"); Layout(); if (vm.Processes.SelectedRow is { } chosen) { grid.ScrollIntoView(chosen); Layout(); }
                Require(new WindowInteropHelper(window).Handle == IntPtr.Zero, "Unexpected HWND.");
                Require(grid.EnableRowVirtualization && grid.EnableColumnVirtualization, "Lost native virtualization.");
                Require(grid.ActualHeight >= grid.ColumnHeaderHeight + 3 * grid.RowHeight, $"Main table clipped {scene}/{size}: {grid.ActualHeight}");
                var scroll = Descendants(grid).OfType<ScrollViewer>().First(); Require(scroll.ScrollableWidth < 1, $"Avoidable main overflow {scene}/{size}: {scroll.ScrollableWidth}");
                if (scene is "endpoints" or "unknown-endpoints") { var endpoints = (DataGrid)view.FindName("ProcessEndpoints"); Require(endpoints.ActualHeight >= endpoints.ColumnHeaderHeight + endpoints.RowHeight, $"Endpoint row clipped {size}: {endpoints.ActualHeight}"); }
                if (scene == "unknown") Require(!vm.SafeActions.ForceTerminateCommand.CanExecute(null) && vm.Processes.SelectedRow?.CpuText == "n/d", "Unknown gained an action or fake CPU.");
                if (scene == "unknown-attribution") Require(vm.Processes.SelectedRow?.Attribution == "Unknown" && vm.Processes.SelectedRow?.Workspace == "Non attribuito", "Comparable Unknown was lost.");
                if (scene == "unknown-endpoints") Require(vm.Processes.SelectedRow?.EndpointRows.Single().StateText.Contains("Unknown", StringComparison.Ordinal) == true, "Original TCP Unknown was lost.");
                if (scene == "detail" || scene == "explicit") Require(vm.Processes.SelectedRow?.Workspace == "Atlas", "P0 context did not bind.");
                foreach (var button in Descendants(view).OfType<Button>().Where(b => Participates(b, root)))
                { var bounds = button.TransformToAncestor(root).TransformBounds(new Rect(button.RenderSize)); Require(bounds.Left >= -1 && bounds.Right <= size.Width + 1, $"Command out of frame {button.Content}: {bounds}"); }
                string name = $"{theme.ToString().ToLowerInvariant()}-{(int)size.Width}-{scene}"; Save(root, size, name, $"{theme} · {size.Width}×{size.Height} DIP · {scene} · fixture inventate");
                rows.Add(new { Name = name, Scene = scene, Theme = theme.ToString(), Width = size.Width, Height = size.Height, GridHeight = grid.ActualHeight, GridWidth = grid.ActualWidth, HorizontalScroll = scroll.ScrollableWidth, Rows = grid.Items.Count, InspectorOpen = vm.Processes.DetailsExpanded });
                Require(inert.Requests == 0, "Unexpected native request.");
            }
            finally { vm.StopAsync().GetAwaiter().GetResult(); view.StopViewport(); ((WorkspaceView)window.FindName("WorkspaceView")).StopViewport(); ((PortsView)window.FindName("PortContent")).StopViewport(); }
            void Layout() { for (int i = 0; i < 3; i++) { root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout(); Pump(); } }
        }
        void Dialog(AppearanceMode theme, bool acknowledged)
        {
            appearance.Select(theme); var target = new ProcessActionTarget(new(123456, DateTimeOffset.UtcNow.AddHours(-1)), "Fixture worker · target congelato", @"C:\Fixture\" + new string('x', 130) + @"\worker.exe");
            var dialog = new ProcessConfirmationWindow(target); var content = (Grid)dialog.Content; dialog.Content = null; var root = new Grid(); root.SetResourceReference(Panel.BackgroundProperty, "CanvasBrush"); dialog.Content = root; root.Children.Add(content); var size = new Size(504, 401);
            var ack = (CheckBox)dialog.FindName("Acknowledgement"); ack.IsChecked = acknowledged;
            root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout(); Pump();
            var submit = Descendants(root).OfType<Button>().Single(b => b.Content as string == "Termina forzatamente");
            Require(submit.IsEnabled == acknowledged && !submit.IsDefault, "Risk gate/default changed."); Require(((Button)dialog.FindName("CancelButton")).IsCancel, "Cancel gate changed.");
            Require(ReferenceEquals(target, dialog.DataContext) && new WindowInteropHelper(dialog).Handle == IntPtr.Zero, "Dialog target changed or HWND created.");
            string name = $"{theme.ToString().ToLowerInvariant()}-risk-{(acknowledged ? "acknowledged" : "blocked")}"; Save(root, size, name, $"{theme} · dialogo rischio · consenso {(acknowledged ? "spuntato nella fixture" : "non concesso")}");
            rows.Add(new { Name = name, Scene = "risk-dialog", Theme = theme.ToString(), Width = size.Width, Height = size.Height, Acknowledged = acknowledged, SubmitEnabled = submit.IsEnabled });
        }
        void Save(FrameworkElement root, Size size, string name, string caption)
        {
            foreach (var element in Descendants(root).OfType<UIElement>().Prepend(root)) element.InvalidateVisual(); root.UpdateLayout(); Pump();
            var warmup = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32); warmup.Render(root); Pump();
            var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(root);
            using var file = File.Create(Path.Combine(output, "previews", name + ".png")); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(file); boards.Add((name, caption));
        }
    }
    private static WorkspaceConfiguration Configuration(bool longer) => new(1, true, [new(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), "Atlas", @"C:\Fixture\Atlas", [new(Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"), longer ? "Servizio di sincronizzazione incrementale e diagnostica del progetto locale" : "API", @"apps\api")])]);
    private static PortSnapshot Snapshot(int count, DateTimeOffset at, bool longer)
    {
        var readings = Enumerable.Range(0, count).Select(i => new ProcessReading(new(18000 + i, i == 1 ? null : i == 0 && longer ? "node-development-synchronization-worker-with-long-name" : i % 3 == 0 ? "node" : "dotnet", i is 1 or 2 ? null : i % 3 == 0 ? @"C:\Fixture\Runtime\node.exe" : @"C:\Fixture\Runtime\dotnet.exe", i == 1 ? null : 1342177280, i == 1 ? null : at.AddMinutes(-10).AddSeconds(i % 60)), new(i == 1 ? null : i == 0 ? 87.1 : i % 10, i == 1 ? "CPU senza baseline o non leggibile" : "CPU macchina · 16 processori logici · intervallo 2 s"))).ToArray();
        var entries = readings.Select((r, i) => new PortEntry(new(TransportProtocol.Tcp, IPAddress.Loopback, 5173 + i, i == 1 ? IPAddress.Any : null, i == 1 ? 0 : null, i == 1 ? TcpState.Unknown : TcpState.Listen, r.Process.ProcessId), r.Process)).ToArray();
        CollectionIssue[] issues = [new("Tcp.State", CollectionIssueKind.InformationUnavailable, "Fixture: stato nativo 0 conservato come Unknown.")];
        return new(entries, issues, at, at, new(readings, issues, at, at), false);
    }
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var nested in Descendants(child)) yield return nested; } }
    private static bool Participates(FrameworkElement control, Visual root)
    { if (control.ActualWidth <= 0) return false; DependencyObject? current = control; while (current is not null && current != root) { if (current is UIElement e && e.Visibility != Visibility.Visible) return false; current = VisualTreeHelper.GetParent(current); } return current == root; }
    private sealed class BindingErrors : TraceListener
    { internal readonly List<string> Errors = []; public override void Write(string? message) { } public override void WriteLine(string? message) { if (!string.IsNullOrWhiteSpace(message)) Errors.Add(message); } }
    private sealed class Inert : IProcessActions, IProcessControlService, IProcessActionConfirmation
    {
        internal int Requests;
        public void Copy(string text) { Requests++; throw new InvalidOperationException("No clipboard in render."); }
        public Task OpenFolderAsync(string path, CancellationToken token) { Requests++; throw new InvalidOperationException("No Explorer in render."); }
        public Task<ProcessPreparation> PrepareAsync(ProcessSnapshot observed, ProcessControlKind kind, CancellationToken token) { Requests++; throw new InvalidOperationException("No native process control in render."); }
        public Task<bool> ConfirmAsync(ProcessActionTarget target, ProcessControlKind kind, CancellationToken token) { Requests++; throw new InvalidOperationException("No visible confirmation in render."); }
    }
    private sealed class FixtureMonitor : IPortMonitor
    {
        public event EventHandler<MonitorUpdate>? Updated;
        public long Generation => 1;
        public void Start() { } public void Refresh() { } public void Pause() { } public Task StopAsync() => Task.CompletedTask;
        internal void Emit(long sequence, PortSnapshot? snapshot, MonitorState state = MonitorState.Partial) => Updated?.Invoke(this, new(1, sequence, state, snapshot));
    }
}
