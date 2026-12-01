using System.Windows;
using System.Windows.Controls;
using ProcBeacon.App.ViewModels;
namespace ProcBeacon.App.Views;
public partial class WorkspaceTasksView : UserControl
{
    private GridViewport? _viewport;
    private WorkspaceSessionsViewModel? _viewModel;
    public WorkspaceTasksView() { InitializeComponent(); _viewport ??= new(TasksGrid); }
    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        StopViewport(); _viewModel = e.NewValue as WorkspaceSessionsViewModel; _viewport = new(TasksGrid);
        if (_viewModel is not null) { _viewModel.RowsUpdating += Capture; _viewModel.RowsUpdated += Restore; }
    }
    private void Capture(object? sender, EventArgs e) => _viewport?.Capture();
    private void Restore(object? sender, EventArgs e) => _viewport?.Restore();
    public void StopViewport()
    {
        if (_viewModel is not null) { _viewModel.RowsUpdating -= Capture; _viewModel.RowsUpdated -= Restore; }
        _viewport?.Stop();
    }
}
