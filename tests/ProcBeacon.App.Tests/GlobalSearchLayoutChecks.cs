using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Diagnostics;
using System.IO;
using ProcBeacon.App.Models;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.App.Views;

namespace ProcBeacon.App.Tests;
internal static class GlobalSearchLayoutChecks
{
    private sealed class HoldingSearch : IGlobalSearchService
    {
        internal TaskCompletionSource<GlobalSearchResponse>? Hold;
        internal GlobalSearchResponse? Response;
        public Task<GlobalSearchResponse> SearchAsync(GlobalSearchSource source, string query, CancellationToken token)
        {
            Response = new GlobalSearchService().Search(source, query, token);
            return Hold is { } pending ? pending.Task.WaitAsync(token) : Task.FromResult(Response);
        }
        internal void Complete() { var pending = Hold; Hold = null; pending?.TrySetResult(Response!); }
    }
    internal static void VerifyRefresh(Application app)
    {
        var search = new HoldingSearch(); var monitor = new TestMonitor();
        var vm = new MainViewModel(monitor, new WpfUiDispatcher(Dispatcher.CurrentDispatcher), new ProcessMigrationTests.Actions(), globalSearch: search);
        var window = new MainWindow(vm); var root = (Grid)window.Content;
        var palette = (SearchPaletteView)window.FindName("GlobalPalette"); var input = (TextBox)palette.FindName("SearchInput"); var list = (ListBox)palette.FindName("SearchResults");
        var appearance = new AppearanceService(app.Resources, () => new(false, true));
        string output = Path.GetFullPath(Path.Combine(".tools", "b8-refresh-regression")); Directory.CreateDirectory(output);
        long sequence = 0;
        try
        {
            foreach (var theme in new[] { AppearanceMode.Dark, AppearanceMode.Light })
            foreach (var size in new[] { new Size(964, 601), new Size(1404, 841) })
            foreach (string text in new[] { "", "node" })
            {
                appearance.Select(theme); monitor.Emit(++sequence, WorkspaceCoordinatorTests.Snapshot(WorkspaceCoordinatorTests.Process(42)));
                vm.GlobalSearch.Open(); Layout(size); input.Text = text; Layout(size);
                var scroll = Descendants(list).OfType<ScrollViewer>().First();
                if (text.Length == 0) { scroll.ScrollToVerticalOffset(2); Layout(size); }
                int visibleIndex = text.Length == 0 ? 2 : 0;
                var collection = list.ItemsSource; var container = list.ItemContainerGenerator.ContainerFromIndex(visibleIndex); Assert.NotNull(container);
                double offset = scroll.VerticalOffset;
                int start = text.Length == 0 ? 0 : 1, length = text.Length == 0 ? 0 : 2;
                input.Select(start, length); FocusManager.SetFocusedElement(window, input);
                var before = Save("before", size); search.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
                monitor.Emit(++sequence, WorkspaceCoordinatorTests.Snapshot(WorkspaceCoordinatorTests.Process(42))); Layout(size);
                var pending = Save("pending", size); bool enabled = list.IsEnabled;
                bool sameBackground = Pixel(before) == Pixel(pending);
                search.Complete(); Wait(); Layout(size); Save("after", size);
                Assert.True(sameBackground, $"{theme}/{size}: result background changed during refresh; frames: {output}");
                Assert.True(enabled); Assert.Same(collection, list.ItemsSource); Assert.Same(container, list.ItemContainerGenerator.ContainerFromIndex(visibleIndex)); Assert.Equal(offset, scroll.VerticalOffset);
                Assert.Equal(start, input.SelectionStart); Assert.Equal(length, input.SelectionLength); Assert.Same(input, FocusManager.GetFocusedElement(window));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                vm.GlobalSearch.CloseCommand.Execute(null);
                Color Pixel(BitmapSource bitmap)
                {
                    var point = list.TransformToAncestor(root).Transform(new Point(list.ActualWidth / 2, list.ActualHeight - 8));
                    byte[] bytes = new byte[4]; bitmap.CopyPixels(new Int32Rect((int)point.X, (int)point.Y, 1, 1), bytes, 4, 0);
                    return Color.FromArgb(bytes[3], bytes[2], bytes[1], bytes[0]);
                }
                RenderTargetBitmap Save(string phase, Size dimensions)
                {
                    var bitmap = new RenderTargetBitmap((int)dimensions.Width, (int)dimensions.Height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(root);
                    using var file = File.Create(Path.Combine(output, $"{theme}-{(int)dimensions.Width}-{(text.Length == 0 ? "empty" : "node")}-{phase}.png"));
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(file); return bitmap;
                }
            }
            Assert.Equal(0, monitor.Refreshes);
        }
        finally
        {
            search.Complete(); vm.StopAsync().GetAwaiter().GetResult(); ((PortsView)window.FindName("PortContent")).StopViewport(); ((ProcessManagerView)window.FindName("ProcessView")).StopViewport(); ((WorkspaceView)window.FindName("WorkspaceView")).StopViewport(); window.Close(); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }
        void Layout(Size size) { for (int round = 0; round < 3; round++) { root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout(); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); } }
        void Wait() { var deadline = Stopwatch.StartNew(); while (vm.GlobalSearch.IsSearching) { Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); if (deadline.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("Search fixture readiness"); Thread.Yield(); } }
    }
    internal static void Verify(Application app)
    {
        var monitor = new TestMonitor(); var vm = GlobalSearchNavigationTests.Create(monitor); var window = new MainWindow(vm); var root = (Grid)window.Content;
        var palette = (SearchPaletteView)window.FindName("GlobalPalette"); var query = (TextBox)palette.FindName("SearchInput"); var list = (ListBox)palette.FindName("SearchResults");
        var input = (TextBox)((PortsView)window.FindName("PortContent")).FindName("SearchBox");
        var appearance = new AppearanceService(app.Resources, () => new(false, true));
        try
        {
            monitor.Emit(1, WorkspaceCoordinatorTests.Snapshot(Enumerable.Range(1, 5).Select(i => WorkspaceCoordinatorTests.Process(i)).ToArray()));
            vm.Processes.ApplyProjection(ProcessMigrationTests.Projection(WorkspaceCoordinatorTests.Snapshot(WorkspaceCoordinatorTests.Process()))); // Mismatched time is correctly rejected.
            vm.ShowPortsCommand.Execute(null); Layout(new(964, 601)); FocusManager.SetFocusedElement(window, input);
            Assert.True(ApplicationCommands.Find.CanExecute(null, window)); Assert.True(window.HandleSearchGesture(Key.K, ModifierKeys.Control));
            Assert.Same(query, FocusManager.GetFocusedElement(window)); Assert.False(input.IsEnabled);
            Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(palette)); Assert.Equal(256, query.MaxLength);
            // A result chosen before the palette's first layout must become visible,
            // including destinations below the first viewport.
            vm.GlobalSearch.Selected = vm.GlobalSearch.Results.Last(); Layout(new(964, 601));
            var generated = list.ItemContainerGenerator.ContainerFromItem(vm.GlobalSearch.Selected);
            var selectedScroll = Descendants(list).OfType<ScrollViewer>().First();
            Assert.True(generated is ListBoxItem, $"Missing selected container: model={vm.GlobalSearch.Selected?.Key}, native={((GlobalSearchResult?)list.SelectedItem)?.Key}, items={list.Items.Count}, context={palette.DataContext.GetType().Name}, height={list.ActualHeight}, offset={selectedScroll.VerticalOffset}, extent={selectedScroll.ExtentHeight}, viewport={selectedScroll.ViewportHeight}");
            var selectedItem = (ListBoxItem)generated;
            var selectedBounds = selectedItem.TransformToAncestor(list).TransformBounds(new Rect(selectedItem.RenderSize));
            Assert.True(selectedBounds.Top >= -1 && selectedBounds.Bottom <= list.ActualHeight + 1, $"Selected destination outside viewport: {selectedBounds}, list height {list.ActualHeight}");
            foreach (var mode in new[] { AppearanceMode.Dark, AppearanceMode.Light, AppearanceMode.System })
            foreach (var size in new[] { new Size(964, 601), new Size(1404, 841) })
            {
                appearance.Select(mode); query.Text = "node"; query.CaretIndex = 2; query.Select(1, 2); Layout(size);
                Assert.Equal(5, list.Items.Count); Assert.Equal("node", vm.GlobalSearch.Query);
                Assert.InRange(palette.ActualWidth, 600, 680); Assert.InRange(palette.ActualHeight, 450, 500); Assert.True(list.ActualHeight >= 150);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle); Assert.True(VirtualizingPanel.GetIsVirtualizing(list));
                var item = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0)); Assert.NotNull(item.FocusVisualStyle); Assert.Contains("PID", AutomationProperties.GetName(item));
                var scroll = Descendants(list).OfType<ScrollViewer>().First(); Assert.True(scroll.ScrollableWidth < 1);
                Assert.True(window.HandleSearchGesture(Key.Down, ModifierKeys.None)); Assert.Equal(vm.GlobalSearch.Results[1], vm.GlobalSearch.Selected);
                Assert.True(window.HandleSearchGesture(Key.Up, ModifierKeys.None)); Assert.Equal(vm.GlobalSearch.Results[0], vm.GlobalSearch.Selected);
                Assert.True(window.HandleSearchGesture(Key.F4, ModifierKeys.None)); Assert.True(window.HandleSearchGesture(Key.F5, ModifierKeys.None)); Assert.False(window.HandleSearchGesture(Key.Delete, ModifierKeys.None));
                int selectionStart = query.SelectionStart, selectionLength = query.SelectionLength;
                vm.GlobalSearch.RefreshSource(); Layout(size); Assert.Equal(selectionStart, query.SelectionStart); Assert.Equal(selectionLength, query.SelectionLength);
                var image = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32); image.Render(root);
            }
            Assert.True(window.HandleSearchGesture(Key.Escape, ModifierKeys.None)); Assert.True(vm.GlobalSearch.IsClosed); Assert.True(input.IsEnabled); Assert.Same(input, FocusManager.GetFocusedElement(window)); Assert.False(vm.HasSearchBack);
            window.HandleSearchGesture(Key.K, ModifierKeys.Control); query.Text = "pid:1"; window.HandleSearchGesture(Key.Enter, ModifierKeys.None);
            Assert.True(vm.IsProcessesActive); Assert.Equal(1, vm.Processes.SelectedRow?.ProcessId); Assert.True(vm.HasSearchBack);
            Assert.Same(((ProcessManagerView)window.FindName("ProcessView")).FindName("ProcessSearch"), FocusManager.GetFocusedElement(window));
            vm.SearchBackCommand.Execute(null); Assert.True(vm.IsPortsActive); Assert.Same(input, FocusManager.GetFocusedElement(window));
            window.HandleSearchGesture(Key.K, ModifierKeys.Control); window.IsEnabled = false;
            Assert.True(vm.GlobalSearch.IsClosed); Assert.False(ApplicationCommands.Find.CanExecute(null, window)); Assert.False(window.HandleSearchGesture(Key.K, ModifierKeys.Control)); window.IsEnabled = true;
            Assert.Equal(0, monitor.Refreshes);
        }
        finally
        {
            vm.StopAsync().GetAwaiter().GetResult(); ((PortsView)window.FindName("PortContent")).StopViewport(); ((ProcessManagerView)window.FindName("ProcessView")).StopViewport(); ((WorkspaceView)window.FindName("WorkspaceView")).StopViewport(); window.Close(); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }
        void Layout(Size size) { for (int round = 0; round < 3; round++) { root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout(); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); } }
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) { var child = VisualTreeHelper.GetChild(parent, i); yield return child; foreach (var nested in Descendants(child)) yield return nested; } }
}
