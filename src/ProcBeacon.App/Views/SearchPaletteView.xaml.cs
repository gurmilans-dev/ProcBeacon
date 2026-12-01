using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Media;
using ProcBeacon.App.ViewModels;

namespace ProcBeacon.App.Views;

public partial class SearchPaletteView : UserControl
{
    private string? _scrolledKey;
    private bool _scrollQueued;
    public SearchPaletteView()
    {
        InitializeComponent(); DataContextChanged += ContextChanged;
        SearchResults.SizeChanged += (_, e) => { if (e.PreviousSize.Height <= 0 && e.NewSize.Height > 0) QueueSelectionScroll(); };
    }
    internal TextBox QueryInput => SearchInput;
    internal bool InformationHasFocus => SearchInformation.IsKeyboardFocusWithin || FocusManager.GetFocusedElement(this) == SearchInformation;
    private void ContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        _scrolledKey = null;
        if (e.OldValue is GlobalSearchViewModel old) old.PropertyChanged -= Changed;
        if (e.NewValue is GlobalSearchViewModel current) current.PropertyChanged += Changed;
    }
    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(GlobalSearchViewModel.Selected) || sender is not GlobalSearchViewModel vm || _scrolledKey == vm.Selected?.Key) return;
        _scrolledKey = vm.Selected?.Key;
        QueueSelectionScroll();
    }
    private void QueueSelectionScroll()
    {
        if (_scrollQueued) return;
        _scrollQueued = true;
        // Selection can arrive before the palette has a viewport. Coalesce and
        // wait for binding/layout; never restore an old key or take keyboard focus.
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _scrollQueued = false;
            if (SearchResults.ActualHeight <= 0 || DataContext is not GlobalSearchViewModel { IsOpen: true, Selected: { } item }) return;
            SearchResults.ScrollIntoView(item);
            // The palette uses logical item scrolling. BringIntoView may run
            // before an unrealized row exists; keep the current index within
            // the measured logical viewport without changing selection/focus.
            int index = SearchResults.Items.IndexOf(item);
            if (index < 0 || VirtualizingPanel.GetScrollUnit(SearchResults) != ScrollUnit.Item || FindScroll(SearchResults) is not { CanContentScroll: true, ViewportHeight: > 0 } scroll) return;
            if (index < scroll.VerticalOffset) scroll.ScrollToVerticalOffset(index);
            else if (index >= scroll.VerticalOffset + scroll.ViewportHeight) scroll.ScrollToVerticalOffset(Math.Max(0, index - Math.Floor(scroll.ViewportHeight) + 1));
        }));
    }
    private static ScrollViewer? FindScroll(DependencyObject element)
    {
        if (element is ScrollViewer scroll) return scroll;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
            if (FindScroll(VisualTreeHelper.GetChild(element, index)) is { } nested) return nested;
        return null;
    }
    private void OnResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Empty space and the scrollbar must not activate the old selection.
        if (e.ChangedButton == MouseButton.Left && ItemsControl.ContainerFromElement(SearchResults, e.OriginalSource as DependencyObject) is ListBoxItem && DataContext is GlobalSearchViewModel vm && vm.OpenSelectedCommand.CanExecute(null))
        { vm.OpenSelectedCommand.Execute(null); e.Handled = true; }
    }
}
