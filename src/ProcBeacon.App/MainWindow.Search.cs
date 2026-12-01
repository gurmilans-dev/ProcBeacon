using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ProcBeacon.App.ViewModels;

namespace ProcBeacon.App;

public partial class MainWindow
{
    private sealed record SearchFocus(WeakReference<FrameworkElement> Element, object? Context);
    private SearchFocus? _paletteReturnFocus, _searchBackFocus;
    private void InitializeSearchPresentation()
    {
        _viewModel.GlobalSearch.PropertyChanged += OnSearchChanged;
        _viewModel.SearchBackRestored += RestoreSearchBackFocus;
        IsEnabledChanged += (_, _) =>
        {
            if (!IsEnabled && _viewModel.GlobalSearch.IsOpen)
            { _viewModel.GlobalSearch.CloseCommand.Execute(null); RestoreSearchFocus(_paletteReturnFocus); _paletteReturnFocus = null; }
        };
        Closed += (_, _) => { _viewModel.GlobalSearch.PropertyChanged -= OnSearchChanged; _viewModel.SearchBackRestored -= RestoreSearchBackFocus; _paletteReturnFocus = _searchBackFocus = null; };
    }
    private void OnGlobalSearchCanExecute(object sender, CanExecuteRoutedEventArgs e)
    { e.CanExecute = !_stopping && IsEnabled && _viewModel is not null && _viewModel.GlobalSearch.OpenCommand.CanExecute(null); e.Handled = true; }
    private void OnGlobalSearchExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        // Save before IsClosed disables the focused background control.
        if (_viewModel.GlobalSearch.IsClosed) RememberSearchFocus();
        _viewModel.GlobalSearch.OpenCommand.Execute(null); FocusSearchInput(); e.Handled = true;
    }
    private void RememberSearchFocus()
    {
        var element = (Keyboard.FocusedElement ?? FocusManager.GetFocusedElement(this)) as FrameworkElement;
        _paletteReturnFocus = element is null ? null : new(new(element), element.DataContext);
    }
    private void OnSearchChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(GlobalSearchViewModel.IsOpen)) return;
        if (_viewModel.GlobalSearch.IsOpen)
        {
            if (_paletteReturnFocus is null) RememberSearchFocus();
            FocusSearchInput();
        }
        else if (!_stopping && IsEnabled)
        {
            if (_viewModel.GlobalSearch.NavigationCommitted) { _searchBackFocus = _paletteReturnFocus; FocusDestination(); }
            else RestoreSearchFocus(_paletteReturnFocus);
            _paletteReturnFocus = null;
        }
    }
    private void FocusSearchInput()
    {
        if (!IsEnabled || !_viewModel.GlobalSearch.IsOpen) return;
        FocusManager.SetFocusedElement(this, GlobalPalette.QueryInput);
        FocusManager.SetFocusedElement(GlobalPalette, GlobalPalette.QueryInput);
        if (IsActive) _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (IsActive && IsEnabled && _viewModel.GlobalSearch.IsOpen) Keyboard.Focus(GlobalPalette.QueryInput); }));
    }
    private void RestoreSearchBackFocus() { RestoreSearchFocus(_searchBackFocus); _searchBackFocus = null; }
    private void RestoreSearchFocus(SearchFocus? saved)
    {
        if (saved is not null && saved.Element.TryGetTarget(out var element) && Window.GetWindow(element) == this && element.IsEnabled && element.Focusable && ReferenceEquals(element.DataContext, saved.Context) && InVisibleBranch(element)) SetSearchFocus(element);
        else FocusDestination();
    }
    private static bool InVisibleBranch(FrameworkElement element)
    {
        DependencyObject? current = element;
        while (current is not null) { if (current is UIElement e && e.Visibility != Visibility.Visible) return false; current = System.Windows.Media.VisualTreeHelper.GetParent(current); }
        return true;
    }
    private void SetSearchFocus(FrameworkElement element)
    {
        FocusManager.SetFocusedElement(this, element);
        if (IsActive && IsEnabled) _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (IsActive && IsEnabled && element.IsVisible && !_viewModel.GlobalSearch.IsOpen) Keyboard.Focus(element); }));
    }
    private void FocusDestination()
    {
        FrameworkElement? element = _viewModel.IsPortsActive ? PortContent.FindName("SearchBox") as FrameworkElement
            : _viewModel.IsProcessesActive ? ProcessView.FindName("ProcessSearch") as FrameworkElement
            : _viewModel.IsWorkspacesActive && _viewModel.Workspaces.SelectedTab == 0 ? WorkspaceView.FindName("WorkspaceSearch") as FrameworkElement
            : _viewModel.IsPerformanceActive ? PerformanceView.FindName("ResourceList") as FrameworkElement : null;
        SetSearchFocus(element ?? GlobalSearchButton);
    }
    private void OnSearchBackdrop(object sender, MouseButtonEventArgs e)
    { if (e.OriginalSource == SearchBackdrop) { _viewModel.GlobalSearch.CloseCommand.Execute(null); e.Handled = true; } }

    // Used by the routed input handler and unshown WPF tests; never sends input.
    internal bool HandleSearchGesture(Key key, ModifierKeys modifiers)
    {
        if (!IsEnabled || _stopping) return false;
        if (key == Key.K && modifiers == ModifierKeys.Control)
        { if (ApplicationCommands.Find.CanExecute(null, this)) ApplicationCommands.Find.Execute(null, this); return true; }
        if (!_viewModel.GlobalSearch.IsOpen) return false;
        if (key == Key.Escape) { _viewModel.GlobalSearch.CloseCommand.Execute(null); return true; }
        if (key == Key.Enter && modifiers == ModifierKeys.None)
        { if (_viewModel.GlobalSearch.OpenSelectedCommand.CanExecute(null)) _viewModel.GlobalSearch.OpenSelectedCommand.Execute(null); return true; }
        if (key is Key.Up or Key.Down && modifiers == ModifierKeys.None && !GlobalPalette.InformationHasFocus)
        { _viewModel.GlobalSearch.MoveSelection(key == Key.Up ? -1 : 1); return true; }
        return key is Key.F4 or Key.F5 || modifiers == ModifierKeys.Control && key is Key.D1 or Key.D2 or Key.D3 or Key.D4 or Key.F || modifiers == ModifierKeys.Alt && key == Key.Left;
    }
}
