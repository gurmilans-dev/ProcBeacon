using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.App.Views;
using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.App.Tests;
internal static class TaskSessionLayoutChecks
{
    internal static void Verify(Application app)
    {
        var service = new WorkspaceSessionsTests.Service(); var definition = TaskRegistryStoreTests.Definition with { WorkspaceId = WorkspaceCoordinatorTests.Atlas.Id };
        var first = WorkspaceSessionsTests.Session(definition, false) with { Identity = new(100, DateTimeOffset.UtcNow.AddMinutes(-2)) };
        var second = WorkspaceSessionsTests.Session(definition, false) with { Identity = new(9, DateTimeOffset.UtcNow.AddMinutes(-1)) };
        service.Rows.AddRange([first, second]); service.Buffers[first.SessionId] = new(); service.Buffers[second.SessionId] = new();
        service.Rows.AddRange(Enumerable.Range(1, 10).Select(index => WorkspaceSessionsTests.Session(definition, false) with { Identity = new(200 + index, DateTimeOffset.UtcNow.AddMinutes(-3)) }));
        service.Buffers[first.SessionId].Append(ProcBeacon.Core.Sessions.TaskOutputStream.Stdout, "FIRST-LAYOUT");
        service.Buffers[second.SessionId].Append(ProcBeacon.Core.Sessions.TaskOutputStream.Stderr, "SECOND-LAYOUT");
        var registry = new MemoryTaskRegistryStore(); registry.SaveAsync(new(1, [definition]), default).GetAwaiter().GetResult();
        var dispatcher = new WpfUiDispatcher(Dispatcher.CurrentDispatcher);
        var tasks = new WorkspaceSessionsViewModel(service, registry, dispatcher);
        var provider = new DisabledWorkspaceProvider(); var store = new MemoryWorkspaceStore(); store.SaveAsync(WorkspaceCoordinatorTests.Config(false), default).GetAwaiter().GetResult();
        var workspaces = new WorkspaceViewModel(new(provider, provider, provider), store, dispatcher, sessions: tasks);
        var monitor = new TestMonitor(); var main = new MainViewModel(monitor, dispatcher, workspaces: workspaces);
        var window = new MainWindow(main); var root = (Grid)window.Content;
        try
        {
            main.Start(); workspaces.StartAsync().GetAwaiter().GetResult(); main.ShowWorkspacesCommand.Execute(null);
            var appearance = new AppearanceService(app.Resources, () => new(false, true));
            foreach (var theme in new[] { AppearanceMode.Dark, AppearanceMode.Light })
            foreach (var size in new[] { new Size(1404, 841), new Size(964, 601) })
            {
                appearance.Select(theme); workspaces.SelectedTab = 1; tasks.SelectedTask = tasks.ConfiguredTasks.Single(); tasks.TaskInspectorExpanded = true; Layout(size);
                var taskGrid = Descendants(root).OfType<DataGrid>().Single(g => g.Name == "TasksGrid");
                Assert.True(taskGrid.ActualHeight >= taskGrid.ColumnHeaderHeight + 3 * taskGrid.RowHeight);
                Assert.True(taskGrid.EnableRowVirtualization && taskGrid.EnableColumnVirtualization);
                tasks.OpenSessionCommand.Execute(null); Assert.Equal(2, workspaces.SelectedTab);
                tasks.SelectedSessionRow = tasks.SessionRows.Single(r => r.SessionId == second.SessionId);
                Layout(size); // Realize the selected TabItem's content before inspecting it.
                var sessionView = Descendants(root).OfType<WorkspaceSessionsView>().Single();
                Assert.Equal(((SolidColorBrush)app.FindResource("SurfaceBrush")).Color, ((SolidColorBrush)((TabControl)sessionView.FindName("SessionTabs")).Background).Color);
                var sessions = (DataGrid)sessionView.FindName("SessionsGrid");
                sessions.Items.SortDescriptions.Clear();
                sessions.Items.SortDescriptions.Add(new(sessions.Columns.Single(c => c.Header as string == "PID radice").SortMemberPath, System.ComponentModel.ListSortDirection.Ascending));
                Assert.Equal(9, ((WorkspaceSessionRow)sessions.Items[0]).Snapshot.Identity?.ProcessId);
                foreach (int tab in new[] { 0, 1, 2 })
                {
                    tasks.InspectorTab = tab; tasks.InspectorExpanded = true; Layout(size);
                    Assert.Equal(second.SessionId, tasks.SelectedSessionRow?.SessionId);
                    Assert.Equal(second.SessionId, ((WorkspaceSessionRow)sessions.SelectedItem).SessionId);
                    Assert.True(sessions.ActualHeight >= sessions.ColumnHeaderHeight + 3 * sessions.RowHeight);
                    if (tab != 1) Assert.True(Descendants(sessions).OfType<ScrollViewer>().First().ScrollableWidth < 1);
                    if (tab == 1)
                    {
                        var output = (TextBox)sessionView.FindName("OutputBox");
                        Assert.True(output.ActualHeight >= 48, $"Output at {size}: {output.ActualHeight}");
                        Assert.Contains("SECOND-LAYOUT", output.Text); Assert.DoesNotContain("FIRST-LAYOUT", output.Text);
                        output.Select(0, 6); Assert.True(tasks.PauseOutput); output.Select(0, 0);
                    }
                    if (tab == 2)
                    {
                        var endpoints = (DataGrid)sessionView.FindName("SessionEndpoints");
                        Assert.True(endpoints.ActualHeight >= endpoints.ColumnHeaderHeight + endpoints.RowHeight, $"Endpoint table at {size}: {endpoints.ActualHeight}");
                    }
                    foreach (var button in Descendants(sessionView).OfType<Button>()) Assert.False(string.IsNullOrWhiteSpace(UIElementAutomationPeer.CreatePeerForElement(button)?.GetName()));
                    service.Rows[1] = second with { Notice = "Refreshed exact session" }; service.Emit(); Layout(size);
                    Assert.Equal(second.SessionId, tasks.SelectedSessionRow?.SessionId);
                }
                var scroll = Descendants(sessions).OfType<ScrollViewer>().First(); scroll.ScrollToVerticalOffset(5 * sessions.RowHeight); Layout(size);
                double offset = scroll.VerticalOffset; service.Emit(); Layout(size); Assert.Equal(offset, scroll.VerticalOffset);
                tasks.InspectorExpanded = false; Layout(size); Assert.True(sessions.ActualHeight >= 280);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            Assert.Equal(1, monitor.Starts); Assert.Equal(0, monitor.Refreshes); Assert.Null(service.Started); Assert.Null(service.Forced);
            var unknown = first with { SessionId = Guid.NewGuid(), State = ProcBeacon.Core.Sessions.ManagedSessionState.Unknown, Identity = null, Active = true };
            service.Rows.Add(unknown); service.Emit(); Layout(new(964, 601));
            tasks.SelectedSessionRow = tasks.SessionRows.Single(r => r.SessionId == unknown.SessionId); tasks.InspectorTab = 0; tasks.InspectorExpanded = true; Layout(new(964, 601));
            var sessionContent = Descendants(root).OfType<WorkspaceSessionsView>().Single();
            var force = Descendants(sessionContent).OfType<Button>().Single(b => b.Command == tasks.ForceCommand);
            Assert.False(force.IsEnabled); Assert.Equal(((SolidColorBrush)app.FindResource("DisabledBrush")).Color, ((SolidColorBrush)force.Foreground).Color);
            Assert.Contains(Descendants(sessionContent).OfType<TextBlock>(), text => text.Text.Contains("PID radice n/d", StringComparison.Ordinal));
            tasks.RemoveCommand.ExecuteAsync(null).GetAwaiter().GetResult(); workspaces.SelectedTab = 1; Layout(new(964, 601));
            Assert.Empty(tasks.ConfiguredTasks); Assert.Equal(13, tasks.SessionRows.Count); Assert.False(tasks.StartCommand.CanExecute(null));
            Assert.DoesNotContain("Configurato ·", tasks.TaskConfigurationStatus);
        }
        finally { service.Rows.Clear(); main.StopAsync().GetAwaiter().GetResult(); ((WorkspaceView)window.FindName("WorkspaceView")).StopViewport(); }
        void Layout(Size size) { for (int i = 0; i < 3; i++) { root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout(); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); } }
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var nested in Descendants(child)) yield return nested; }
    }
}
