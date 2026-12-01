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
using ProcBeacon.App.Views;
using ProcBeacon.Core.Actions;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Sessions;
using ProcBeacon.Core.Workspaces;

// Explicit offscreen UI fixtures only. Never Show, create an HWND, start/stop a
// real process, read personal stores, use collectors or run performance loops.
internal static class TaskSessionProbe
{
    private static readonly Guid WorkspaceId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    internal static void Run(string directory)
    {
        string output = Path.GetFullPath(directory);
        if (Directory.Exists(output)) throw new IOException("Use a new output directory.");
        Directory.CreateDirectory(Path.Combine(output, "previews"));
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new() { Source = new Uri("/ProcBeacon.App;component/Themes/Dark.xaml", UriKind.Relative) });
        var appearance = new AppearanceService(app.Resources, () => new(false, true));
        var bindings = new BindingErrors(); PresentationTraceSources.DataBindingSource.Listeners.Add(bindings);
        var results = new List<object>(); var boards = new List<(string Name, string Caption)>();
        try
        {
            foreach (var theme in new[] { AppearanceMode.Dark, AppearanceMode.Light })
            foreach (var size in new[] { new Size(1404, 841), new Size(964, 601) })
            foreach (string scene in new[] { "tasks", "sessions", "session", "output", "endpoint", "unknown", "orphan", "empty", "error", "removed", "long-output" })
                Capture(theme, size, scene);
            Require(bindings.Errors.Count == 0, string.Join(Environment.NewLine, bindings.Errors));
            File.WriteAllText(Path.Combine(output, "results.json"), JsonSerializer.Serialize(new
            {
                AppSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(MainWindow).Assembly.Location))),
                Scope = "44 authentic offscreen WPF fixture scenes; no desktop input, HWND, native DPI validation, personal stores or profiling",
                Passed = true, DesktopInput = false, Profiling = false, BindingErrors = bindings.Errors, Captures = results
            }, new JsonSerializerOptions { WriteIndented = true }));
            string figures = string.Join("\n", boards.Select(b => $"<figure id='{b.Name}'><a href='previews/{b.Name}.png'><img src='previews/{b.Name}.png' alt='{b.Caption}'></a><figcaption>{b.Caption}</figcaption></figure>"));
            File.WriteAllText(Path.Combine(output, "index.html"), "<!doctype html><html lang='it'><meta charset='utf-8'><title>ProcBeacon B4 — Task e Sessioni</title><style>body{font:15px Segoe UI,sans-serif;background:#191b1d;color:#edf0f2;max-width:1440px;margin:32px auto}img{max-width:100%;border:1px solid #78828b}figure{margin:32px 0}a{color:#9bc2ec}</style><h1>ProcBeacon B4 — WPF autentica</h1><p>44 catture con fixture inventate. Dark/Light, largo/compatto, task/sessioni/output/endpoint, Unknown, orfani, vuoto, errore, definizione rimossa e testi lunghi. Nessun ritocco, controllo desktop o profiling. DIP client, non prove DPI Windows. B5 non avviato.</p><p><a href='results.json'>Risultati e provenienza</a></p>" + figures + "</html>");
            Console.WriteLine($"Passed {results.Count} B4 WPF scenes; no native action or desktop input.");
        }
        finally { PresentationTraceSources.DataBindingSource.Listeners.Remove(bindings); app.Shutdown(); }

        void Capture(AppearanceMode theme, Size size, string scene)
        {
            appearance.Select(theme);
            bool empty = scene == "empty", orphan = scene == "orphan", removed = scene == "removed", longText = scene == "long-output", error = scene == "error";
            var workspace = new WorkspaceRegistration(WorkspaceId, longText ? "Atlas Engineering — strumenti locali" : "Atlas", @"C:\Fixture\Atlas", []);
            var definition = new DevelopmentTask(Guid.Parse("22222222-2222-2222-2222-222222222222"), WorkspaceId,
                longText ? "Sincronizzazione incrementale e diagnostica del servizio locale" : "Web development", @"C:\Fixture\Runtime\node.exe", [@"apps\web\server.cjs", "--port", "5173"], @"C:\Fixture\Atlas");
            var other = definition with { Id = Guid.Parse("33333333-3333-3333-3333-333333333333"), Name = "API development" };
            var registry = new MemoryTaskRegistryStore(); registry.SaveAsync(new(1, empty ? [] : removed ? [other] : [definition, other]), default).GetAwaiter().GetResult();
            var service = new FixtureService(); var now = DateTimeOffset.UtcNow; var identity = new ProcessIdentity(18421, now.AddMinutes(-5));
            if (!empty)
            {
                service.Rows.Add(new(Guid.Parse("44444444-4444-4444-4444-444444444444"), definition, ManagedSessionState.Running, identity, now.AddMinutes(-5), now.AddMinutes(-5), null, null, true, "Identità nativa della sola radice; Running non attesta disponibilità HTTP."));
                service.Rows.Add(new(Guid.Parse("55555555-5555-5555-5555-555555555555"), definition, ManagedSessionState.Exited, new(18200, now.AddMinutes(-20)), now.AddMinutes(-20), now.AddMinutes(-20), now.AddMinutes(-10), 0, false, "Uscita della radice osservata; output incompleto dopo il drenaggio."));
                service.Rows.Add(new(Guid.Parse("66666666-6666-6666-6666-666666666666"), other, ManagedSessionState.Unknown, null, now.AddMinutes(-2), null, null, null, true, "Identità non verificabile: nessun target acquisito, nessun successo inventato."));
                service.Rows.Add(new(Guid.Parse("77777777-7777-7777-7777-777777777777"), other, ManagedSessionState.Failed, null, now.AddMinutes(-1), null, now.AddMinutes(-1), null, false, "Avvio non riuscito prima di acquisire il processo creato."));
                foreach (var session in service.Rows)
                {
                    var buffer = new TaskOutputBuffer();
                    for (int i = 0; i < 80; i++) buffer.Append(i % 3 == 0 ? TaskOutputStream.Stderr : TaskOutputStream.Stdout, $"Fixture {i:D3} · {session.Definition.Name} · elaborazione locale completata", i == 4, i == 5);
                    buffer.MarkIncomplete(); service.Buffers[session.SessionId] = buffer;
                }
            }
            var dispatcher = new WpfUiDispatcher(Dispatcher.CurrentDispatcher); var consent = new InertConsent();
            var tasks = new WorkspaceSessionsViewModel(service, error ? new UnreadableRegistry() : registry, dispatcher, new InertEditor(), consent: consent, forceConsent: consent);
            var provider = new DisabledWorkspaceProvider(); var store = new MemoryWorkspaceStore(); store.SaveAsync(new(1, false, orphan ? [] : [workspace]), default).GetAwaiter().GetResult();
            var workspaces = new WorkspaceViewModel(new(provider, provider, provider), store, dispatcher, sessions: tasks);
            var monitor = new FixtureMonitor(); var main = new MainViewModel(monitor, dispatcher, workspaces: workspaces); var window = new MainWindow(main);
            var root = (Grid)window.Content; root.SetResourceReference(Panel.BackgroundProperty, "CanvasBrush");
            var view = (WorkspaceView)window.FindName("WorkspaceView");
            try
            {
                main.Start(); workspaces.StartAsync().GetAwaiter().GetResult(); main.ShowWorkspacesCommand.Execute(null);
                monitor.Emit(Snapshot(identity, now)); Pump();
                bool taskView = scene is "tasks" or "orphan" or "empty";
                workspaces.SelectedTab = taskView ? 1 : 2;
                if (taskView) tasks.SelectedTask = tasks.ConfiguredTasks.FirstOrDefault();
                else tasks.SelectedSessionRow = tasks.SessionRows.FirstOrDefault(r => scene == "unknown" ? r.State == "Unknown" : r.Snapshot.Definition.Id == definition.Id);
                tasks.TaskInspectorExpanded = taskView && !empty; tasks.InspectorExpanded = !taskView && scene != "sessions";
                tasks.InspectorTab = scene.Contains("output", StringComparison.Ordinal) ? 1 : scene == "endpoint" ? 2 : 0;
                Layout();
                var grid = taskView ? (DataGrid)((WorkspaceTasksView)view.FindName("TasksView")).FindName("TasksGrid") : (DataGrid)((WorkspaceSessionsView)view.FindName("SessionsView")).FindName("SessionsGrid");
                var scroll = Descendants(grid).OfType<ScrollViewer>().First();
                Require(grid.EnableRowVirtualization && grid.EnableColumnVirtualization, "Table virtualization lost.");
                Require(grid.ActualHeight >= grid.ColumnHeaderHeight + 3 * grid.RowHeight, $"Main table too short in {scene} at {size}: {grid.ActualHeight}");
                if (!tasks.IsOutputTab) Require(scroll.ScrollableWidth < 1, $"Unexpected table overflow in {scene} at {size}.");
                double? outputHeight = null;
                if (tasks.IsOutputTab)
                {
                    var outputBox = (TextBox)((WorkspaceSessionsView)view.FindName("SessionsView")).FindName("OutputBox");
                    outputHeight = outputBox.ActualHeight; Require(outputHeight >= 48, $"Unreadable output in {scene} at {size}: {outputHeight}");
                    Require(outputBox.Text.Contains("Fixture", StringComparison.Ordinal), "Fixture output did not bind.");
                }
                if (orphan) Require(!tasks.StartCommand.CanExecute(null) && tasks.StartAvailability.Contains("non disponibile", StringComparison.Ordinal), "Orphan start became available.");
                if (error) Require(tasks.SessionConfigurationStatus.Contains("non verificato", StringComparison.Ordinal) && !tasks.StartCommand.CanExecute(null), "Unreadable registry was presented as a removed definition.");
                if (removed) Require(tasks.SelectedSessionRow?.Configured == false && tasks.SessionRows.Count == 4, "Removed definition hid a retained session.");
                if (scene == "unknown") Require(tasks.SelectedSessionRow?.State == "Unknown" && !tasks.ForceCommand.CanExecute(null), "Unknown gained an action target.");
                if (scene == "endpoint")
                {
                    Require(tasks.Endpoints.Any(e => e.StateText.Contains("Unknown", StringComparison.Ordinal)) && tasks.EndpointSummary.Contains("parziali", StringComparison.Ordinal), "Unknown/partial endpoint lost.");
                    var endpoints = (DataGrid)((WorkspaceSessionsView)view.FindName("SessionsView")).FindName("SessionEndpoints");
                    Require(endpoints.ActualHeight >= endpoints.ColumnHeaderHeight + endpoints.RowHeight, $"Clipped endpoint row at {size}: {endpoints.ActualHeight}");
                }
                Require(new WindowInteropHelper(window).Handle == IntPtr.Zero, "Unexpected HWND.");
                foreach (var button in Descendants(root).OfType<Button>().Where(b => Participates(b, root)))
                {
                    var box = button.TransformToAncestor(root).TransformBounds(new Rect(button.RenderSize));
                    Require(box.Right <= size.Width + 1 && box.Left >= -1, $"Command outside frame: {button.Content}, {box}, {scene}");
                }
                foreach (var element in Descendants(root).OfType<UIElement>().Prepend(root)) element.InvalidateVisual();
                Layout(); var warmup = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32); warmup.Render(root); Pump();
                var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(root);
                string name = $"{theme.ToString().ToLowerInvariant()}-{(int)size.Width}-{scene}";
                using var file = File.Create(Path.Combine(output, "previews", name + ".png")); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(file);
                boards.Add((name, $"{theme} · {size.Width}×{size.Height} DIP · {scene} · fixture inventate"));
                results.Add(new { Name = name, Theme = theme.ToString(), Width = size.Width, Height = size.Height, Scene = scene, GridHeight = grid.ActualHeight, GridWidth = grid.ActualWidth, HorizontalScroll = scroll.ScrollableWidth, OutputHeight = outputHeight, SelectedSession = tasks.SelectedSession?.SessionId });
                Require(service.Requests == 0, "A fixture attempted a native action.");
            }
            finally { service.Rows.Clear(); main.StopAsync().GetAwaiter().GetResult(); view.StopViewport(); }
            void Layout() { for (int i = 0; i < 3; i++) { root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout(); Pump(); } }
        }
    }
    private static PortSnapshot Snapshot(ProcessIdentity identity, DateTimeOffset now)
    {
        var process = new ProcessSnapshot(identity.ProcessId, "node", @"C:\Fixture\Runtime\node.exe", 110 * 1024L * 1024, identity.CreatedAt);
        var issue = new CollectionIssue("Tcp/IPv4.State", CollectionIssueKind.InformationUnavailable, "Fixture: native TCP 0 preserved as Unknown.");
        return new([new(new(TransportProtocol.Tcp, IPAddress.Loopback, 5173, IPAddress.Any, 0, TcpState.Unknown, identity.ProcessId), process)], [issue], now, now,
            new ProcessInventory([new(process, new(1.2, "Fixture"))], [issue], now, now), false);
    }
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static bool Participates(FrameworkElement control, Visual root)
    {
        if (control.ActualWidth <= 0) return false; DependencyObject? current = control;
        while (current is not null && current != root) { if (current is UIElement element && element.Visibility != Visibility.Visible) return false; current = VisualTreeHelper.GetParent(current); }
        return current == root;
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var nested in Descendants(child)) yield return nested; } }
    private sealed class BindingErrors : TraceListener
    {
        internal readonly List<string> Errors = [];
        public override void Write(string? message) { }
        public override void WriteLine(string? message) { if (!string.IsNullOrWhiteSpace(message)) Errors.Add(message); }
    }
    private sealed class UnreadableRegistry : ITaskRegistryStore
    {
        public Task<TaskRegistryLoad> LoadAsync(CancellationToken token) => Task.FromResult(new TaskRegistryLoad(TaskRegistry.Empty, false, "Registro task non disponibile · sola lettura, nessuna sovrascrittura."));
        public Task SaveAsync(TaskRegistry registry, CancellationToken token) => throw new InvalidOperationException("Fixture cannot write.");
    }
    private sealed class InertConsent : ITaskLaunchConfirmation, IProcessActionConfirmation
    {
        public Task<bool> ConfirmAsync(DevelopmentTask task, CancellationToken token) => throw new InvalidOperationException("No native action in render fixtures.");
        public Task<bool> ConfirmAsync(ProcessActionTarget target, ProcessControlKind kind, CancellationToken token) => throw new InvalidOperationException("No native action in render fixtures.");
    }
    private sealed class InertEditor : ITaskDefinitionEditor
    {
        public DevelopmentTask? Edit(DevelopmentTask? task, IReadOnlyList<WorkspaceRegistration> workspaces, Guid? selectedWorkspace) => throw new InvalidOperationException("Render does not edit definitions.");
    }
    private sealed class FixtureService : IManagedTaskService
    {
        internal readonly List<ManagedSessionSnapshot> Rows = [];
        internal readonly Dictionary<Guid, TaskOutputBuffer> Buffers = [];
        internal int Requests;
        public event EventHandler? Changed { add { } remove { } }
        public IReadOnlyList<ManagedSessionSnapshot> Snapshot() => Rows.ToArray();
        public TaskOutputSnapshot Output(Guid id) => Buffers.TryGetValue(id, out var buffer) ? buffer.Snapshot() : new([], 0, 0, false);
        public void ClearOutput(Guid id) => throw new InvalidOperationException("Render does not invoke actions.");
        public Task<TaskLaunchResult> StartAsync(DevelopmentTask task, bool confirmed, CancellationToken token) { Requests++; throw new InvalidOperationException("No process launch."); }
        public Task<ProcessControlResult> ForceTerminateAsync(ManagedTarget target, bool confirmed, CancellationToken token) { Requests++; throw new InvalidOperationException("No process control."); }
        public bool TryBeginClose() => !Rows.Any(r => r.Active);
        public Task CloseAsync() => Task.CompletedTask;
    }
    private sealed class FixtureMonitor : IPortMonitor
    {
        public event EventHandler<MonitorUpdate>? Updated;
        public long Generation => 1;
        public void Emit(PortSnapshot snapshot) => Updated?.Invoke(this, new(1, 1, MonitorState.Partial, snapshot));
        public void Start() { } public void Refresh() { } public void Pause() { } public Task StopAsync() => Task.CompletedTask;
    }
}
