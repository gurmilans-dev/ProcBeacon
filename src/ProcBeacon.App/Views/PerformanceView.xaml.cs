using System.Windows;
using System.Windows.Controls;
using ProcBeacon.App.ViewModels;

namespace ProcBeacon.App.Views;

public partial class PerformanceView : UserControl
{
    public PerformanceView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => { if (ActualWidth > 0) UpdateLayoutMode(RenderSize); };
    }
    private void OnResourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source == ResourceList && PerformanceScroll is not null && ResourceList.SelectedIndex >= 0)
            PerformanceScroll.ScrollToTop();
    }
    private void OnMetricDetails(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PerformanceViewModel.OverviewMetric metric } ||
            DataContext is not PerformanceViewModel vm) return;
        vm.SelectedResource = (int)metric.Metric;
        (ResourceList.SelectedItem as ListBoxItem)?.Focus();
    }
    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateLayoutMode(e.NewSize);
    private void UpdateLayoutMode(Size size)
    {
        // The parent's ActualWidth can still be the previous arrange when this
        // child's event fires. Reconstruct client width from its current slot.
        double width = size.Width + (Window.GetWindow(this)?.Content is Grid root ? root.ColumnDefinitions[0].ActualWidth : 148);
        if (DataContext is not PerformanceViewModel vm) return;
        vm.IsCompact = width < (double)FindResource("CompactThreshold");
        vm.CompactOverview = size.Height < 630;
        vm.WideDetails = size.Width >= 1200;
    }
}
