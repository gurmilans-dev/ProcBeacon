using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.App.Views;

namespace ProcBeacon.App.Tests;

internal static class SystemLayoutChecks
{
    internal static void Verify(Application app)
    {
        var monitor = new TestMonitor(); var vm = new MainViewModel(monitor, new TestDispatcher()); var window = new MainWindow(vm); var root = (Grid)window.Content;
        var view = (PerformanceView)window.FindName("PerformanceView"); var chart = (TimeSeriesChart)view.FindName("ResourceChart");
        var sampler = new SystemPerformanceSampler();
        Assert.Equal(PerformanceViewModel.OverviewResource, vm.Performance.SelectedResource);
        for (int second = 1; second <= 125; second++) monitor.Emit(second, PerformanceViewModelTests.Snapshot(SystemPerformanceSamplerTests.Sample(second, SystemPerformanceSamplerTests.Network(second, (ulong)second * 2048)), sampler));
        monitor.Emit(126, ProcessManagerTests.Snapshot(Enumerable.Range(1, 8).Select(i => ProcessCpuSamplerTests.Sample(i)))); vm.ShowPerformanceCommand.Execute(null);
        var appearance = new AppearanceService(app.Resources, () => new(false, true));
        try
        {
            foreach (var theme in new[] { AppearanceMode.Dark, AppearanceMode.Light })
            foreach (var size in new[] { new Size(964, 601), new Size(1404, 841) })
            {
                appearance.Select(theme);
                vm.Performance.SelectedResource = PerformanceViewModel.OverviewResource;
                Layout(size);
                var overview = (ItemsControl)view.FindName("OverviewGrid");
                var overviewScroll = (ScrollViewer)view.FindName("PerformanceScroll");
                var charts = Descendants(overview).OfType<TimeSeriesChart>().ToArray();
                Assert.Equal(Enum.GetValues<ChartMetric>(), charts.Select(c => c.Metric));
                Assert.All(charts, overviewChart =>
                {
                    Assert.Same(vm.Performance.History, overviewChart.History);
                    Assert.True(overviewChart.ActualWidth >= 350 && overviewChart.ActualHeight >= 64);
                    Assert.True(overviewChart.TranslatePoint(new(0, overviewChart.ActualHeight), overviewScroll).Y <= overviewScroll.ViewportHeight,
                        $"Overview chart {overviewChart.Metric} extends beyond the viewport at {size}.");
                    Assert.False(string.IsNullOrWhiteSpace(UIElementAutomationPeer.CreatePeerForElement(overviewChart)?.GetName()));
                });
                var memoryDetails = Assert.Single(Descendants(overview).OfType<Button>(),
                    button => AutomationProperties.GetName(button) == "Apri dettagli Memoria fisica");
                memoryDetails.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, vm.Performance.SelectedResource);

                foreach (int resource in new[] { 0, 1, 2, 3 })
                {
                    vm.Performance.SelectedResource = resource; Layout(size);
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle); Assert.True((size.Width < 1280) == vm.Performance.IsCompact, $"{theme}/{size}: compact={vm.Performance.IsCompact}, root={root.ActualWidth}, view={view.ActualWidth}, context={view.DataContext?.GetType().Name}");
                    Assert.Equal((ChartMetric)resource, chart.Metric);
                    Assert.True(chart.ActualWidth >= 500 && chart.ActualHeight >= 180, $"Chart {size}/{resource}: {chart.RenderSize}");
                    Assert.False(string.IsNullOrWhiteSpace(UIElementAutomationPeer.CreatePeerForElement(chart)?.GetName()));
                    var scroll = (ScrollViewer)view.FindName("PerformanceScroll"); Assert.Equal(0, scroll.ScrollableWidth);
                    var list = (ListBox)view.FindName("ResourceList"); Assert.Equal(resource, Assert.IsType<int>(list.SelectedValue));
                    Assert.NotNull(Assert.IsType<ListBoxItem>(list.SelectedItem).FocusVisualStyle);
                    if (resource == 3)
                    {
                        var grid = (DataGrid)view.FindName("InterfacesGrid"); Assert.InRange(grid.ActualHeight, 100, 192);
                        Assert.True(grid.EnableColumnVirtualization && grid.EnableRowVirtualization);
                        Assert.True(Descendants(grid).OfType<ScrollViewer>().First().ScrollableWidth < 1);
                        var check = Assert.Single(Descendants(grid).OfType<CheckBox>(), c => c.DataContext is NetworkRowViewModel);
                        check.IsChecked = false; Assert.DoesNotContain(vm.Performance.Interfaces, r => r.IsSelected); Assert.Contains("n/d", vm.Performance.Receive);
                        check.IsChecked = true;
                    }
                    if (resource < 2)
                    {
                        var grid = (DataGrid)view.FindName("ResourceProcesses"); Assert.Equal(5, grid.Items.Count);
                        Assert.False(grid.CanUserSortColumns); // Ranking order belongs to the existing projection, not formatted strings.
                        Assert.True(grid.EnableColumnVirtualization && grid.EnableRowVirtualization);
                        Assert.Contains(Descendants(grid).OfType<Button>(), b => b.Command == vm.Summary.OpenProcessCommand && b.CommandParameter is ResourceProcess);
                    }
                    ((Expander)view.FindName("ResourceTechnical")).IsExpanded = true;
                    ((Expander)view.FindName("SystemIssues")).IsExpanded = true; Layout(size);
                    Assert.True(((ScrollViewer)view.FindName("PerformanceScroll")).ActualHeight >= 200);
                    ((Expander)view.FindName("ResourceTechnical")).IsExpanded = false; ((Expander)view.FindName("SystemIssues")).IsExpanded = false;
                }
            }
            // Actual drawing geometry: nulls and explicit breaks produce separate
            // figures, while a real zero stays a valid point at the zero baseline.
            var history = new PerformanceHistory();
            foreach (var (second, value, gap) in new (int, double?, bool)[] { (1, 20, false), (2, 30, false), (3, null, false), (4, 0, false), (5, 40, false), (6, 50, true), (7, 60, false) })
                history.Add(new(SystemPerformanceSamplerTests.Stamp(second), DateTimeOffset.UnixEpoch.AddSeconds(second), value, null, null, null, null, null, gap));
            var geometryChart = new TimeSeriesChart { History = history, Metric = ChartMetric.Cpu };
            geometryChart.Measure(new(640, 180)); geometryChart.Arrange(new Rect(0, 0, 640, 180)); geometryChart.UpdateLayout();
            var bitmap = new RenderTargetBitmap(640, 180, 96, 96, PixelFormats.Pbgra32); bitmap.Render(geometryChart);
            var drawing = VisualTreeHelper.GetDrawing(geometryChart);
            var series = Flatten(drawing).OfType<GeometryDrawing>().Where(d => d.Geometry is StreamGeometry).ToArray();
            Assert.Single(series);
            var segments = PathGeometry.CreateFromGeometry(series[0].Geometry).Figures;
            Assert.Equal(3, segments.Count);
            Assert.Equal(156d, segments[1].StartPoint.Y); // The real zero lies on the plotted baseline.
        }
        finally
        {
            vm.StopAsync().GetAwaiter().GetResult(); ((PortsView)window.FindName("PortContent")).StopViewport(); ((ProcessManagerView)window.FindName("ProcessView")).StopViewport(); ((WorkspaceView)window.FindName("WorkspaceView")).StopViewport();
            // Exercise synchronous shutdown on this unshown, task-free window.
            bool closed = false; window.Closed += (_, _) => closed = true; window.Close();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.True(closed); Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
        }
        void Layout(Size size) { for (int i = 0; i < 2; i++) { root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout(); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); } }
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var nested in Descendants(child)) yield return nested; } }
    private static IEnumerable<Drawing> Flatten(Drawing root)
    { yield return root; if (root is DrawingGroup group) foreach (var child in group.Children) foreach (var nested in Flatten(child)) yield return nested; }
}
