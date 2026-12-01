using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ProcBeacon.App;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.AttributionExperiment;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Workspaces;
using ProcBeacon.Core.Sessions;
using ProcBeacon.Core.Actions;
using ProcBeacon.Windows.Sessions;
using ProcBeacon.Windows.Collectors;
using ProcBeacon.Windows.Workspaces;

// Explicit controlled-fixture validation. Never Show/EnsureHandle, desktop input or user scans.
internal static class Program
{
    [STAThread] private static int Main(string[] args)
    {
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/ProcBeacon.App;component/Themes/Dark.xaml", UriKind.Relative) });
        application.Dispatcher.InvokeAsync(async () =>
        {
            int exit = 0;
            try { await RunAsync(args); Console.WriteLine(args.Contains("--demo") ? "Demo fixtures closed cooperatively; no desktop controlled." : "Controlled Windows + offscreen WPF validation completed; sanitized results saved."); }
            catch (Exception error) { Console.Error.WriteLine("P0 validation failed: " + error.GetType().Name + (error is FixtureTimeoutException timeout ? " at " + timeout.Stage : "") + "; no raw details emitted."); exit = 1; }
            application.Shutdown(exit);
        });
        return application.Run();
    }
    private static async Task RunAsync(string[] args)
    {
        if (args.Length is < 2 or > 3 || args[0] != "--node" || !Path.IsPathFullyQualified(args[1]) ||
            !Path.GetFileName(args[1]).Equals("node.exe",StringComparison.OrdinalIgnoreCase) || !File.Exists(args[1]) ||
            args.Length == 3 && args[2] is not ("--demo" or "--p1" or "--p2") || !File.Exists("ProcBeacon.sln")) throw new ArgumentException();
        bool managed = args.Contains("--p2"); bool diagnostics = managed || args.Contains("--p1"); string phase = managed ? "p2" : diagnostics ? "p1" : "p0";
        using var user = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator)) throw new InvalidOperationException();
        string output = Path.GetFullPath(Path.Combine(".tools", phase, "native-" + Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
        string atlas = Path.Combine(output, "Atlas Ω"), notes = Path.Combine(output, "Notes Ω");
        string api = Path.Combine(atlas, "apps", "api"), web = Path.Combine(atlas, "apps", "web");
        foreach (string directory in new[] { api, web, notes }) Directory.CreateDirectory(directory);
        string[] scripts = [Path.Combine(api,"server.cjs"), Path.Combine(notes,"server.cjs"), Path.Combine(web,"node_modules","fixture-tool","tool.cjs"), Path.Combine(web,"relative.cjs")];
        foreach (string file in scripts) { Directory.CreateDirectory(Path.GetDirectoryName(file)!); await File.WriteAllTextAsync(file, Child.Script); }
        var atlasRegistration = new WorkspaceRegistration(Guid.NewGuid(), "Atlas", atlas, [new(Guid.NewGuid(),"API",@"apps\api"), new(Guid.NewGuid(),"Web",@"apps\web")]);
        var notesRegistration = new WorkspaceRegistration(Guid.NewGuid(), "Notes", notes, []);
        var configuration = new WorkspaceConfiguration(1,true,[atlasRegistration,notesRegistration]);
        var store = new WorkspaceStore(Path.Combine(output,"fixture-registry.json")); await store.LoadAsync(default); await store.SaveAsync(configuration,default);
        bool reopened = (await new WorkspaceStore(Path.Combine(output,"fixture-registry.json")).LoadAsync(default)).Configuration.Workspaces.Count == 2;
        string canary = "P0-CANARY-" + Guid.NewGuid().ToString("N"); var children = new List<Child>();
        var reader = new WindowsWorkspaceContextReader();
        var measuredContext = new MeasuredContext(reader);
        var coordinator = new WorkspaceCoordinator(measuredContext, new WindowsWorkspacePathResolver(), reader);
        var taskService = new WindowsManagedTaskService();
        var taskStore = new TaskRegistryStore(Path.Combine(output,"fixture-tasks.json")); await taskStore.LoadAsync(default);
        string[] managedGates = [Path.Combine(output,"server.exit"),Path.Combine(output,"worker.exit")];
        var definitions = new List<DevelopmentTask>();
        if(managed)
        {
            for(int i=0;i<2;i++)
            {
                string script=Path.Combine(i==0?api:web,"managed.cjs"); await File.WriteAllTextAsync(script,ManagedScript);
                definitions.Add(new(Guid.NewGuid(),atlasRegistration.Id,i==0?"Managed API":"Managed Worker",args[1],[script,managedGates[i]],Path.GetDirectoryName(script)!));
            }
            await taskStore.SaveAsync(new(1,definitions),default);
        }
        var taskConsent=new FixtureTaskConsent(definitions,taskService);
        var sessions = new WorkspaceSessionsViewModel(taskService,taskStore,new WpfUiDispatcher(Dispatcher.CurrentDispatcher),editor:new ProcBeacon.App.Views.WpfTaskDefinitionEditor(),consent:taskConsent,forceConsent:taskConsent);
        var monitor = new FixtureMonitor(); var vm = new WorkspaceViewModel(coordinator,store,new WpfUiDispatcher(Dispatcher.CurrentDispatcher),new ProcBeacon.App.Views.WpfWorkspaceEditor(),sessions);
        var main = new MainViewModel(monitor,new WpfUiDispatcher(Dispatcher.CurrentDispatcher),workspaces:vm);
        var window = new MainWindow(main); var root = (Grid)window.Content; root.Background = window.Background;
        var cpu = new ProcessCpuSampler(Environment.ProcessorCount); long sequence = 0;
        try
        {
            for (int i=0;i<5;i++) children.Add(await Child.StartAsync(args[1],i<4?scripts[i]:null,i==3,canary,output));
            if(args.Contains("--demo"))
            {
                Console.WriteLine("Demo di sole fixture innocue, durata massima 10 minuti. Nessuna registrazione personale modificata.");
                Console.WriteLine("Registra Atlas: "+atlas+"; servizi API | apps\\api e Web | apps\\web");
                Console.WriteLine("Registra Notes: "+notes+"; nessun servizio richiesto.");
                for(int i=0;i<children.Count;i++)Console.WriteLine($"Caso {(char)('A'+i)}: PID {children[i].Identity.ProcessId}; porta loopback {children[i].Port}");
                Console.WriteLine("Apri manualmente la build P0, consenti il contesto Node e verifica 3 inferiti + 2 sconosciuti. Invio chiude solo queste fixture.");
                await Task.Run(()=>Console.ReadLine()); return;
            }
            main.Start(); main.ShowWorkspacesCommand.Execute(null); await vm.StartAsync();
            var first = await SnapshotAsync(); monitor.Emit(++sequence,first);
            await WaitAsync(() => Rows().Count(r=>r.Association.Kind==WorkspaceAssociationKind.Inferred)==3 && Rows().Count(r=>r.Association.Kind==WorkspaceAssociationKind.Unknown && r.Association.Reason!="PendingOrExpired")==2);
            var initial = Cases();
            (Guid Workspace,Guid? Service)[] expected=[(atlasRegistration.Id,atlasRegistration.Services[0].Id),(notesRegistration.Id,null),(atlasRegistration.Id,atlasRegistration.Services[1].Id)];
            int correctSupported=Enumerable.Range(0,3).Count(i=>{var claim=Rows().Single(r=>r.Identity==children[i].Identity).Association;return claim.Kind==WorkspaceAssociationKind.Inferred&&claim.WorkspaceId==expected[i].Workspace&&claim.ServiceId==expected[i].Service;});
            int falseAutomatic=Enumerable.Range(0,5).Count(i=>{var claim=Rows().Single(r=>r.Identity==children[i].Identity).Association;return claim.Kind==WorkspaceAssociationKind.Inferred&&(i>=3||claim.WorkspaceId!=expected[i].Workspace||claim.ServiceId!=expected[i].Service);});
            bool canRegister=vm.RegisterCommand.CanExecute(null); Render("catalog"); vm.SelectedProcess = Rows()[0]; Render("initial");
            bool nativeIdentity = await reader.VerifyAsync(children[0].Identity,default);
            bool wrongIdentity = !await reader.VerifyAsync(children[0].Identity with { CreatedAt = children[0].Identity.CreatedAt.AddTicks(1) },default);
            for (int i=3;i<5;i++)
            {
                vm.SelectedProcess=Rows().Single(r=>r.Identity==children[i].Identity); vm.AssociationTarget=vm.AssociationTargets.First(w=>w.Id==atlasRegistration.Id);
                vm.ServiceTarget=vm.ServiceChoices.First(s=>s.Id==atlasRegistration.Services[1].Id); await vm.AssociateCommand.ExecuteAsync(null);
            }
            await WaitAsync(()=>Rows().Count(r=>r.Association.Kind==WorkspaceAssociationKind.Explicit)==2);
            bool manual = true; Render("manual");
            vm.SelectedProcess=Rows().Single(r=>r.Identity==children[0].Identity); vm.ShowProcessCommand.Execute(null);
            bool toProcess=main.Processes.SelectedRow?.Identity==children[0].Identity;
            main.ShowProcessWorkspaceCommand.Execute(null); vm.ShowEndpointsCommand.Execute(null);
            bool toPorts=main.IsPortsActive && main.Ports.Cast<PortRowViewModel>().Any(r=>r.LocalPort==children[0].Port);
            main.ShowWorkspacesCommand.Execute(null); vm.ShowAllCommand.Execute(null); vm.NodeOnly=true;
            await Task.Delay(160); monitor.Emit(++sequence,await SnapshotAsync());
            bool cpuAvailable=Rows().All(r=>r.CpuPercent.HasValue);
            bool conflictWorkspace=true, conflictNavigation=true, localTcp=true, localHttpError=true, observedPidChange=false, observedDisappearance=false;
            int inspectedPort=children[0].Port;
            if(diagnostics)
            {
                main.ShowPortsCommand.Execute(null); main.LookupLocalPortCommand.Execute(null); main.PortDiagnostics.Query=inspectedPort.ToString();
                var inspector=main.PortDiagnostics;
                await WaitAsync(()=>inspector.Endpoints.Any(e=>e.Context?.Association.WorkspaceId==atlasRegistration.Id));
                inspector.Selected=inspector.Endpoints.Single(e=>e.Entry.Endpoint.OwnerProcessId==children[0].Identity.ProcessId);
                conflictWorkspace=inspector.Selected.Workspace=="Atlas" && inspector.Selected.Service=="API";
                inspector.OpenProcessCommand.Execute(null); conflictNavigation=main.Processes.SelectedRow?.Identity==children[0].Identity;
                inspector.OpenWorkspaceCommand.Execute(null); conflictNavigation &= main.IsWorkspacesActive && vm.SelectedProcess?.Identity==children[0].Identity;
                inspector.OpenPortsCommand.Execute(null); conflictNavigation &= main.IsPortsActive;
                main.ShowPortsCommand.Execute(null); main.PreparePortProbeCommand.Execute(null);
                await inspector.ProbeCommand.ExecuteAsync(null); localTcp=inspector.ProbeResult.Contains("riuscita",StringComparison.Ordinal);
                Render("p1-conflict");
                inspector.ProbeKind=ProcBeacon.Core.Diagnostics.LocalProbeKind.Http;
                await inspector.ProbeCommand.ExecuteAsync(null); localHttpError=inspector.ProbeResult.Contains("Errore",StringComparison.Ordinal);
                main.PortsInspectorTab=1; Render("p1-timeline");
                main.ShowWorkspacesCommand.Execute(null); vm.ShowAllCommand.Execute(null); vm.NodeOnly=true;
            }
            var old=children[3].Identity; int oldRelativePort=children[3].Port; await children[3].DisposeAsync(); children[3]=await Child.StartAsync(args[1],scripts[3],true,canary,output);
            var oldSupported=children[0].Identity; int oldPort=children[0].Port; await children[0].DisposeAsync(); children[0]=await Child.StartAsync(args[1],scripts[0],false,canary,output,diagnostics?oldPort:0);
            monitor.Emit(++sequence,await SnapshotAsync());
            await WaitAsync(()=>Rows().Any(r=>r.Identity==children[0].Identity && r.Association.Kind==WorkspaceAssociationKind.Inferred) && Rows().Any(r=>r.Identity==children[3].Identity && r.Association.Kind==WorkspaceAssociationKind.Unknown));
            bool restart = children[0].Identity!=oldSupported && children[3].Identity!=old && !Rows().Any(r=>r.Identity==old || r.Identity==oldSupported);
            var afterRestart=Cases(); vm.SelectedProcess=Rows().Single(r=>r.Identity==children[3].Identity); Render("restart");
            bool timelineRestart=true; int timelineEvents=0;
            if(diagnostics)
            {
                var inspector=main.PortDiagnostics; main.ShowPortsCommand.Execute(null); main.LookupLocalPortCommand.Execute(null); main.PortDiagnostics.Query=inspectedPort.ToString();
                timelineEvents=inspector.Timeline.Count;
                timelineRestart=inspector.Endpoints.Any(e=>e.Entry.Process?.Identity==children[0].Identity && e.Entry.Endpoint.OwnerProcessId!=oldSupported.ProcessId) &&
                    inspector.Timeline.Any(e=>e.Kind is DiagnosticEventKind.ProcessChanged or DiagnosticEventKind.CollectionGap);
                observedPidChange=inspector.Timeline.Any(e=>e.Kind==DiagnosticEventKind.ProcessChanged && e.Confidence==DiagnosticConfidence.Observed);
                main.PortsInspectorTab=1; Render("p1-after-restart");
                main.PortDiagnostics.Query=oldRelativePort.ToString();
                observedDisappearance=inspector.Timeline.Any(e=>e.Kind==DiagnosticEventKind.EndpointNotObserved && e.Confidence==DiagnosticConfidence.Observed);
                Render("p1-missing");
            }
            bool managedFlow=true,managedForce=true,managedNatural=true,managedLogs=true,closeBlocked=true,registryReopened=true,noReattach=true;
            if(managed)
            {
                main.ShowWorkspacesCommand.Execute(null);vm.ShowAllCommand.Execute(null);vm.SelectedTab=1;
                foreach(var definition in definitions)
                { sessions.SelectedTask=sessions.Tasks.Single(t=>t.Id==definition.Id);await sessions.StartCommand.ExecuteAsync(null); }
                await WaitAsync(()=>taskService.Snapshot().Count(s=>s.State==ManagedSessionState.Running)==2 && sessions.Tasks.All(t=>t.Pid.HasValue), "managed-running");
                closeBlocked=!sessions.TryBeginClose();
                var firstSession=taskService.Snapshot().Single(s=>s.Definition.Id==definitions[0].Id);
                sessions.SelectedTask=sessions.Tasks.Single(t=>t.Id==definitions[0].Id);
                sessions.OpenSessionCommand.Execute(null); sessions.InspectorTab=1;
                await WaitAsync(()=>taskService.Output(firstSession.SessionId).Lines.Any(l=>l.Stream==TaskOutputStream.Stdout) && taskService.Output(firstSession.SessionId).Lines.Any(l=>l.Stream==TaskOutputStream.Stderr), "managed-native-streams");
                await WaitAsync(()=>sessions.OutputText.Contains("PORT:",StringComparison.Ordinal) && sessions.OutputText.Contains("fixture-stderr",StringComparison.Ordinal), "managed-selected-output");
                managedLogs=true;
                monitor.Emit(++sequence,await SnapshotAsync());
                await WaitAsync(()=>sessions.Endpoints.Count>0, "managed-endpoints");
                sessions.ShowProcessCommand.Execute(null);managedFlow=main.Processes.SelectedRow?.Identity==firstSession.Identity;
                sessions.ShowEndpointsCommand.Execute(null);managedFlow &= main.IsPortsActive && main.Ports.Cast<PortRowViewModel>().Any(p=>p.ObservedProcess?.Identity==firstSession.Identity);
                sessions.SelectedEndpoint=sessions.Endpoints.First();sessions.InspectPortCommand.Execute(null);managedFlow &= main.IsPortsActive && main.PortsInspectorTab==0;
                sessions.ShowWorkspaceCommand.Execute(null);managedFlow &= main.IsWorkspacesActive && vm.SelectedWorkspace?.Id==atlasRegistration.Id;
                vm.SelectedTab=2;sessions.InspectorExpanded=true;sessions.InspectorTab=0;Render("p2-running");
                sessions.InspectorTab=1;
                Render("p2-output");
                sessions.SelectedTask=sessions.Tasks.Single(t=>t.Id==definitions[1].Id);
                var workerSession=taskService.Snapshot().Single(s=>s.Definition.Id==definitions[1].Id);
                await WaitAsync(()=>taskService.Output(workerSession.SessionId).Lines.Any(l=>l.Stream==TaskOutputStream.Stdout && l.Text.StartsWith("PORT:",StringComparison.Ordinal)));
                string workerLine=taskService.Output(workerSession.SessionId).Lines.First(l=>l.Stream==TaskOutputStream.Stdout && l.Text.StartsWith("PORT:",StringComparison.Ordinal)).Text;
                if(sessions.SelectedSession?.SessionId!=workerSession.SessionId || !sessions.OutputText.Contains(workerLine,StringComparison.Ordinal)) throw new InvalidOperationException("ManagedOutputSelection");
                await sessions.ForceCommand.ExecuteAsync(null);
                await WaitAsync(()=>taskService.Snapshot().Single(s=>s.Definition.Id==definitions[1].Id).Active==false);
                managedForce=taskService.Snapshot().Single(s=>s.Definition.Id==definitions[1].Id).ExitCode==1 && taskService.Snapshot().Single(s=>s.Definition.Id==definitions[0].Id).Active;
                await File.WriteAllTextAsync(managedGates[0],"exit");
                await WaitAsync(()=>taskService.Snapshot().All(s=>!s.Active));
                await WaitAsync(()=>sessions.Tasks.All(t=>t.Latest?.State==ManagedSessionState.Exited));
                managedNatural=taskService.Snapshot().Single(s=>s.Definition.Id==definitions[0].Id).ExitCode==0;
                registryReopened=(await new TaskRegistryStore(Path.Combine(output,"fixture-tasks.json")).LoadAsync(default)).Registry.Tasks.Count==2;
                using(var fresh=new WindowsManagedTaskService())noReattach=fresh.Snapshot().Count==0;
                Render("p2-exited");
            }
            await main.StopAsync(); foreach(var child in children) await child.DisposeAsync();
            var report=new { Kind="Real controlled Windows Node children; real WPF software rendering, no desktop", Date=DateTimeOffset.Now.ToString("yyyy-MM-dd"), Elevated=false,
                Os=Environment.OSVersion.Version.ToString(),Runtime=Environment.Version.ToString(),Node=FileVersionInfo.GetVersionInfo(args[1]).ProductVersion,
                ChildrenCreated=managed?9:7,ObservedFixtureChildrenCreated=7,ManagedRootsCreated=managed?2:0,ReopenedRegistry=reopened,RegistrationCommandAvailable=canRegister,CorrectSupportedAttributions=correctSupported,FalseAutomaticAttributions=falseAutomatic,Initial=initial,ManualAssociations=manual?2:0,AfterRestart=afterRestart,
                NativeExactVerified=nativeIdentity,OneTickDifferentRejected=wrongIdentity,CpuAvailableAfterSecondSample=cpuAvailable,
                WorkspaceToProcess=toProcess,WorkspaceToPorts=toPorts,RestartInvalidatesOldIdentities=restart,
                Diagnostics=diagnostics,ConflictWorkspace=conflictWorkspace,ConflictNavigation=conflictNavigation,ExplicitTcpSucceeded=localTcp,HttpAgainstTcpOnlyFailed=localHttpError,TimelineAfterRestart=timelineRestart,TimelineEventsForPort=timelineEvents,
                NativePidChangeObserved=observedPidChange,NativeEndpointDisappearanceObserved=observedDisappearance,
                Managed=managed,ManagedFlow=managedFlow,ManagedForceRootOnly=managedForce,ManagedNaturalExit=managedNatural,ManagedStdoutStderr=managedLogs,ManagedCloseBlocked=closeBlocked,TaskRegistryReopened=registryReopened,ManagedRestartDoesNotReattach=noReattach,
                CooperativeCleanup=children.All(c=>c.Cleaned),MonitorStarts=monitor.Starts,DestructiveActions=managed?1:0,OwnedRootForceTerminations=managed?1:0,UserProcessesTerminated=0,DesktopControl=false,
                ContextReader=measuredContext.Summary(),
                Passed=reopened&&canRegister&&correctSupported==3&&falseAutomatic==0&&manual&&nativeIdentity&&wrongIdentity&&cpuAvailable&&toProcess&&toPorts&&restart&&children.All(c=>c.Cleaned)&&monitor.Starts==1&&conflictWorkspace&&conflictNavigation&&localTcp&&localHttpError&&timelineRestart&&managedFlow&&managedForce&&managedNatural&&managedLogs&&closeBlocked&&registryReopened&&noReattach };
            string json=JsonSerializer.Serialize(report,new JsonSerializerOptions { WriteIndented=true,Converters={new JsonStringEnumConverter()} });
            if(json.Contains(canary,StringComparison.Ordinal) || json.Contains(output,StringComparison.Ordinal)) throw new InvalidOperationException();
            await File.WriteAllTextAsync(Path.Combine(output,"results.json"),json+Environment.NewLine);
            await File.WriteAllTextAsync(Path.Combine(".tools",phase,"last-native-output.txt"),output);
            if(!report.Passed) throw new InvalidOperationException();
        }
        finally
        {
            foreach(string gate in managedGates)await File.WriteAllTextAsync(gate,"exit");
            try { await WaitAsync(()=>taskService.Snapshot().All(s=>!s.Active));await main.StopAsync(); }
            finally { foreach(var child in children) await child.DisposeAsync();taskService.Dispose(); }
        }
        WorkspaceProcessRow[] Rows()=>vm.Processes.Cast<WorkspaceProcessRow>().ToArray();
        object[] Cases()=>children.Select((child,i)=> { var row=Rows().Single(r=>r.Identity==child.Identity); return (object)new {Case=((char)('A'+i)).ToString(),State=row.Association.Kind,Project=row.Workspace,Service=row.Service,Reason=row.Association.Reason,Evidence=row.Association.Evidence,EndpointObserved=row.EndpointRows.Any(e=>e.LocalPort==child.Port),TcpStates=row.EndpointRows.Select(e=>e.StateText).ToArray()}; }).ToArray();
        async Task<PortSnapshot> SnapshotAsync()
        {
            var collector=new WindowsProcessCollector(); var entries=new List<PortEntry>(); var processes=new List<ProcessSnapshot>(); var issues=new List<CollectionIssue>(); DateTimeOffset captured=DateTimeOffset.UtcNow;
            foreach(var child in children)
            {
                var process=(await collector.CollectAsync(child.Identity.ProcessId)).Items.Single(); if(process.Identity!=child.Identity) throw new InvalidOperationException(); processes.Add(process);
                var ports=await new WindowsPortCollector().CollectAsync(new(localPort:child.Port,processId:child.Identity.ProcessId));
                entries.AddRange(ports.Items.Select(e=>new PortEntry(e,process))); issues.AddRange(ports.Issues);
            }
            foreach(var session in taskService.Snapshot().Where(s=>s.Active && s.Identity.HasValue))
            {
                var process=(await collector.CollectAsync(session.Identity!.Value.ProcessId)).Items.Single();if(process.Identity!=session.Identity)throw new InvalidOperationException();processes.Add(process);
                var ports=await new WindowsPortCollector().CollectAsync(new(processId:process.ProcessId));entries.AddRange(ports.Items.Select(e=>new PortEntry(e,process)));issues.AddRange(ports.Issues);
            }
            var finished=DateTimeOffset.UtcNow; return new(entries,issues,captured,finished,new(cpu.Sample(processes,default),[],captured,finished),issues.Count==0);
        }
        void Render(string name)
        {
            foreach(var size in new[]{new Size(964,601),new Size(1404,841)})
            {
                root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ContextIdle);
                root.Measure(size);root.Arrange(new Rect(size));root.UpdateLayout();
                if(vm.SelectedProcess is not null) vm.DetailsExpanded=true;
                root.UpdateLayout();
                if(managed && name=="p2-output" && (vm.SelectedTab!=2 || !sessions.IsOutputTab || Descendants(root).OfType<TextBox>().Single(box=>box.Name=="OutputBox").Text!=sessions.OutputText)) throw new InvalidOperationException("ManagedOutputBinding");
                var bitmap=new RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,PixelFormats.Pbgra32);bitmap.Render(root);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(output,$"{name}-{size.Width}.png"));encoder.Save(stream);
            }
        }
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    { for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){var child=VisualTreeHelper.GetChild(parent,i);yield return child;foreach(var descendant in Descendants(child))yield return descendant;} }

    private sealed class MeasuredContext(IWorkspaceContextReader inner) : IWorkspaceContextReader
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<double> _samples = new();

        public async Task<WorkspaceProcessContext> ReadAsync(ProcessSnapshot process, IReadOnlyList<WorkspaceRoot> roots, CancellationToken token)
        {
            long started = Stopwatch.GetTimestamp();
            try { return await inner.ReadAsync(process, roots, token).ConfigureAwait(false); }
            finally { _samples.Enqueue(Stopwatch.GetElapsedTime(started).TotalMilliseconds); }
        }

        internal object Summary()
        {
            var durations = _samples.ToArray();
            return new { Calls = durations.Length, MeanMs = durations.Length == 0 ? 0 : durations.Average(),
                MaxMs = durations.Length == 0 ? 0 : durations.Max() };
        }
    }
    private sealed class FixtureTaskConsent(IReadOnlyList<DevelopmentTask> definitions,WindowsManagedTaskService service):ITaskLaunchConfirmation,IProcessActionConfirmation
    {
        public Task<bool> ConfirmAsync(DevelopmentTask task,CancellationToken token)=>Task.FromResult(definitions.Any(d=>d.Id==task.Id && d.Executable==task.Executable && d.Arguments.SequenceEqual(task.Arguments)) && !token.IsCancellationRequested);
        public Task<bool> ConfirmAsync(ProcessActionTarget target,ProcessControlKind kind,CancellationToken token)=>Task.FromResult(kind==ProcessControlKind.ForceTerminate && service.Snapshot().Any(s=>s.Identity==target.Identity && definitions.Any(d=>d.Id==s.Definition.Id)) && !token.IsCancellationRequested);
    }
    private const string ManagedScript="""
        const fs=require('node:fs');const server=require('node:http').createServer((req,res)=>{res.writeHead(204);res.end();});
        server.listen(0,'127.0.0.1',()=>{console.log('PORT:'+server.address().port);console.error('fixture-stderr');});
        let closing=false;const stop=()=>{if(!closing){closing=true;clearInterval(timer);server.close(()=>process.exit(0));}};
        const timer=setInterval(()=>{if(fs.existsSync(process.argv[2]))stop();},100);setTimeout(stop,45000).unref();
        """;
    private static async Task WaitAsync(Func<bool> condition, string stage = "fixture-condition")
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try { while(!condition())await Task.Delay(20,timeout.Token); }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested) { throw new FixtureTimeoutException(stage); }
    }
    private sealed class FixtureTimeoutException(string stage) : TimeoutException { internal string Stage => stage; }
    private sealed class FixtureMonitor : IPortMonitor
    {
        public event EventHandler<MonitorUpdate>? Updated; public long Generation{get;private set;}=1; internal int Starts;
        public void Start()=>Starts++;public void Refresh(){}public void Pause(){}public Task StopAsync()=>Task.CompletedTask;
        internal void Emit(long sequence,PortSnapshot snapshot){Generation=sequence;Updated?.Invoke(this,new(sequence,sequence,MonitorState.Partial,snapshot));}
    }
    private sealed class Child(Process process,ProcessIdentity identity,int port) : IAsyncDisposable
    {
        internal ProcessIdentity Identity=>identity;internal int Port=>port;internal bool Cleaned;private bool _disposed;
        private readonly Task _drain=process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        internal static async Task<Child> StartAsync(string node,string? script,bool relative,string canary,string root,int preferredPort=0)
        {
            var start=new ProcessStartInfo(node){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=script is null?root:Path.GetDirectoryName(script)!};
            if(script is null){start.ArgumentList.Add("--eval");start.ArgumentList.Add(Script);start.ArgumentList.Add("--");}else start.ArgumentList.Add(relative?Path.GetFileName(script):script);
            if(preferredPort>0){start.ArgumentList.Add("--fixture-port");start.ArgumentList.Add(preferredPort.ToString());}
            start.ArgumentList.Add("--fixture-token");start.ArgumentList.Add(canary);
            var process=Process.Start(start)??throw new InvalidOperationException(); var identity=NativeProbe.ReadCreatedHandle(process.SafeHandle);
            string? line=await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
            if(!int.TryParse(line,out int port)||port is <1 or >65535){process.StandardInput.Close();await NativeProbe.WaitForExitSignalAsync(process.SafeHandle,TimeSpan.FromSeconds(10));process.Dispose();throw new InvalidOperationException();}
            return new(process,identity,port);
        }
        public async ValueTask DisposeAsync()
        {
            if(_disposed)return;_disposed=true;
            try { if(!process.HasExited){await process.StandardInput.WriteLineAsync("quit");await process.StandardInput.FlushAsync();process.StandardInput.Close();}Cleaned=await NativeProbe.WaitForExitSignalAsync(process.SafeHandle,TimeSpan.FromSeconds(10));await _drain;if(!Cleaned)throw new InvalidOperationException(); }
            finally{process.Dispose();}
        }
        internal const string Script="""
            const server=require('node:net').createServer(s=>s.end());
            const requested=process.argv.indexOf('--fixture-port');
            server.listen(requested>=0?Number(process.argv[requested+1]):0,'127.0.0.1',()=>process.stdout.write(String(server.address().port)+'\n'));
            process.stdin.resume();let text='';process.stdin.on('data',c=>{text+=c;if(text.includes('quit'))server.close(()=>process.exit(0));});
            process.stdin.on('end',()=>server.close(()=>process.exit(0)));setTimeout(()=>process.exit(0),600000).unref();
            """;
    }
}
