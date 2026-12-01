using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace ProcBeacon.App.Views;

/// <summary>Preserves the first visible retained item and horizontal offset after a UI update.</summary>
internal sealed class GridViewport(DataGrid grid)
{
    private ScrollViewer? _scroll;
    private object? _anchor;
    private double _vertical, _horizontal;
    private long _revision;
    private bool _stopped;
    internal void Capture()
    {
        _scroll ??= FindScrollViewer(grid);
        if (_scroll is null) return;
        _vertical = _scroll.VerticalOffset; _horizontal = _scroll.HorizontalOffset;
        int index = (int)(_vertical / grid.RowHeight);
        _anchor = index < grid.Items.Count ? grid.Items[index] : null;
    }
    internal void Restore()
    {
        long revision = ++_revision;
        var anchor = _anchor; double vertical = _vertical, horizontal = _horizontal;
        grid.Dispatcher.BeginInvoke(() =>
        {
            if (_stopped || revision != _revision || _scroll is null) return;
            int index = anchor is null ? -1 : grid.Items.IndexOf(anchor);
            _scroll.ScrollToVerticalOffset(index >= 0 ? index * grid.RowHeight + vertical % grid.RowHeight : vertical);
            _scroll.ScrollToHorizontalOffset(horizontal);
        }, DispatcherPriority.Loaded);
    }
    internal void Stop() { _stopped = true; ++_revision; }
    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        if (parent is ScrollViewer scroll) return scroll;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            if (FindScrollViewer(VisualTreeHelper.GetChild(parent, index)) is { } child) return child;
        return null;
    }
}
