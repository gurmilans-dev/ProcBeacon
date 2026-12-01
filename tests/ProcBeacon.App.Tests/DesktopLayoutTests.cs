using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using System.IO;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Models;
using ProcBeacon.Core.Actions;
using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.App.Tests;

public sealed class DesktopLayoutTests(WpfLayoutFixture fixture) : IClassFixture<WpfLayoutFixture>
{
    [Fact]
    public Task MinimumAndLargerClientLayoutsKeepControlsAndScrollableDataAccessible() => fixture.Run(application =>
    {
        // Real XAML and WPF measure/arrange, without showing or manipulating a desktop
        // window. These DIP sizes are layout tests, not real Windows DPI validation.
            var monitor = new TestMonitor();
            var workspaceProvider = new WorkspaceCoordinatorTests.Provider();
            var workspaceCoordinator = new WorkspaceCoordinator(workspaceProvider, workspaceProvider, workspaceProvider);
            var workspaceStore = new MemoryWorkspaceStore();
            workspaceStore.SaveAsync(WorkspaceCoordinatorTests.Config(false), default).GetAwaiter().GetResult();
            var workspaces = new WorkspaceViewModel(workspaceCoordinator, workspaceStore, new WpfUiDispatcher(Dispatcher.CurrentDispatcher));
            workspaces.StartAsync().GetAwaiter().GetResult();
            var vm = new MainViewModel(monitor, new TestDispatcher(), workspaces: workspaces);
            var labelCombo = new ComboBox { Width = 260, Style = (Style)application.FindResource(typeof(ComboBox)), ItemsSource = new[] { new WorkspaceServiceChoice(null, "API readable label") }, DisplayMemberPath = "Name", SelectedIndex = 0 };
            labelCombo.Measure(new Size(260, 48)); labelCombo.Arrange(new Rect(0,0,260,48)); labelCombo.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            labelCombo.Measure(new Size(260, 48)); labelCombo.Arrange(new Rect(0,0,260,48)); labelCombo.UpdateLayout();
            Assert.Contains(Descendants(labelCombo).OfType<TextBlock>(), text => text.Text == "API readable label");
            Assert.DoesNotContain(Descendants(labelCombo).OfType<TextBlock>(), text => text.Text.Contains("WorkspaceServiceChoice", StringComparison.Ordinal));
            var window = new MainWindow(vm);
            var root = Assert.IsType<Grid>(window.Content);
            root.Background = window.Background;
            var ports = Assert.IsType<DataGrid>(((ProcBeacon.App.Views.PortsView)window.FindName("PortContent")).FindName("PortsGrid"));
            var search = Assert.IsType<TextBox>(((ProcBeacon.App.Views.PortsView)window.FindName("PortContent")).FindName("SearchBox"));
            var entries = Enumerable.Range(1, 80).Select(port => Samples.Entry(port)).ToArray();
            var issues = Enumerable.Range(1, 20).Select(index => new CollectionIssue("Tcp/IPv6.State",
                CollectionIssueKind.InformationUnavailable, $"Native state 0; issue {index}. " + new string('x', 600))).ToArray();
            monitor.Emit(1, new PortSnapshot(entries, issues, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow), MonitorState.Partial);

            foreach (var size in new[] { new Size(964, 601), new Size(1240, 641), new Size(1404, 841), new Size(1904, 1041) })
            foreach (bool expanded in new[] { false, true })
            {
                vm.IssuesExpanded = expanded;
                root.Measure(size);
                root.Arrange(new Rect(size));
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                root.Measure(size);
                root.Arrange(new Rect(size));
                Assert.True(search.ActualWidth >= 200, $"Search width {search.ActualWidth} at {size}, issues={expanded}");
                Assert.True(ports.ActualHeight >= ports.ColumnHeaderHeight + ports.RowHeight,
                    $"Port grid height {ports.ActualHeight} at {size}, issues={expanded}");
                foreach (var control in Descendants(root).OfType<Control>().Where(control =>
                    AutomationProperties.GetAutomationId(control) is "RefreshButton" or "ToggleMonitoring" or "ProtocolFilter" or "FamilyFilter"))
                {
                    var bounds = control.TransformToAncestor(root).TransformBounds(new Rect(control.RenderSize));
                    Assert.True(bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= size.Width + 1 && bounds.Bottom <= size.Height + 1,
                        $"{AutomationProperties.GetAutomationId(control)} outside {size}: {bounds}");
                }
                var scroll = Descendants(ports).OfType<ScrollViewer>().First();
                Assert.True(scroll.ScrollableHeight > 0, $"Vertical extent {scroll.ExtentHeight}, viewport {scroll.ViewportHeight}, items {ports.Items.Count}, at {size}, issues={expanded}");
                if (size.Width < 1000) Assert.True(scroll.ScrollableWidth < 1, $"Horizontal extent {scroll.ExtentWidth}, viewport {scroll.ViewportWidth}, at {size}; columns: " + string.Join("; ", ports.Columns.Select(column => $"{column.Header}: {column.Width}, min={column.MinWidth}, actual={column.ActualWidth}")));
            }

            foreach (var button in Descendants(root).OfType<Button>())
            {
                var peer = UIElementAutomationPeer.CreatePeerForElement(button);
                Assert.False(string.IsNullOrWhiteSpace(peer?.GetName()), $"Unnamed button: {button.Content}");
            }

            Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("ProcessView")).Visibility);
            monitor.Emit(2, ProcessManagerTests.Snapshot(Enumerable.Range(1, 80).Select(index =>
                ProcessCpuSamplerTests.Sample(pid: index) with
                { Name = $"Fixture QA worker {index}", ExecutablePath = @"C:\Fixture QA\service.exe", WorkingSetBytes = index * 1024L * 1024 }), partial: true));
            vm.ShowProcessesCommand.Execute(null);
            var processView = (FrameworkElement)window.FindName("ProcessView");
            var processGrid = Descendants(processView).OfType<DataGrid>().Single(grid => grid.Name == "ProcessesGrid");
            var processSearch = Descendants(processView).OfType<TextBox>().Single(box => box.Name == "ProcessSearch");
            foreach (var size in new[] { new Size(964, 601), new Size(1404, 841) })
            foreach (bool selected in new[] { false, true })
            foreach (bool expanded in new[] { false, true })
            {
                vm.Processes.SelectedRow = selected ? vm.Processes.Processes.Cast<ProcessRowViewModel>().First() : null;
                vm.Processes.InspectorTab = 1;
                vm.Processes.IssuesExpanded = expanded;
                root.Measure(size); root.Arrange(new Rect(size));
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                root.UpdateLayout(); root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout();
                Assert.Equal(Visibility.Visible, processView.Visibility);
                Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("PortContent")).Visibility);
                Assert.True(processSearch.ActualWidth >= 200, $"Process search at {size}: {processSearch.ActualWidth}");
                Assert.True(processGrid.ActualHeight >= processGrid.ColumnHeaderHeight + processGrid.RowHeight,
                    $"Process table height {processGrid.ActualHeight} at {size}, selected={selected}, issues={expanded}");
                Assert.True(processGrid.EnableRowVirtualization && processGrid.EnableColumnVirtualization);
                if (selected && vm.Processes.DetailsExpanded)
                {
                    var detailGrid = Descendants(processView).OfType<DataGrid>().Single(grid => AutomationProperties.GetName(grid) == "Endpoint del processo selezionato");
                    Assert.True(detailGrid.ActualHeight >= detailGrid.ColumnHeaderHeight + detailGrid.RowHeight,
                        $"Detail endpoint height {detailGrid.ActualHeight} at {size}");
                }
                if (size.Height < 680 && expanded && selected)
                    Assert.True(vm.Processes.DetailsExpanded); // Native workbench reserves useful table/detail space independently.
                foreach (var control in Descendants(processView).OfType<Control>().Where(control => control is Button or TextBox))
                {
                    if (!control.IsVisible && control.Visibility != Visibility.Visible) continue;
                    var bounds = control.TransformToAncestor(root).TransformBounds(new Rect(control.RenderSize));
                    Assert.True(bounds.Left >= 0 && bounds.Right <= size.Width + 1 && bounds.Top >= 0 && bounds.Bottom <= size.Height + 1,
                        $"Process control {control} outside {size}: {bounds}");
                }
                if (Environment.GetEnvironmentVariable("PROCBEACON_LAYOUT_OUTPUT") is { Length: > 0 } output && selected)
                {
                    Directory.CreateDirectory(output);
                    var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create(Path.Combine(output, $"fixture-processes-{size.Width}-{(expanded ? "issues" : "details")}.png")); encoder.Save(stream);
                }
            }
            foreach (var button in Descendants(processView).OfType<Button>())
                Assert.False(string.IsNullOrWhiteSpace(UIElementAutomationPeer.CreatePeerForElement(button)?.GetName()));

            var developerFixture = ProcessManagerTests.Snapshot(Enumerable.Range(100, 80).Select(index =>
                ProcessCpuSamplerTests.Sample(pid: index) with { Name = "node", ExecutablePath = @"C:\Fixture QA\node.exe", WorkingSetBytes = index * 1024L * 1024 }), partial: true);
            var developerSnapshot = new PortSnapshot(developerFixture.Entries.Select(entry => entry with { Endpoint = entry.Endpoint with { LocalPort = 3000 } }),
                developerFixture.Issues, developerFixture.CapturedAt, developerFixture.CompletedAt, developerFixture.Processes,
                false, performance: PerformanceViewModelTests.Snapshot(SystemPerformanceSamplerTests.Sample(130)).Performance);
            monitor.Emit(130, developerSnapshot);
            Assert.Null(window.FindName("OverviewView")); Assert.Null(window.FindName("DeveloperToolsView"));
            Assert.Null(typeof(MainWindow).Assembly.GetType("ProcBeacon.App.Views.OverviewView")); Assert.Null(typeof(MainWindow).Assembly.GetType("ProcBeacon.App.Views.DeveloperToolsView"));
            var sidebar = root.Children.OfType<Border>().Single(b => Grid.GetRowSpan(b) == 3);
            var sidebarButtons = Descendants(sidebar).OfType<Button>().Where(b => b.Command is not null).ToArray();
            Assert.Equal(4, sidebarButtons.Length);
            Assert.All(sidebarButtons, b => Assert.Contains(b.Command, new[] { vm.ShowWorkspacesCommand, vm.ShowPortsCommand, vm.ShowProcessesCommand, vm.ShowPerformanceCommand }));
            foreach (var size in new[] { new Size(964, 601), new Size(1404, 841) })
            {
                vm.ShowPerformanceCommand.Execute(null); Arrange(size);
                var system = (FrameworkElement)window.FindName("PerformanceView");
                var ranking = (DataGrid)system.FindName("ResourceProcesses");
                Assert.Equal(5, ranking.Items.Count); Assert.True(ranking.EnableRowVirtualization && ranking.EnableColumnVirtualization);
                Save(root, size, $"system-parity-{size.Width}");
                vm.ShowProcessesCommand.Execute(null); vm.Processes.RuntimeFilter = "Node.js"; Arrange(size);
                Assert.Equal(80, vm.Processes.Processes.Cast<object>().Count());
                vm.Processes.SelectedRow = vm.Processes.ObservedProcesses.First(); vm.Processes.InspectorTab = 0; Arrange(size);
                Assert.Contains("non verificati", vm.Processes.SelectedRow.RuntimeDetail);
                Assert.Contains(Descendants(processView).OfType<TextBlock>(), block => block.Text == vm.Processes.SelectedRow.RuntimeConfidence);
                Save(root, size, $"runtime-parity-{size.Width}");
                vm.Processes.RuntimeFilter = "Tutti";
                vm.ShowPortsCommand.Execute(null); vm.PortDiagnostics.Query = "3000"; vm.LookupLocalPortCommand.Execute(null);
                var portView = (FrameworkElement)window.FindName("PortContent");
                vm.PortDiagnostics.Selected = vm.PortDiagnostics.Endpoints.First();
                foreach (int tab in new[] { 0, 1, 2 })
                {
                    vm.PortsInspectorTab = tab; Arrange(size);
                    var grid = (DataGrid)portView.FindName(tab == 1 ? "TimelineGrid" : "CandidatesGrid");
                    Assert.True(grid.EnableRowVirtualization && grid.EnableColumnVirtualization);
                    if (tab == 0) Assert.True(grid.ActualHeight >= grid.ColumnHeaderHeight + grid.RowHeight);
                    Save(root, size, $"diagnostics-parity-{size.Width}-tab{tab}");
                }
                vm.PortsInspectorTab = 0; Arrange(size);
                var portInput = (TextBox)portView.FindName("LocalPortQuery");
                Assert.True(portInput.IsEnabled); Assert.False(portInput.IsReadOnly); Assert.True(portInput.Focusable);
                portInput.SelectAll(); portInput.SelectedText = "5173";
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                Assert.Equal("5173", portInput.Text); Assert.Equal("5173", vm.PortDiagnostics.Query);
                portInput.Select(1, 2); monitor.Emit(size.Width < 1000 ? 131 : 132, developerSnapshot);
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                Assert.Equal("5173", portInput.Text); Assert.Equal(1, portInput.SelectionStart); Assert.Equal(2, portInput.SelectionLength);
            }
            vm.ShowWorkspacesCommand.Execute(null);
            var workspaceView = (FrameworkElement)window.FindName("WorkspaceView");
            var workspaceGrid = Descendants(workspaceView).OfType<DataGrid>().Single(grid => grid.Name == "WorkspaceProcesses");
            foreach (var size in new[] { new Size(964, 601), new Size(1404, 841) })
            foreach (bool selected in new[] { false, true })
            {
                vm.Workspaces.SelectedProcess = selected ? vm.Workspaces.Processes.Cast<ViewModels.WorkspaceProcessRow>().First() : null;
                vm.Workspaces.DetailsExpanded = selected;
                Arrange(size);
                Assert.Equal(Visibility.Visible, workspaceView.Visibility);
                Assert.True(workspaceGrid.ActualHeight >= workspaceGrid.ColumnHeaderHeight + workspaceGrid.RowHeight, $"Workspace table at {size}: {workspaceGrid.ActualHeight}");
                Assert.True(workspaceGrid.EnableRowVirtualization && workspaceGrid.EnableColumnVirtualization);
                if (size.Width >= 1404)
                    Assert.True(Descendants(workspaceGrid).OfType<ScrollViewer>().First().ScrollableWidth < 1, "Wide Workspaces should fit its essential columns by default.");
                Assert.True(workspaceGrid.Columns.TakeWhile(c => c.Header as string != "Attribuzione").Sum(c => c.ActualWidth) +
                    workspaceGrid.Columns.Single(c => c.Header as string == "Attribuzione").ActualWidth < workspaceGrid.ActualWidth - 16);
                Assert.True(Descendants(workspaceView).OfType<TextBox>().Single(box => box.Name == "WorkspaceSearch").ActualWidth >= 200);
                foreach (var button in Descendants(workspaceView).OfType<Button>())
                    Assert.False(string.IsNullOrWhiteSpace(UIElementAutomationPeer.CreatePeerForElement(button)?.GetName()));
                Save(root, size, $"workspaces-{size.Width}-{selected}");
            }
            var registrationDialog = new Views.WorkspaceRegistrationWindow(null);
            vm.Workspaces.SelectedTab = 1;
            foreach (var size in new[] { new Size(964, 601), new Size(1404, 841) })
            {
                vm.Workspaces.Sessions.InspectorExpanded = true; Arrange(size);
                var taskGrid = Descendants(workspaceView).OfType<DataGrid>().Single(grid => grid.Name == "TasksGrid");
                Assert.True(taskGrid.ActualHeight >= taskGrid.ColumnHeaderHeight + taskGrid.RowHeight, $"Task grid at {size}: {taskGrid.ActualHeight}");
                Assert.True(taskGrid.EnableRowVirtualization && taskGrid.EnableColumnVirtualization);
                foreach (var button in Descendants(workspaceView).OfType<Button>()) Assert.False(string.IsNullOrWhiteSpace(UIElementAutomationPeer.CreatePeerForElement(button)?.GetName()));
                Save(root, size, $"sessions-{size.Width}");
            }
            var taskEditor = new Views.TaskDefinitionWindow(null, WorkspaceCoordinatorTests.Config().Workspaces, WorkspaceCoordinatorTests.Atlas.Id);
            var launchDialog = new Views.TaskLaunchWindow(TaskRegistryStoreTests.Definition);
            foreach (var taskDialog in new Window[] { taskEditor, launchDialog })
            {
                var content = (Grid)taskDialog.Content; content.Background = taskDialog.Background;
                var size = new Size(640, 460); content.Measure(size); content.Arrange(new Rect(size)); content.UpdateLayout();
                foreach (var button in Descendants(content).OfType<Button>())
                {
                    var bounds = button.TransformToAncestor(content).TransformBounds(new Rect(button.RenderSize)); Assert.True(bounds.Right <= size.Width + 1 && bounds.Bottom <= size.Height + 1);
                }
                Save(content, size, "task-dialog-" + taskDialog.GetType().Name);
            }
            var launchButton = Descendants((Grid)launchDialog.Content).OfType<Button>().Single(b => b.Content as string == "Avvia task");
            Assert.False(launchButton.IsEnabled); Assert.False(launchButton.IsDefault);
            var registrationRoot = (Grid)registrationDialog.Content;
            registrationRoot.Measure(new Size(560, 440)); registrationRoot.Arrange(new Rect(0,0,560,440)); registrationRoot.UpdateLayout();
            Assert.True(((TextBox)registrationDialog.FindName("WorkspaceName")).ActualWidth >= 300);
            Save(registrationRoot, new Size(560,440), "workspace-registration");

            var dialog = new Views.ProcessConfirmationWindow(new ProcessActionTarget(new(123456, DateTimeOffset.UnixEpoch),
                "Fixture QA process", @"C:\Fixture QA\" + new string('x', 160) + @"\fixture.exe"));
            var dialogRoot = (Grid)dialog.Content; dialogRoot.Background = dialog.Background;
            foreach (var size in new[] { new Size(504, 401), new Size(624, 441) })
            {
                dialogRoot.Measure(size); dialogRoot.Arrange(new Rect(size)); dialogRoot.UpdateLayout();
                var acknowledgement = (CheckBox)dialog.FindName("Acknowledgement");
                var submit = Descendants(dialogRoot).OfType<Button>().Single(button => button.Content as string == "Termina forzatamente");
                Assert.False(submit.IsEnabled); Assert.False(submit.IsDefault);
                acknowledgement.IsChecked = true; dialogRoot.UpdateLayout(); Assert.True(submit.IsEnabled);
                acknowledgement.IsChecked = false; dialogRoot.UpdateLayout();
                Assert.True(((Button)dialog.FindName("CancelButton")).IsCancel);
                var bounds = submit.TransformToAncestor(dialogRoot).TransformBounds(new Rect(submit.RenderSize));
                Assert.True(bounds.Right <= size.Width + 1 && bounds.Bottom <= size.Height + 1);
                Save(dialogRoot, size, $"confirmation-{size.Width}");
            }

            // Theme changes on the same real controls, with no Show/EnsureHandle.
            vm.Workspaces.SelectedTab = 0; vm.Workspaces.ShowAllCommand.Execute(null);
            var attributed = vm.Workspaces.Processes.Cast<WorkspaceProcessRow>().Take(2).ToArray();
            Assert.Equal(2, attributed.Length);
            for (int i = 0; i < 2; i++) workspaceCoordinator.AssociateAsync(attributed[i].Identity!.Value,
                WorkspaceCoordinatorTests.Atlas.Id, WorkspaceCoordinatorTests.Atlas.Services[i].Id, default).GetAwaiter().GetResult();
            vm.Workspaces.SelectedWorkspace = vm.Workspaces.Catalog.Single(w => w.Id == WorkspaceCoordinatorTests.Atlas.Id);
            vm.Workspaces.SelectedServiceFilter = WorkspaceCoordinatorTests.Atlas.Services[0].Id;
            vm.Workspaces.SelectedProcess = Assert.Single(vm.Workspaces.Processes.Cast<WorkspaceProcessRow>());
            var appearance = new AppearanceService(application.Resources, () => new(false, true));
            Assert.True(System.Windows.Input.ApplicationCommands.Find.CanExecute(null, window));
            root.SetResourceReference(Panel.BackgroundProperty, "CanvasBrush");
            var appearanceDialog = new Views.AppearanceWindow(appearance);
            foreach (var mode in new[] { AppearanceMode.Light, AppearanceMode.Dark })
            {
                ((ComboBox)appearanceDialog.FindName("ThemeChoice")).SelectedValue = mode.ToString();
                Assert.Equal(mode, appearance.Mode);
                vm.ShowWorkspacesCommand.Execute(null); vm.Workspaces.SelectedTab = 0;
                Arrange(new Size(1404, 841));
                Assert.Equal(((SolidColorBrush)application.FindResource("TextBrush")).Color, ((SolidColorBrush)window.Foreground).Color);
                var serviceList = Descendants(workspaceView).OfType<ItemsControl>().Single(list => AutomationProperties.GetName(list) == "Servizi registrati del workspace");
                Assert.Equal(3, serviceList.Items.Count);
                Assert.True(serviceList.MinHeight >= 96);
                foreach (var item in serviceList.Items)
                {
                    var container = Assert.IsAssignableFrom<FrameworkElement>(serviceList.ItemContainerGenerator.ContainerFromItem(item));
                    var bounds = container.TransformToAncestor(serviceList).TransformBounds(new Rect(container.RenderSize));
                    Assert.True(container.ActualHeight > 0 && bounds.Bottom <= serviceList.ActualHeight + 1, $"Service outside catalog: {bounds}, render={serviceList.RenderSize}, desired={serviceList.DesiredSize}, Height={serviceList.Height}, Max={serviceList.MaxHeight}, valid={serviceList.IsMeasureValid}; panels=" + string.Join(" / ", Descendants(serviceList).OfType<StackPanel>().Select(panel => $"{panel.RenderSize}:{panel.DesiredSize}:{panel.IsMeasureValid}")));
                }
                Assert.Contains(Descendants(serviceList).OfType<TextBlock>(), text => text.Text == "API");
                Assert.Contains(Descendants(serviceList).OfType<TextBlock>(), text => text.Text == "Web");
                var webService = Descendants(serviceList).OfType<Button>().Single(button => button.Content as string == "Web");
                webService.Command.Execute(webService.CommandParameter);
                Assert.Equal(WorkspaceCoordinatorTests.Atlas.Services[1].Id, vm.Workspaces.SelectedServiceFilter);
                Assert.Equal("Web", Assert.Single(vm.Workspaces.Processes.Cast<WorkspaceProcessRow>()).Service);
                var apiService = Descendants(serviceList).OfType<Button>().Single(button => button.Content as string == "API");
                apiService.Command.Execute(apiService.CommandParameter);
                vm.Workspaces.SelectedProcess = Assert.Single(vm.Workspaces.Processes.Cast<WorkspaceProcessRow>());
                Arrange(new Size(1404, 841));
                Assert.True(serviceList.ActualHeight >= 96);
                Assert.True(((TextBlock)((Views.WorkspaceView)workspaceView).FindName("ScopeDirectory")).ActualWidth > 0);
                Save(root, new Size(1404, 841), "theme-" + mode);
                Arrange(new Size(964, 601));
                Assert.True(vm.Workspaces.IsCompact);
                Assert.True(workspaceGrid.ActualHeight >= workspaceGrid.ColumnHeaderHeight + 2 * workspaceGrid.RowHeight);
                Assert.True(((Views.InspectorWorkbench)((Views.WorkspaceView)workspaceView).FindName("ObservedWorkbench")).IsCompact);
                Save(root, new Size(964, 601), "theme-compact-" + mode);
                var content = (Grid)appearanceDialog.Content;
                content.SetResourceReference(Panel.BackgroundProperty, "CanvasBrush");
                content.Measure(new Size(444, 291)); content.Arrange(new Rect(0, 0, 444, 291)); content.UpdateLayout();
                foreach (var button in Descendants(content).OfType<Button>())
                {
                    var bounds = button.TransformToAncestor(content).TransformBounds(new Rect(button.RenderSize));
                    Assert.True(bounds.Right <= 445 && bounds.Bottom <= 292);
                }
                Save(content, new Size(444, 291), "appearance-" + mode);
            }
            vm.StopAsync().GetAwaiter().GetResult();
            // WPF permits one Application per AppDomain. Run B4 against this same
            // native fixture/STA, without weakening its output or selection checks.
            TaskSessionLayoutChecks.Verify(application);
            PortsLayoutChecks.Verify(application);
            void Arrange(Size size)
            {
                // Adaptive visibility can invalidate a descendant after the first arrange.
                for (int pass = 0; pass < 3; pass++)
                {
                    root.Measure(size); root.Arrange(new Rect(size));
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle); root.UpdateLayout();
                }
            }
            static void Save(FrameworkElement visual, Size size, string name)
            {
                if (Environment.GetEnvironmentVariable("PROCBEACON_LAYOUT_OUTPUT") is not { Length: > 0 } output) return;
                Directory.CreateDirectory(output);
                foreach (var element in Descendants(visual).OfType<UIElement>().Prepend(visual)) element.InvalidateVisual();
                visual.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                var warmup = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
                warmup.Render(visual);
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(Path.Combine(output, $"fixture-{name}.png")); encoder.Save(stream);
            }
    }, TimeSpan.FromSeconds(30));

    [Fact]
    public Task ProcessInspectorRetainsCommandsSelectionAndUsefulRows() =>
        fixture.Run(ProcessLayoutChecks.Verify, TimeSpan.FromSeconds(30));

    [Fact]
    public Task SystemResourcesRetainReadableChartsAndNativeControls() =>
        fixture.Run(SystemLayoutChecks.Verify, TimeSpan.FromSeconds(30));

    [Fact]
    public Task GlobalSearchRetainsKeyboardNavigationFocusAndCompactLayout() =>
        fixture.Run(GlobalSearchLayoutChecks.Verify, TimeSpan.FromSeconds(30));

    [Fact]
    public Task GlobalSearchRemainsThemedAndInteractiveDuringSnapshotRefresh() =>
        fixture.Run(GlobalSearchLayoutChecks.VerifyRefresh, TimeSpan.FromSeconds(30));

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
