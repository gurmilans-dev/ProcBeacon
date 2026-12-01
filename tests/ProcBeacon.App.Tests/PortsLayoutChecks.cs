using System.Windows;
using System.Windows.Automation;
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
internal static class PortsLayoutChecks
{
    internal static void Verify(Application app)
    {
        var monitor = new TestMonitor(); var vm = new MainViewModel(monitor, new TestDispatcher());
        var window = new MainWindow(vm); var root = (Grid)window.Content;
        var view = (PortsView)window.FindName("PortContent"); var grid = (DataGrid)view.FindName("PortsGrid");
        var appearance = new AppearanceService(app.Resources, () => new(false, true));
        var at = DateTimeOffset.UtcNow; var entries = Enumerable.Range(1, 240).Select(i => Samples.Entry(i, i, state: i == 1 ? System.Net.NetworkInformation.TcpState.Unknown : System.Net.NetworkInformation.TcpState.Listen)).ToArray();
        var issues = new[] { new ProcBeacon.Core.Models.CollectionIssue("Tcp.State", ProcBeacon.Core.Models.CollectionIssueKind.InformationUnavailable, "Fixture native 0 remains Unknown") };
        monitor.Emit(1, new(entries, issues, at, at)); vm.SelectedRow = vm.Ports.Cast<PortRowViewModel>().First(r => r.LocalPort == 1);
        try
        {
            foreach (var theme in new[] { AppearanceMode.Dark, AppearanceMode.Light })
            foreach (var size in new[] { new Size(1404, 841), new Size(1240, 641), new Size(964, 601) })
            foreach (int tab in new[] { 0, 1, 2 })
            {
                appearance.Select(theme); vm.PortsInspectorTab = tab; vm.PortsInspectorOpen = true;
                vm.IssuesExpanded = false; Layout(size);
                Assert.Equal(size.Width < 1280, vm.PortsCompact);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                Assert.True(grid.EnableRowVirtualization && grid.EnableColumnVirtualization);
                Assert.True(grid.ActualHeight >= grid.ColumnHeaderHeight + 3 * grid.RowHeight, $"Main rows {size}/{tab}: {grid.ActualHeight}");
                var scroll = Descendants(grid).OfType<ScrollViewer>().First(); Assert.True(scroll.ScrollableWidth < 1, $"Default overflow {size}/{tab}: {scroll.ScrollableWidth}");
                var tabs = (TabControl)view.FindName("PortTabs"); var selectedTab = (TabItem)tabs.Items[tab];
                Assert.Equal(((SolidColorBrush)app.FindResource("TextBrush")).Color, ((SolidColorBrush)selectedTab.Foreground).Color);
                Assert.NotNull(selectedTab.FocusVisualStyle);
                if (tab == 0) Assert.Contains(Descendants(view).OfType<TextBlock>(), t => t.Text.Contains("Valore nativo: 0", StringComparison.Ordinal));
                if (tab == 1)
                {
                    var timeline = (DataGrid)view.FindName("TimelineGrid");
                    Assert.True(timeline.ActualHeight >= timeline.ColumnHeaderHeight + timeline.RowHeight, $"Timeline clipped at {size}: {timeline.ActualHeight}");
                    vm.PortDiagnostics.SelectedEvent = vm.PortDiagnostics.Timeline.First(); Assert.NotNull(vm.PortDiagnostics.SelectedEvent.Detail);
                }
                if (tab == 2)
                {
                    foreach (var button in Descendants(view).OfType<Button>().Where(b => b.Command == vm.PortDiagnostics.ProbeCommand || b.Command == vm.PortDiagnostics.CancelProbeCommand))
                    {
                        DependencyObject? parent = VisualTreeHelper.GetParent(button);
                        while (parent is not null && parent is not ScrollViewer) parent = VisualTreeHelper.GetParent(parent);
                        var viewport = Assert.IsType<ScrollViewer>(parent);
                        var bounds = button.TransformToAncestor(viewport).TransformBounds(new Rect(button.RenderSize));
                        Assert.True(bounds.Top >= 0 && bounds.Bottom <= viewport.ActualHeight + 1, $"Probe action clipped at {size}: {bounds} / {viewport.ActualHeight}");
                    }
                }
                foreach (var button in Descendants(view).OfType<Button>().Where(b => b.ActualWidth > 0))
                    Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)) && button.Content is null);
                vm.IssuesExpanded = true; Layout(size);
                Assert.True(grid.ActualHeight >= grid.ColumnHeaderHeight + 3 * grid.RowHeight, $"Issues consumed table {size}/{tab}: {grid.ActualHeight}");
                vm.IssuesExpanded = false; vm.PortsInspectorOpen = false; Layout(size);
                Assert.True(grid.ActualHeight >= 250); vm.PortsInspectorOpen = true; Layout(size);
                Assert.Contains(Descendants(view).OfType<GridSplitter>(), s => s.Focusable);
            }
            vm.PortsInspectorOpen = false; Layout(new(964, 601));
            var scrolling = Descendants(grid).OfType<ScrollViewer>().First(); scrolling.ScrollToVerticalOffset(320); Layout(new(964, 601)); var offset = scrolling.VerticalOffset;
            var selected = vm.SelectedRow; monitor.Emit(2, new(entries, issues, at.AddSeconds(1), at.AddSeconds(1))); Layout(new(964, 601));
            Assert.Same(selected, vm.SelectedRow); Assert.InRange(scrolling.VerticalOffset, offset - 1, offset + 1); Assert.False(vm.PortsInspectorOpen);
            foreach (var theme in new[] { AppearanceMode.Dark, AppearanceMode.Light })
            foreach (var size in new[] { new Size(1404, 841), new Size(964, 601) })
            {
                appearance.Select(theme); vm.SelectedRow = null; vm.PortDiagnostics.Query = "1";
                vm.PortsInspectorTab = 0; vm.PortsInspectorOpen = true; Layout(size);
                Assert.Null(vm.PortDiagnostics.Selected);
                Assert.Contains(Descendants(view).OfType<TextBlock>(), text => text.Text.StartsWith("Seleziona un candidato", StringComparison.Ordinal));
                var candidates = (DataGrid)view.FindName("CandidatesGrid");
                Assert.Single(candidates.Items.Cast<object>());
                Assert.Equal("Unknown", vm.PortDiagnostics.Endpoints[0].Port.StateText);
                Assert.False(vm.PortDiagnostics.OpenProcessCommand.CanExecute(null));
            }
        }
        finally { vm.StopAsync().GetAwaiter().GetResult(); view.StopViewport(); ((WorkspaceView)window.FindName("WorkspaceView")).StopViewport(); }
        void Layout(Size size) { for (int i = 0; i < 3; i++) { root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout(); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); } }
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var item in Descendants(child)) yield return item; } }
}
