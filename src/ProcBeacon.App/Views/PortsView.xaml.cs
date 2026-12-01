using System.Windows;
using System.Windows.Controls;
using ProcBeacon.App.ViewModels;
namespace ProcBeacon.App.Views;
public partial class PortsView : UserControl
{
    private MainViewModel? _viewModel;
    private GridViewport? _viewport;
    public PortsView() { InitializeComponent(); _viewport ??= new(PortsGrid); }
    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        StopViewport(); _viewModel = e.NewValue as MainViewModel; _viewport = new(PortsGrid);
        if (_viewModel is not null) { _viewModel.RowsUpdating += Capture; _viewModel.RowsUpdated += Restore; }
    }
    private void Capture(object? sender, EventArgs e) => _viewport?.Capture();
    private void Restore(object? sender, EventArgs e) => _viewport?.Restore();
    public void StopViewport()
    {
        if (_viewModel is not null) { _viewModel.RowsUpdating -= Capture; _viewModel.RowsUpdated -= Restore; }
        _viewport?.Stop();
    }
    private void OnCopyMenu(object sender, RoutedEventArgs e)
    { if (sender is Button { ContextMenu: { } menu } button) { menu.PlacementTarget = button; menu.IsOpen = true; } }
    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double width = Window.GetWindow(this)?.Content is FrameworkElement root && root.ActualWidth > 0 ? root.ActualWidth : e.NewSize.Width + 148;
        bool compact = width < 1280;
        if (DataContext is MainViewModel vm) vm.PortsCompact = compact;
        LookupColumn.Width = compact ? new(224) : new(1, GridUnitType.Star);
        LookupGap.Width = new(compact ? 24 : 0); PortBodyColumn.Width = compact ? new(1, GridUnitType.Star) : new(0);
        Grid.SetRowSpan(LookupHeader, compact ? 2 : 1);
        Grid.SetColumn(PortTabs, compact ? 2 : 0); Grid.SetRow(PortTabs, compact ? 0 : 1); Grid.SetRowSpan(PortTabs, compact ? 2 : 1);
        IssuesGrid.MaxHeight = e.NewSize.Height < 600 ? 64 : 120;
    }
}
