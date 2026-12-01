using System.Windows;
using System.Windows.Controls;
using ProcBeacon.App.ViewModels;

namespace ProcBeacon.App.Views;

public partial class ProcessManagerView : UserControl
{
    private readonly GridViewport _viewport;
    public ProcessManagerView() { InitializeComponent(); _viewport = new(ProcessesGrid); }
    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ProcessManagerViewModel old) { old.RowsUpdating -= Capture; old.RowsUpdated -= Restore; }
        if (e.NewValue is ProcessManagerViewModel current) { current.RowsUpdating += Capture; current.RowsUpdated += Restore; }
    }
    private void Capture(object? sender, EventArgs e) => _viewport.Capture();
    private void Restore(object? sender, EventArgs e) => _viewport.Restore();
    public void StopViewport()
    {
        _viewport.Stop();
        if (DataContext is ProcessManagerViewModel current) { current.RowsUpdating -= Capture; current.RowsUpdated -= Restore; }
    }
    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double width = Window.GetWindow(this)?.Content is FrameworkElement root && root.ActualWidth > 0 ? root.ActualWidth : e.NewSize.Width + 148;
        bool compact = width < 1280;
        if (DataContext is ProcessManagerViewModel current) current.IsCompactLayout = compact;
        IdentityColumn.Width = compact ? new(224) : new(1, GridUnitType.Star);
        IdentityGap.Width = new(compact ? 24 : 0); BodyColumn.Width = compact ? new(1, GridUnitType.Star) : new(0);
        Grid.SetRowSpan(ProcessIdentity, compact ? 2 : 1);
        Grid.SetColumn(ProcessTabs, compact ? 2 : 0); Grid.SetRow(ProcessTabs, compact ? 0 : 1); Grid.SetRowSpan(ProcessTabs, compact ? 2 : 1);
        ProcessIssuesGrid.MaxHeight = compact ? 64 : 120;
    }
    private void OnColumns(object sender, RoutedEventArgs e)
    { if (sender is Button { ContextMenu: { } menu } button) { menu.PlacementTarget = button; menu.IsOpen = true; } }
    private void OnColumnChanged(object sender, RoutedEventArgs e)
    { if (sender is MenuItem item) (item.Tag as string == "created" ? CreatedColumn : PathColumn).Visibility = item.IsChecked ? Visibility.Visible : Visibility.Collapsed; }
}
