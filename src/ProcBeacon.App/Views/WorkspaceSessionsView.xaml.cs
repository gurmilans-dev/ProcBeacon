using System.Windows;
using System.Windows.Controls;
using ProcBeacon.App.ViewModels;
namespace ProcBeacon.App.Views;
public partial class WorkspaceSessionsView : UserControl
{
    private GridViewport? _viewport;
    private WorkspaceSessionsViewModel? _viewModel;
    public WorkspaceSessionsView() { InitializeComponent(); _viewport ??= new(SessionsGrid); }
    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        StopViewport(); _viewModel = e.NewValue as WorkspaceSessionsViewModel; _viewport = new(SessionsGrid);
        if (_viewModel is not null) { _viewModel.RowsUpdating += Capture; _viewModel.RowsUpdated += Restore; }
    }
    private void Capture(object? sender, EventArgs e) => _viewport?.Capture();
    private void Restore(object? sender, EventArgs e) => _viewport?.Restore();
    public void StopViewport()
    {
        if (_viewModel is not null) { _viewModel.RowsUpdating -= Capture; _viewModel.RowsUpdated -= Restore; }
        _viewport?.Stop();
    }
    private void OnSizeChanged(object sender, SizeChangedEventArgs args)
    {
        double width = Window.GetWindow(this)?.Content is FrameworkElement root && root.ActualWidth > 0 ? root.ActualWidth : args.NewSize.Width + 148;
        bool compact = width < 1280;
        IdentityColumn.Width = compact ? new(240) : new(1, GridUnitType.Star);
        IdentityGap.Width = new(compact ? 24 : 0);
        SessionBodyColumn.Width = compact ? new(1, GridUnitType.Star) : new(0);
        Grid.SetRowSpan(SessionIdentity, compact ? 2 : 1);
        Grid.SetColumn(SessionTabs, compact ? 2 : 0); Grid.SetRow(SessionTabs, compact ? 0 : 1); Grid.SetRowSpan(SessionTabs, compact ? 2 : 1);
    }
    private void OnOutputSelection(object sender, RoutedEventArgs args)
    { if (OutputBox.SelectionLength > 0 && DataContext is WorkspaceSessionsViewModel vm) vm.PauseOutput = true; }
}
