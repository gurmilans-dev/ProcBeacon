using System.Windows;
using System.Windows.Controls;
using ProcBeacon.App.ViewModels;

namespace ProcBeacon.App.Views;

public partial class WorkspaceView : UserControl
{
    private GridViewport? _viewport;
    private WorkspaceViewModel? _viewModel;
    public WorkspaceView() { InitializeComponent(); _viewport ??= new(WorkspaceProcesses); }
    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        StopViewport();
        _viewModel = e.NewValue as WorkspaceViewModel;
        _viewport = new(WorkspaceProcesses);
        if (_viewModel is not null) { _viewModel.RowsUpdating += CaptureViewport; _viewModel.RowsUpdated += RestoreViewport; }
    }
    private void CaptureViewport(object? sender, EventArgs e) => _viewport?.Capture();
    private void RestoreViewport(object? sender, EventArgs e) => _viewport?.Restore();
    public void StopViewport()
    {
        if (_viewModel is not null) { _viewModel.RowsUpdating -= CaptureViewport; _viewModel.RowsUpdated -= RestoreViewport; }
        _viewport?.Stop();
        TasksView?.StopViewport(); SessionsView?.StopViewport();
    }
    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double width = Window.GetWindow(this)?.Content is FrameworkElement shell && shell.ActualWidth > 0 ? shell.ActualWidth : e.NewSize.Width + 148;
        bool compact = width < 1280;
        if (DataContext is WorkspaceViewModel vm) vm.IsCompact = compact;
        CatalogColumn.Width = new(compact ? 0 : 160);
        CatalogPanel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        CompactScope.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        ScopeHeading.Visibility = ScopeDirectory.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        DetailGap.Width = new(compact ? 24 : 0);
        DetailSecondColumn.Width = compact ? new(1, GridUnitType.Star) : new(0);
        Grid.SetRowSpan(AttributionSummary, compact ? 2 : 1);
        Grid.SetColumn(ResourceSummary, compact ? 2 : 0); Grid.SetRow(ResourceSummary, compact ? 0 : 1);
        ResourceSummary.Margin = new(0, compact ? 8 : 0, 0, 12);
        Grid.SetColumn(InspectorActions, compact ? 2 : 0); Grid.SetRow(InspectorActions, compact ? 1 : 2);
        Grid.SetRow(TechnicalDetails, compact ? 2 : 3); Grid.SetColumnSpan(TechnicalDetails, compact ? 3 : 1);
    }
    private void OnManage(object sender, RoutedEventArgs e)
    { if (sender is Button { ContextMenu: { } menu } button) { menu.PlacementTarget = button; menu.IsOpen = true; } }
}
