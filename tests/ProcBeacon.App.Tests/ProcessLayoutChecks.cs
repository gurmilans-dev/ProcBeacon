using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.App.Views;
namespace ProcBeacon.App.Tests;
internal static class ProcessLayoutChecks
{
    internal static void Verify(Application app)
    {
        var monitor = new TestMonitor(); var actions = new ProcessMigrationTests.Actions();
        var vm = new MainViewModel(monitor, new TestDispatcher(), actions); var window = new MainWindow(vm); var root = (Grid)window.Content;
        var view = (ProcessManagerView)window.FindName("ProcessView"); var grid = (DataGrid)view.FindName("ProcessesGrid");
        var at = DateTimeOffset.UtcNow; var processes = Enumerable.Range(1, 80).Select(i => WorkspaceCoordinatorTests.Process(i)).ToArray();
        var snapshot = WorkspaceCoordinatorTests.Snapshot(processes); monitor.Emit(1, snapshot); vm.ShowProcessesCommand.Execute(null);
        var selected = vm.Processes.Processes.Cast<ProcessRowViewModel>().Single(r => r.ProcessId == 42); vm.Processes.SelectedRow = selected;
        var appearance = new AppearanceService(app.Resources, () => new(false, true));
        try
        {
            // Theme-independent geometry is exercised once per orientation;
            // the gallery renders the complete theme matrix without the Fact's
            // fixed 30 s budget. No timeout or minimum is weakened here.
            appearance.Select(AppearanceMode.Dark);
            foreach (var size in new[] { new Size(1404, 841), new Size(964, 601) })
            {
                foreach (int tab in new[] { 0, 1, 2 })
                {
                    vm.Processes.InspectorTab = tab; vm.Processes.DetailsExpanded = true; vm.Processes.IssuesExpanded = false; Layout(size);
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle); Assert.Equal(size.Width < 1280, vm.Processes.IsCompactLayout);
                    Assert.True(grid.ActualHeight >= grid.ColumnHeaderHeight + 3 * grid.RowHeight);
                    Assert.True(Descendants(grid).OfType<ScrollViewer>().First().ScrollableWidth < 1);
                    var tabs = (TabControl)view.FindName("ProcessTabs"); var item = (TabItem)tabs.Items[tab];
                    Assert.NotNull(item.FocusVisualStyle); Assert.Equal(((SolidColorBrush)app.FindResource("TextBrush")).Color, ((SolidColorBrush)item.Foreground).Color);
                    if (tab == 1)
                    {
                        var endpoints = (DataGrid)view.FindName("ProcessEndpoints");
                        Assert.True(endpoints.ActualHeight >= endpoints.ColumnHeaderHeight + endpoints.RowHeight);
                    }
                    if (tab == 2)
                    {
                        var force = Descendants(view).OfType<Button>().Single(b => b.Command == vm.SafeActions.ForceTerminateCommand);
                        Assert.True(force.IsEnabled); Assert.False(force.IsDefault);
                        Assert.False(Descendants(view).OfType<Button>().Single(b => b.Content as string == "Chiudi ordinatamente").IsEnabled);
                    }
                    vm.Processes.IssuesExpanded = true; Layout(size);
                    Assert.True(grid.ActualHeight >= grid.ColumnHeaderHeight + 3 * grid.RowHeight);
                    vm.Processes.IssuesExpanded = false;
                }
            }
            // Reachability: the native menus retain the actual commands/columns,
            // even though popup input remains a manual desktop check.
            vm.Processes.InspectorTab = 0; Layout(new(964, 601));
            var copy = Descendants(view).OfType<Button>().Single(b => b.Content as string == "Copia ▾");
            copy.ContextMenu.PlacementTarget = copy; Layout(new(964, 601));
            Assert.Contains(copy.ContextMenu.Items.OfType<MenuItem>(), m => m.Command == vm.Processes.CopyPidCommand);
            Assert.Contains(copy.ContextMenu.Items.OfType<MenuItem>(), m => m.Command == vm.Processes.CopyNameCommand);
            Assert.Contains(copy.ContextMenu.Items.OfType<MenuItem>(), m => m.Command == vm.Processes.CopyPathCommand);
            Assert.Contains(Descendants(view).OfType<Button>(), b => b.Command == vm.Processes.OpenFolderCommand && b.IsEnabled);
            var columnMenu = Descendants(view).OfType<Button>().Single(b => b.Content as string == "Colonne ▾").ContextMenu;
            foreach (var menu in columnMenu.Items.OfType<MenuItem>()) menu.IsChecked = true;
            Assert.Equal(Visibility.Visible, grid.Columns.Single(c => c.SortMemberPath == "CreatedAt").Visibility);
            Assert.Equal(Visibility.Visible, grid.Columns.Single(c => c.SortMemberPath == "ExecutablePath").Visibility);
            foreach (var menu in columnMenu.Items.OfType<MenuItem>()) menu.IsChecked = false;
            vm.Processes.DetailsExpanded = false; Layout(new(964, 601)); var scroll = Descendants(grid).OfType<ScrollViewer>().First(); scroll.ScrollToVerticalOffset(320); Layout(new(964, 601)); var offset = scroll.VerticalOffset;
            monitor.Emit(2, snapshot); Layout(new(964, 601)); Assert.Same(selected, vm.Processes.SelectedRow); Assert.False(vm.Processes.DetailsExpanded); Assert.InRange(scroll.VerticalOffset, offset - 1, offset + 1);
            foreach (var mode in new[] { AppearanceMode.Light, AppearanceMode.Dark, AppearanceMode.System })
            {
                appearance.Select(mode); Layout(new(964, 601));
                Assert.Same(selected, vm.Processes.SelectedRow); Assert.Equal(selected.Identity, vm.Processes.SelectedRow?.Identity);
                Assert.False(vm.Processes.DetailsExpanded);
            }
            var unknown = WorkspaceCoordinatorTests.Process(99) with { Name = null, CreatedAt = null, ExecutablePath = null };
            monitor.Emit(3, ProcessManagerTests.Snapshot([unknown], partial: true, cpu: null)); vm.Processes.SelectedRow = Assert.Single(vm.Processes.Processes.Cast<ProcessRowViewModel>());
            vm.Processes.InspectorTab = 2; Layout(new(964, 601));
            appearance.Select(AppearanceMode.Light); Layout(new(964, 601));
            var blocked = Descendants(view).OfType<Button>().Single(b => b.Command == vm.SafeActions.ForceTerminateCommand);
            Assert.False(blocked.IsEnabled); Assert.Equal(((SolidColorBrush)app.FindResource("DisabledBrush")).Color, ((SolidColorBrush)blocked.Foreground).Color);
            Assert.Null(actions.Copied); Assert.Null(actions.Folder); Assert.Contains(Descendants(view).OfType<GridSplitter>(), s => s.Focusable);
        }
        finally { vm.StopAsync().GetAwaiter().GetResult(); view.StopViewport(); ((PortsView)window.FindName("PortContent")).StopViewport(); ((WorkspaceView)window.FindName("WorkspaceView")).StopViewport(); }
        void Layout(Size size) { for (int i = 0; i < 2; i++) { root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout(); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); } }
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var nested in Descendants(child)) yield return nested; } }
}
