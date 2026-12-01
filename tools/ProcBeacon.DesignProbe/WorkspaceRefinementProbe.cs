using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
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
using ProcBeacon.Core.Workspaces;

// Bounded, invented UI fixtures. No collector, desktop input, network probe, task launch,
// Show/EnsureHandle, personal store, CPU benchmark or profiling loop.
internal static class WorkspaceRefinementProbe
{
    private static readonly Guid AtlasId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ApiId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    internal static void Run(string directory)
    {
        string output = Path.GetFullPath(directory);
        if (Directory.Exists(output)) throw new IOException("Use a new output directory.");
        Directory.CreateDirectory(Path.Combine(output, "previews"));
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new() { Source = new Uri("/ProcBeacon.App;component/Themes/Dark.xaml", UriKind.Relative) });
        var appearance = new AppearanceService(app.Resources, () => new(false, true));
        var results = new List<object>();
        var boards = new List<(string Name, string Caption)>();
        try
        {
            foreach (var theme in new[] { AppearanceMode.Dark, AppearanceMode.Light })
            foreach (var size in new[] { new Size(1404, 841), new Size(964, 601) })
            foreach (string state in new[] { "open", "closed", "long", "unknown" })
                Capture(theme, size, state);
            foreach (var theme in new[] { AppearanceMode.Dark, AppearanceMode.Light }) Capture(theme, new(1404, 841), "empty");
            File.WriteAllText(Path.Combine(output, "results.json"), JsonSerializer.Serialize(new
            {
                Scope = "Authentic offscreen WPF renders of invented fixtures; no desktop, native DPI or human usability test",
                AppSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(MainWindow).Assembly.Location))),
                Captures = results, Passed = true, DesktopInput = false, Profiling = false
            }, new JsonSerializerOptions { WriteIndented = true }));
            string figures = string.Join("\n", boards.Select(b => $"<figure id='{b.Name}'><img src='previews/{b.Name}.png' alt='{b.Caption}'><figcaption>{b.Caption}</figcaption></figure>"));
            File.WriteAllText(Path.Combine(output, "index.html"), "<!doctype html><html lang='it'><meta charset='utf-8'><title>ProcBeacon B3 — rifinitura WPF</title><style>body{font:15px Segoe UI,sans-serif;background:#191b1d;color:#edf0f2;max-width:1440px;margin:32px auto}img{max-width:100%;height:auto;border:1px solid #78828b}figure{margin:32px 0}figcaption{margin:8px 0}a{color:#9bc2ec}</style><h1>ProcBeacon B3 — rifinitura WPF</h1><p>18 catture WPF autentiche, fixture inventate. Nessun compositing, controllo desktop o profiling. Dimensioni client in DIP, non verifica DPI Windows.</p><p>Inspector aperto/chiuso, testo lungo, Unknown e raccolta parziale; chiaro e scuro. B4 non avviato.</p>" + figures + "</html>");
            Console.WriteLine($"Passed: {results.Count} WPF captures and layout checks; no desktop or profiling.");
        }
        finally { app.Shutdown(); }

        void Capture(AppearanceMode theme, Size size, string state)
        {
            appearance.Select(theme);
            bool empty = state == "empty", partial = state == "unknown", longText = state == "long";
            var registration = new WorkspaceRegistration(AtlasId, longText ? "Atlas Engineering — servizi locali" : "Atlas", @"C:\Fixture\Atlas",
                [new(ApiId, longText ? "API · sincronizzazione e diagnostica locale" : "API", "apps\\api")]);
            var configuration = empty ? WorkspaceConfiguration.Empty : new WorkspaceConfiguration(1, true, [registration]);
            var source = new FixtureContext(registration, longText);
            var store = new MemoryWorkspaceStore(); store.SaveAsync(configuration, default).GetAwaiter().GetResult();
            var coordinator = new WorkspaceCoordinator(source, source, source);
            var dispatcher = new WpfUiDispatcher(Dispatcher.CurrentDispatcher);
            var workspaces = new WorkspaceViewModel(coordinator, store, dispatcher, new PassiveEditor());
            var monitor = new FixtureMonitor();
            var vm = new MainViewModel(monitor, dispatcher, workspaces: workspaces);
            var window = new MainWindow(vm);
            var root = (Grid)window.Content; root.SetResourceReference(Panel.BackgroundProperty, "CanvasBrush");
            var view = (ProcBeacon.App.Views.WorkspaceView)window.FindName("WorkspaceView");
            try
            {
                vm.Start(); vm.ShowWorkspacesCommand.Execute(null);
                monitor.Emit(Snapshot(empty, partial, longText));
                Wait(() => empty ? workspaces.Catalog.Count == 0 : workspaces.Processes.Cast<WorkspaceProcessRow>().Count() == 5 && workspaces.Processes.Cast<WorkspaceProcessRow>().Any(r => r.Association.Kind == WorkspaceAssociationKind.Inferred));
                if (!empty)
                {
                    if (partial) workspaces.ShowUnknownCommand.Execute(null);
                    else workspaces.SelectedWorkspace = workspaces.Catalog.Single();
                    workspaces.SelectedProcess = workspaces.Processes.Cast<WorkspaceProcessRow>().First();
                    workspaces.DetailsExpanded = state != "closed";
                }
                Layout();
                var grid = (DataGrid)view.FindName("WorkspaceProcesses");
                var scroll = Descendants(grid).OfType<ScrollViewer>().First();
                Require(grid.EnableRowVirtualization && grid.EnableColumnVirtualization, "Main grid virtualization lost.");
                Require(grid.ActualHeight >= grid.ColumnHeaderHeight + 3 * grid.RowHeight, "Main table lost three usable rows.");
                Require(scroll.ScrollableWidth < 1, "Default workspace layout unexpectedly scrolls horizontally.");
                Require(new WindowInteropHelper(window).Handle == IntPtr.Zero, "An HWND was created.");
                foreach (var button in Descendants(root).OfType<Button>().Where(b => AutomationProperties.GetName(b) is "Workspaces" or "Ports" or "Processes" or "System"))
                    Require(button.ToolTip is not null && button.Focusable, "Compact navigation lacks a tooltip or keyboard focus.");
                if (partial)
                {
                    var selected = workspaces.SelectedProcess ?? throw new InvalidOperationException("Unknown row not selected.");
                    Require(selected.Kind == "Unknown", "Unknown attribution lost.");
                    Require(selected.EndpointHighlights.Contains("Unknown", StringComparison.Ordinal), "Unknown TCP state lost.");
                    Require(workspaces.CollectionSummary.Contains("Parziale", StringComparison.Ordinal), "Partial inventory hidden.");
                }
                // IsVisible is false for the entire unshown Window. Inspect explicit
                // ancestor visibility instead, so this offscreen check actually runs.
                foreach (var control in Descendants(view).OfType<Button>().Where(c => ParticipatesInLayout(c, root)))
                {
                    var box = control.TransformToAncestor(root).TransformBounds(new Rect(control.RenderSize));
                    Require(box.Right <= size.Width + 1 && box.Left >= -1, "A workspace command is outside the frame.");
                }
                foreach (var element in Descendants(root).OfType<UIElement>().Prepend(root)) element.InvalidateVisual();
                Layout();
                var warmup = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32); warmup.Render(root);
                Pump();
                var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(root);
                string name = $"{theme.ToString().ToLowerInvariant()}-{(int)size.Width}-{state}";
                using var file = File.Create(Path.Combine(output, "previews", name + ".png"));
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(file);
                boards.Add((name, $"{theme} · {size.Width}×{size.Height} DIP · {state} · fixture inventate"));
                results.Add(new { Name = name, Width = size.Width, Height = size.Height, State = state, Theme = theme.ToString(), GridWidth = grid.ActualWidth,
                    GridHeight = grid.ActualHeight, HorizontalScroll = scroll.ScrollableWidth, InspectorOpen = workspaces.DetailsExpanded, Compact = workspaces.IsCompact });
            }
            finally { vm.StopAsync().GetAwaiter().GetResult(); view.StopViewport(); }
            void Layout() { for (int i = 0; i < 3; i++) { root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout(); Pump(); } }
        }
    }
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Wait(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition()) { if (timer.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("Fixture projection did not settle."); Pump(); Thread.Sleep(5); }
        Pump();
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static bool ParticipatesInLayout(FrameworkElement control, Visual root)
    {
        if (control.ActualWidth <= 0) return false;
        DependencyObject? current = control;
        while (current is not null && current != root)
        {
            if (current is UIElement element && element.Visibility != Visibility.Visible) return false;
            current = VisualTreeHelper.GetParent(current);
        }
        return current == root;
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var nested in Descendants(child)) yield return nested; }
    }
    private static PortSnapshot Snapshot(bool empty, bool partial, bool longText)
    {
        var now = DateTimeOffset.UtcNow;
        var processes = empty ? [] : Enumerable.Range(1, 5).Select(i => new ProcessSnapshot(18420 + i, "node", longText ? @"C:\Fixture\Runtime\toolchain\development\node.exe" : @"C:\Fixture\Runtime\node.exe",
            (96 + i * 14) * 1024L * 1024, now.AddMinutes(-i))).ToArray();
        var entries = processes.Select((p, i) => new PortEntry(new(TransportProtocol.Tcp, IPAddress.Loopback, 5173 + i,
            partial ? IPAddress.Any : null, partial ? 0 : null, partial ? TcpState.Unknown : TcpState.Listen, p.ProcessId), p)).ToArray();
        var issues = partial ? new[] { new CollectionIssue("Tcp/IPv4.State", CollectionIssueKind.InformationUnavailable, "Fixture: stato nativo 0 non documentato, mai convertito in Listen.") } : [];
        return new(entries, issues, now, now, new ProcessInventory(processes.Select((p, i) => new ProcessReading(p, new(i == 4 ? null : 1.2 + i, "Fixture CPU macchina"))), issues, now, now), !partial);
    }
    private sealed class PassiveEditor : IWorkspaceEditor { public WorkspaceRegistration? Edit(WorkspaceRegistration? registration) => null; }
    private sealed class FixtureContext(WorkspaceRegistration registration, bool longText) : IWorkspaceContextReader, IWorkspacePathResolver, IWorkspaceIdentityVerifier
    {
        public IReadOnlyList<WorkspaceRoot> Resolve(WorkspaceConfiguration configuration, CancellationToken token) => configuration.Workspaces.Select(w => new WorkspaceRoot(w, w.Directory,
            w.Services.Select(s => new WorkspaceServiceRoot(s, w.Directory + "\\" + s.RelativeDirectory)).ToArray(), "Available")).ToArray();
        public Task<WorkspaceProcessContext> ReadAsync(ProcessSnapshot process, IReadOnlyList<WorkspaceRoot> roots, CancellationToken token) => Task.FromResult(process.ProcessId > 18423
            ? WorkspaceProcessContext.Missing(process.Identity!.Value, WorkspaceContextStatus.Unavailable, "WmiUnavailable")
            : new WorkspaceProcessContext(process.Identity!.Value, WorkspaceContextStatus.Available, "Available", "SameUtcMicrosecond",
                [new(registration.Id, ApiId, longText ? @"apps\api\services\synchronization\local-development\diagnostics\bootstrap\server-with-an-intentionally-long-entry-name.cjs" : @"apps\api\server.cjs")], DateTimeOffset.UtcNow));
        public Task<bool> VerifyAsync(ProcessIdentity identity, CancellationToken token) => Task.FromResult(false);
    }
    private sealed class FixtureMonitor : IPortMonitor
    {
        public event EventHandler<MonitorUpdate>? Updated;
        public long Generation => 1;
        public void Emit(PortSnapshot snapshot) => Updated?.Invoke(this, new(1, 1, snapshot.IsComplete ? MonitorState.Complete : MonitorState.Partial, snapshot));
        public void Start() { } public void Refresh() { } public void Pause() { } public Task StopAsync() => Task.CompletedTask;
    }
}
