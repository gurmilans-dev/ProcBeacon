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
using ProcBeacon.Core.Diagnostics;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Sessions;
using ProcBeacon.Core.Workspaces;

// Cross-area fixture renderer only. No HWND, App startup, OS collection or actions.
internal static class ParityProbe
{
    internal static void Run(string directory, bool finalValidation = false, bool packaged = false, bool includeForms = false)
    {
        string output = Path.GetFullPath(directory); if (Directory.Exists(output)) throw new IOException("Use a fresh output directory.");
        Directory.CreateDirectory(Path.Combine(output, "previews"));
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new() { Source = new Uri("/ProcBeacon.App;component/Themes/Dark.xaml", UriKind.Relative) });
        var appearance = new AppearanceService(app.Resources, () => new(false, true)); var errors = new BindingErrors(); PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
        var captures = new List<object>(); var boards = new List<string>();
        try
        {
            foreach (var theme in new[] { AppearanceMode.Dark, AppearanceMode.Light })
            foreach (var size in new[] { new Size(1404, 841), new Size(964, 601) })
            foreach (string scene in new[] { "workspaces", "workspace-evidence", "unknown", "tasks", "output", "session-endpoints", "ports", "timeline", "probe", "processes", "runtime", "runtime-hint", "cpu", "memory", "search" }.Concat(finalValidation ? new[] { "empty-workspaces", "empty-ports", "previous-error", "long-context", "disk", "network", "search-empty" } : [])) Capture(theme, size, scene);
            if (finalValidation)
                foreach (var theme in new[] { AppearanceMode.Dark, AppearanceMode.Light })
                foreach (bool acknowledged in new[] { false, true }) Dialog(theme, acknowledged);
            if (includeForms)
                foreach (var theme in new[] { AppearanceMode.Dark, AppearanceMode.Light }) Forms(theme);
            Require(errors.Errors.Count == 0, string.Join(Environment.NewLine, errors.Errors));
            string checkpoint = includeForms ? "Revisione UX" : packaged ? "Phase 7" : finalValidation ? "B10" : "B9";
            bool localRuntime = string.Equals(Path.GetDirectoryName(typeof(object).Assembly.Location),
                Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase);
            if (packaged) Require(localRuntime, "The probe did not load the bundled .NET runtime.");
            File.WriteAllText(Path.Combine(output, "results.json"), JsonSerializer.Serialize(new { Checkpoint = checkpoint, AppSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(MainWindow).Assembly.Location))), Runtime = Environment.Version.ToString(), LocalRuntime = localRuntime, Passed = true, DesktopInput = false, Profiling = false, BindingErrors = errors.Errors, Captures = captures, Scope = "Authentic WPF scenes with invented snapshots, P0 claims and managed session/output. No HWND, desktop input, native actions, collectors or profiling. Not native DPI/accessibility/desktop validation." }, new JsonSerializerOptions { WriteIndented = true }));
            File.WriteAllText(Path.Combine(output, "index.html"), $"<!doctype html><html lang='it'><meta charset='utf-8'><title>ProcBeacon {checkpoint} — quattro aree</title><style>body{{font:15px Segoe UI,sans-serif;background:#191b1d;color:#edf0f2;max-width:1440px;margin:32px auto}}img{{max-width:100%;border:1px solid #78828b}}a{{color:#9bc2ec}}figure{{margin:32px 0}}</style><h1>{checkpoint} — validazione delle quattro aree</h1><p>{captures.Count} render WPF autentici: dati, contesti P0, sessione e output inventati. Nessun input, HWND, raccolta reale, avvio/terminazione o profiling. 96 dpi software, non prove DPI Windows. Approvazione UX e release pubblica non certificate.</p><p><a href='results.json'>Risultati e provenienza</a></p>" + string.Join("\n", boards) + "</html>");
            Console.WriteLine($"Passed {captures.Count} {checkpoint} scenes; zero binding errors, HWND, polls or native actions.");
        }
        finally { PresentationTraceSources.DataBindingSource.Listeners.Remove(errors); app.Shutdown(); }

        void Capture(AppearanceMode theme, Size size, string scene)
        {
            appearance.Select(theme); var monitor = new Monitor(); var inert = new Inert(); var contexts = new Contexts();
            bool longContext = scene == "long-context";
            var config = new WorkspaceConfiguration(1, true, [new(Atlas, longContext ? "Atlas — piattaforma di sviluppo e integrazione dei servizi locali" : "Atlas", @"C:\Fixture\Atlas", [new(Api, longContext ? "API — servizio di elaborazione con nome esteso" : "API", @"apps\api")]), new(Notes, "Notes", @"C:\Fixture\Notes", [])]);
            if (scene == "empty-workspaces") config = new(1, false, []);
            var store = new MemoryWorkspaceStore(); store.SaveAsync(config, default).GetAwaiter().GetResult();
            var registry = new MemoryTaskRegistryStore(); var task = new DevelopmentTask(Guid.NewGuid(), Atlas, "API development", @"C:\Fixture\Runtime\node.exe", ["apps/api/server.cjs"], @"C:\Fixture\Atlas"); registry.SaveAsync(new(1, [task]), default).GetAwaiter().GetResult();
            var at = DateTimeOffset.UtcNow; var tasks = new Sessions(); var identity = new ProcessIdentity(5173, at.AddMinutes(-10));
            tasks.Rows.Add(new(Guid.NewGuid(), task, ManagedSessionState.Running, identity, identity.CreatedAt, identity.CreatedAt, null, null, true, "Fixture Managed: sola radice, nessuna garanzia sui figli o sulla disponibilità HTTP."));
            if (scene == "empty-workspaces") tasks.Rows.Clear();
            for (int i = 0; i < 35; i++) tasks.Buffer.Append(i % 4 == 0 ? TaskOutputStream.Stderr : TaskOutputStream.Stdout, $"Fixture API {i:D2}: elaborazione locale; nessun comando eseguito.");
            var dispatcher = new WpfUiDispatcher(Dispatcher.CurrentDispatcher);
            var sessions = new WorkspaceSessionsViewModel(tasks, registry, dispatcher, inert, consent: inert, forceConsent: inert);
            var workspace = new WorkspaceViewModel(new(contexts, contexts, contexts), store, dispatcher, inert, sessions);
            var vm = new MainViewModel(monitor, dispatcher, inert, inert, inert, workspace, inert); var window = new MainWindow(vm);
            var root = (Grid)window.Content; root.SetResourceReference(Panel.BackgroundProperty, "CanvasBrush"); var sampler = new SystemPerformanceSampler();
            try
            {
                vm.Start(); workspace.StartAsync().GetAwaiter().GetResult(); monitor.Emit(1, SceneSnapshot(at.AddSeconds(-2), 1));
                Wait(() => scene == "empty-workspaces" ? workspace.Catalog.Count == 0 : vm.Processes.ObservedProcesses.Count == 5 && vm.Processes.ObservedProcesses[0].Workspace == config.Workspaces[0].Name);
                monitor.Emit(2, SceneSnapshot(at, 2));
                workspace.SelectedWorkspace = workspace.Catalog.SingleOrDefault(w => w.Id == Atlas); vm.ShowWorkspacesCommand.Execute(null); workspace.DetailsExpanded = false; Layout();
                if (scene == "workspace-evidence") { workspace.SelectedServiceFilter = Api; workspace.SelectedProcess = workspace.Processes.Cast<WorkspaceProcessRow>().First(); workspace.DetailsExpanded = true; }
                if (scene == "unknown") { workspace.ShowUnknownCommand.Execute(null); workspace.SelectedProcess = workspace.Processes.Cast<WorkspaceProcessRow>().Last(); workspace.DetailsExpanded = true; }
                if (scene is "tasks" or "output" or "session-endpoints")
                {
                    workspace.SelectedTab = scene == "tasks" ? 1 : 2; sessions.SelectedTask = sessions.Tasks.First(); sessions.SelectedSession = tasks.Rows[0]; sessions.InspectorExpanded = scene != "tasks";
                    sessions.InspectorTab = scene == "output" ? 1 : 2;
                }
                if (scene is "ports" or "timeline" or "probe")
                {
                    vm.ShowPortsCommand.Execute(null); Layout(); vm.PortDiagnostics.Query = "5173"; Layout();
                    vm.SelectedRow = vm.Ports.Cast<PortRowViewModel>().First(r => r.LocalPort == 5173 && r.Endpoint.Protocol == TransportProtocol.Tcp); vm.PortsInspectorOpen = true;
                    vm.PortsInspectorTab = scene == "timeline" ? 1 : scene == "probe" ? 2 : 0;
                    if (scene == "probe") vm.PortDiagnostics.UseSelectedProbeCommand.Execute(null);
                }
                if (scene is "processes" or "runtime" or "runtime-hint")
                {
                    vm.ShowProcessesCommand.Execute(null); vm.Processes.RuntimeFilter = "Node.js";
                    vm.Processes.SelectedRow = scene == "processes" ? null : vm.Processes.ObservedProcesses.First(r => r.ProcessId == (scene == "runtime-hint" ? 18005 : 5173));
                    vm.Processes.DetailsExpanded = scene != "processes"; vm.Processes.InspectorTab = 0; Layout();
                    var view = (ProcessManagerView)window.FindName("ProcessView");
                    foreach (var expander in Descendants(view).OfType<Expander>().Where(e => e.Header as string == "Runtime: regola e limiti")) expander.IsExpanded = true;
                    if (scene != "processes") { Layout(); ((ScrollViewer)((TabControl)view.FindName("ProcessTabs")).SelectedContent).ScrollToEnd(); }
                }
                if (scene is "cpu" or "memory") { vm.ShowPerformanceCommand.Execute(null); vm.Performance.SelectedResource = scene == "cpu" ? 0 : 1; }
                if (scene == "search") { vm.GlobalSearch.Open(); Wait(() => !vm.GlobalSearch.IsSearching); vm.GlobalSearch.Selected = vm.GlobalSearch.Results.Single(r => r.Target.LocalPort == 5173); }
                if (scene == "empty-workspaces")
                {
                    Require(workspace.Catalog.Count == 0 && workspace.Processes.IsEmpty, "Empty workspace still has registrations/rows.");
                }
                if (scene == "empty-ports") { vm.ShowPortsCommand.Execute(null); vm.SearchText = "fixture-no-matching-endpoint"; Require(vm.IsEmpty, "Empty endpoint filter still has rows."); }
                if (scene == "previous-error")
                {
                    vm.ShowPortsCommand.Execute(null); vm.PortDiagnostics.Query = "5173"; vm.PortsInspectorOpen = true; vm.PortsInspectorTab = 0;
                    string previousTime = vm.LastUpdatedText;
                    monitor.Emit(3, new([], [new("Fixture.Network", CollectionIssueKind.NativeError, "Fixture: lettura non riuscita; conservare le osservazioni precedenti.")], at.AddSeconds(2), at.AddSeconds(2), endpointsComplete: false, networkError: "Fixture rete non disponibile"));
                    Require(vm.HasError && vm.LastUpdatedText == previousTime && vm.Ports.Cast<PortRowViewModel>().Any(r => r.StateText == "Unknown") && vm.PortDiagnostics.Summary.Contains("precedenti", StringComparison.Ordinal), "Error/previous/Unknown semantics lost.");
                }
                if (longContext) { vm.ShowProcessesCommand.Execute(null); vm.Processes.SelectedRow = vm.Processes.ObservedProcesses.First(r => r.ProcessId == 5173); vm.Processes.DetailsExpanded = true; vm.Processes.InspectorTab = 0; }
                if (scene is "disk" or "network") { vm.ShowPerformanceCommand.Execute(null); vm.Performance.SelectedResource = scene == "disk" ? 2 : 3; }
                if (scene == "search-empty") { vm.GlobalSearch.Open(); vm.GlobalSearch.Query = "fixture-no-matching-result"; Wait(() => !vm.GlobalSearch.IsSearching); Require(vm.GlobalSearch.Results.Count == 0, "Empty search still has results."); }
                Layout(); Require(new WindowInteropHelper(window).Handle == IntPtr.Zero, "Unexpected HWND.");
                if (packaged) Require(window.Icon is BitmapSource { PixelWidth: > 0 }, "Window icon could not be loaded.");
                Require(window.FindName("OverviewView") is null && window.FindName("DeveloperToolsView") is null && typeof(MainWindow).Assembly.GetType("ProcBeacon.App.Views.OverviewView") is null, "Legacy container remains.");
                Require(monitor.Refreshes == 0 && inert.Requests == 0 && tasks.Requests == 0, "Unexpected poll or native action.");
                if (scene == "runtime-hint") Require(vm.Processes.SelectedRow?.RuntimeConfidence == "Indizio" && vm.Processes.SelectedRow.Identity is null, "Missing metadata became proof.");
                if (scene == "output") Require(sessions.OutputText.Contains("Fixture API", StringComparison.Ordinal) && sessions.IsOutputTab, "Session output missing.");
                if (scene == "ports") Require(vm.PortDiagnostics.Endpoints.Count == 2 && vm.SelectedRow?.StateText == "Unknown", $"Local multiplicity/Unknown lost: {vm.PortDiagnostics.Endpoints.Count}, selection {vm.SelectedRow?.StateText ?? "null"}, lookup {vm.PortDiagnostics.Query}");
                if (scene == "search")
                {
                    Require(vm.GlobalSearch.Results.Count(r => r.Target.Kind == SearchTargetKind.LocalPort) == 8 && vm.GlobalSearch.Results.Any(r => r.Detail.Contains("Vite", StringComparison.Ordinal)), "Developer port hints missing.");
                    var palette = (SearchPaletteView)window.FindName("GlobalPalette"); var results = (ListBox)palette.FindName("SearchResults");
                    Require(results.ItemContainerGenerator.ContainerFromItem(vm.GlobalSearch.Selected) is ListBoxItem, "Selected destination not realized.");
                    var row = (ListBoxItem)results.ItemContainerGenerator.ContainerFromItem(vm.GlobalSearch.Selected);
                    var bounds = row.TransformToAncestor(results).TransformBounds(new Rect(row.RenderSize));
                    Require(bounds.Top >= -1 && bounds.Bottom <= results.ActualHeight + 1, "Selected destination outside viewport.");
                }
                var area = (FrameworkElement)window.FindName(vm.IsPortsActive ? "PortContent" : vm.IsProcessesActive ? "ProcessView" : vm.IsPerformanceActive ? "PerformanceView" : "WorkspaceView");
                Require(area.ActualWidth >= 500 && area.ActualHeight >= 400, "Area outside usable layout.");
                foreach (var element in Descendants(root).OfType<UIElement>().Prepend(root)) element.InvalidateVisual(); root.UpdateLayout(); Pump();
                var warmup = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32); warmup.Render(root); Pump();
                var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(root); string name = $"{theme.ToString().ToLowerInvariant()}-{(int)size.Width}-{scene}";
                using (var file = File.Create(Path.Combine(output, "previews", name + ".png"))) { var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(file); }
                captures.Add(new { Name = name, Scene = scene, Theme = theme.ToString(), Width = size.Width, Height = size.Height, Area = vm.AreaTitle, SelectedProcess = vm.Processes.SelectedRow?.ProcessId, WorkspaceInspector = workspace.DetailsExpanded, PaletteOpen = vm.GlobalSearch.IsOpen });
                boards.Add($"<figure><a href='previews/{name}.png'><img src='previews/{name}.png' alt='{name}, fixture inventate'></a><figcaption>{theme} · {size.Width}×{size.Height} DIP · {scene}</figcaption></figure>");
            }
            catch (TimeoutException error) { throw new InvalidOperationException(string.Join("\n", vm.Processes.ObservedProcesses.Select(r => r.ProcessId + ": " + r.ContextDetails)) + "\n" + workspace.Status, error); }
            finally { tasks.Rows.Clear(); vm.StopAsync().GetAwaiter().GetResult(); ((PortsView)window.FindName("PortContent")).StopViewport(); ((ProcessManagerView)window.FindName("ProcessView")).StopViewport(); ((WorkspaceView)window.FindName("WorkspaceView")).StopViewport(); window.Close(); Pump(); }
            void Layout() { for (int i = 0; i < 3; i++) { root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout(); Pump(); } }
            PortSnapshot SceneSnapshot(DateTimeOffset time, int second) => scene == "empty-workspaces" ? new([], [], time, time, new([], [], time, time)) : Snapshot(time, identity, sampler, second, finalValidation, longContext);
        }

        void Dialog(AppearanceMode theme, bool acknowledged)
        {
            appearance.Select(theme);
            var target = new ProcessActionTarget(new(123456, DateTimeOffset.UtcNow.AddHours(-1)), "Fixture worker · target congelato", @"C:\Fixture\" + new string('x', 130) + @"\worker.exe");
            var dialog = new ProcessConfirmationWindow(target); var content = (Grid)dialog.Content; dialog.Content = null;
            var root = new Grid(); root.SetResourceReference(Panel.BackgroundProperty, "CanvasBrush"); dialog.Content = root; root.Children.Add(content);
            var size = new Size(504, 401); ((CheckBox)dialog.FindName("Acknowledgement")).IsChecked = acknowledged;
            root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout(); Pump();
            var submit = Descendants(root).OfType<Button>().Single(b => b.Content as string == "Termina forzatamente");
            Require(submit.IsEnabled == acknowledged && !submit.IsDefault && ((Button)dialog.FindName("CancelButton")).IsCancel, "Risk/default/cancel gate changed.");
            Require(ReferenceEquals(target, dialog.DataContext) && new WindowInteropHelper(dialog).Handle == IntPtr.Zero, "Dialog target changed or HWND created.");
            var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(root);
            string name = $"{theme.ToString().ToLowerInvariant()}-risk-{(acknowledged ? "acknowledged" : "blocked")}";
            using (var file = File.Create(Path.Combine(output, "previews", name + ".png"))) { var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(file); }
            captures.Add(new { Name = name, Scene = "risk-dialog", Theme = theme.ToString(), Width = size.Width, Height = size.Height, Acknowledged = acknowledged, SubmitEnabled = submit.IsEnabled });
            boards.Add($"<figure><a href='previews/{name}.png'><img src='previews/{name}.png' alt='{name}, target inventato'></a><figcaption>{theme} · dialogo autentico, nessuna azione eseguita · consenso {acknowledged}</figcaption></figure>");
            dialog.Close(); Pump();
        }

        void Forms(AppearanceMode theme)
        {
            appearance.Select(theme);
            var workspace = new WorkspaceRegistration(Atlas, "Atlas", @"C:\Fixture\Atlas", [new(Api, "API", @"apps\api")]);
            var task = new DevelopmentTask(Guid.NewGuid(), Atlas, "API development", @"C:\Fixture\Runtime\node.exe",
                ["apps/api/server.cjs"], workspace.Directory);
            var registration = new WorkspaceRegistrationWindow(workspace);
            ((TextBox)registration.FindName("ServiceDefinitions")).Text = "API";
            RenderForm(registration, "workspace-registration", new(544, 362), root => CheckFeedback(root, "Salva registrazione", "ValidationMessage"));
            var editor = new TaskDefinitionWindow(task, [workspace], Atlas);
            ((TextBox)editor.FindName("ArgumentsField")).Text = "JSON non valido";
            RenderForm(editor, "task-definition", new(634, 442), root => CheckFeedback(root, "Salva configurazione", "ErrorText"));
            var launch = new TaskLaunchWindow(task);
            RenderForm(launch, "task-launch", new(604, 402), root =>
                Require(!Descendants(root).OfType<Button>().Single(b => b.Content as string == "Avvia task").IsEnabled,
                    "Task launch enabled before consent."));
            RenderForm(new AppearanceWindow(appearance), "appearance", new(364, 262));

            void CheckFeedback(Grid root, string action, string feedback)
            {
                var button = Descendants(root).OfType<Button>().Single(b => b.Content as string == action);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                root.UpdateLayout();
                var message = Descendants(root).OfType<TextBlock>().Single(text => text.Name == feedback);
                Require(message.ActualHeight > 0 && message.Text.Length > 0 &&
                    message.TranslatePoint(new(0, message.ActualHeight), root).Y <= button.TranslatePoint(new(0, 0), root).Y,
                    "Validation feedback is hidden or overlaps the action.");
            }

            void RenderForm(Window dialog, string scene, Size size, Action<Grid>? verify = null)
            {
                try
                {
                    var content = (Grid)dialog.Content;
                    dialog.Content = null;
                    var root = new Grid();
                    root.SetResourceReference(Panel.BackgroundProperty, "CanvasBrush");
                    dialog.Content = root;
                    root.Children.Add(content);
                    root.Measure(size);
                    root.Arrange(new Rect(size));
                    root.UpdateLayout();
                    Pump();
                    verify?.Invoke(root);
                    Require(new WindowInteropHelper(dialog).Handle == IntPtr.Zero, "Unexpected form HWND.");
                    var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    string name = $"{theme.ToString().ToLowerInvariant()}-{scene}";
                    using (var stream = File.Create(Path.Combine(output, "previews", name + ".png")))
                    {
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        encoder.Save(stream);
                    }
                    captures.Add(new { Name = name, Scene = scene, Theme = theme.ToString(), Width = size.Width, Height = size.Height });
                    boards.Add($"<figure><a href='previews/{name}.png'><img src='previews/{name}.png' alt='{scene}'></a><figcaption>{theme} · {scene}</figcaption></figure>");
                }
                finally { dialog.Close(); Pump(); }
            }
        }
    }
    private static readonly Guid Atlas = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), Api = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"), Notes = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static PortSnapshot Snapshot(DateTimeOffset at, ProcessIdentity identity, SystemPerformanceSampler sampler, int second, bool finalValidation = false, bool longContext = false)
    {
        int[] pids = [5173, 18002, 18003, 18004, 18005];
        string executable = longContext ? @"C:\Fixture\Runtime\" + string.Join("\\", Enumerable.Repeat("Percorso-di-sviluppo-con-nome-esteso", 4)) + @"\node.exe" : @"C:\Fixture\Runtime\node.exe";
        var readings = pids.Select((pid, i) => new ProcessReading(new(pid, "node", i == 4 ? null : executable, i == 4 ? null : (long)(120 + i * 25) << 20, i == 4 ? null : identity.CreatedAt), new(i == 4 ? null : 2.4 + i, "Fixture CPU macchina, non un core"))).ToArray();
        var entries = readings.Take(4).Select((r, i) => new PortEntry(new(TransportProtocol.Tcp, IPAddress.Loopback, i == 0 ? 5173 : 8000 + i, IPAddress.Any, 0, i == 0 ? TcpState.Unknown : TcpState.Listen, r.Process.ProcessId), r.Process)).Append(new(new(TransportProtocol.Udp, IPAddress.IPv6Loopback, 5173, null, null, null, 18002), readings[1].Process));
        CollectionIssue[] issues = [new("Tcp.State", CollectionIssueKind.InformationUnavailable, "Fixture: stato nativo 0 conservato come Unknown.")];
        long stamp = second * (long)Stopwatch.Frequency;
        DiskActivity[] disks = [new("_Total", MetricReading.Known(1048576, "Fixture byte/s"), MetricReading.Known(524288, "Fixture byte/s"), MetricReading.Missing(MetricStatus.Unsupported, "Attività aggregata non supportata"))];
        NetworkCounters[] network = [new("fixture-ethernet", "Fixture Ethernet", "Interfaccia inventata", "Ethernet", true, true, (ulong)second * 1048576, (ulong)second * 131072, stamp, MetricStatus.Available, "Fixture counters"), new("fixture-virtual", "Fixture VPN", "Può duplicare il traffico", "Ethernet", true, false, (ulong)second * 1048576, (ulong)second * 131072, stamp, MetricStatus.Available, "Fixture counters")];
        var sample = new SystemPerformanceSample(at, stamp, MetricReading.Known(34 + second, "Fixture CPU macchina"), new(32UL << 30, 13UL << 30, MetricStatus.Available, "Fixture RAM fisica"), finalValidation ? disks : [], finalValidation ? network : [], new("CPU fixture", 16, "Windows fixture", "X64"), []);
        return new(entries, issues, at, at, new(readings, issues, at, at), false, performance: sampler.Sample(sample, default));
    }
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Wait(Func<bool> condition) { var watch = Stopwatch.StartNew(); while (!condition()) { Pump(); if (watch.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("Fixture readiness"); Thread.Yield(); } Pump(); }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root) { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var nested in Descendants(child)) yield return nested; } }
    private sealed class BindingErrors : TraceListener { internal readonly List<string> Errors = []; public override void Write(string? message) { } public override void WriteLine(string? message) { if (!string.IsNullOrWhiteSpace(message)) Errors.Add(message); } }
    private sealed class Monitor : IPortMonitor
    {
        public event EventHandler<MonitorUpdate>? Updated; public long Generation => 1; internal int Refreshes;
        public void Start() { } public void Pause() { } public void Refresh() => Refreshes++; public Task StopAsync() => Task.CompletedTask;
        internal void Emit(int sequence, PortSnapshot snapshot) => Updated?.Invoke(this, new(1, sequence, MonitorState.Partial, snapshot));
    }
    private sealed class Contexts : IWorkspaceContextReader, IWorkspacePathResolver, IWorkspaceIdentityVerifier
    {
        public Task<WorkspaceProcessContext> ReadAsync(ProcessSnapshot process, IReadOnlyList<WorkspaceRoot> roots, CancellationToken token) => Task.FromResult(process.ProcessId >= 18003 ? WorkspaceProcessContext.Missing(process.Identity!.Value, WorkspaceContextStatus.AccessDenied, "Fixture metadata unavailable") : new WorkspaceProcessContext(process.Identity!.Value, WorkspaceContextStatus.Available, "Available", "SameUtcMicrosecond", [new(process.ProcessId == 5173 ? Atlas : Notes, process.ProcessId == 5173 ? Api : null, @"apps\api\server.cjs")], DateTimeOffset.UtcNow));
        public IReadOnlyList<WorkspaceRoot> Resolve(WorkspaceConfiguration config, CancellationToken token) => config.Workspaces.Select(w => new WorkspaceRoot(w, w.Directory, [], "Available")).ToArray();
        public Task<bool> VerifyAsync(ProcessIdentity identity, CancellationToken token) => Task.FromResult(true);
    }
    private sealed class Inert : IProcessActions, IProcessControlService, IProcessActionConfirmation, ILocalEndpointProbe, ITaskLaunchConfirmation, ITaskDefinitionEditor, IWorkspaceEditor
    {
        internal int Requests;
        public void Copy(string text) { Requests++; throw new InvalidOperationException("No clipboard."); }
        public Task OpenFolderAsync(string path, CancellationToken token) { Requests++; throw new InvalidOperationException("No Explorer."); }
        public Task<ProcessPreparation> PrepareAsync(ProcessSnapshot observed, ProcessControlKind kind, CancellationToken token) { Requests++; throw new InvalidOperationException("No process control."); }
        public Task<bool> ConfirmAsync(ProcessActionTarget target, ProcessControlKind kind, CancellationToken token) { Requests++; throw new InvalidOperationException("No dialog."); }
        public Task<LocalProbeResult> RunAsync(LocalProbeRequest request, CancellationToken token) { Requests++; throw new InvalidOperationException("No network probe."); }
        public Task<bool> ConfirmAsync(DevelopmentTask task, CancellationToken token) { Requests++; throw new InvalidOperationException("No task dialog."); }
        public DevelopmentTask? Edit(DevelopmentTask? task, IReadOnlyList<WorkspaceRegistration> workspaces, Guid? selectedWorkspace) { Requests++; throw new InvalidOperationException("No task editor."); }
        public WorkspaceRegistration? Edit(WorkspaceRegistration? registration) { Requests++; throw new InvalidOperationException("No workspace editor."); }
    }
    private sealed class Sessions : IManagedTaskService
    {
        internal readonly List<ManagedSessionSnapshot> Rows = []; internal readonly TaskOutputBuffer Buffer = new(); internal int Requests;
        public event EventHandler? Changed { add { } remove { } }
        public IReadOnlyList<ManagedSessionSnapshot> Snapshot() => Rows.ToArray(); public TaskOutputSnapshot Output(Guid id) => Buffer.Snapshot();
        public void ClearOutput(Guid id) { Requests++; throw new InvalidOperationException("No clearing."); }
        public Task<TaskLaunchResult> StartAsync(DevelopmentTask task, bool confirmed, CancellationToken token) { Requests++; throw new InvalidOperationException("No launch."); }
        public Task<ProcessControlResult> ForceTerminateAsync(ManagedTarget target, bool confirmed, CancellationToken token) { Requests++; throw new InvalidOperationException("No termination."); }
        public bool TryBeginClose() => !Rows.Any(r => r.Active); public Task CloseAsync() => Task.CompletedTask;
    }
}
