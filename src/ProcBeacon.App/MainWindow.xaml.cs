using System.Windows;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using ProcBeacon.App.Views;
using ProcBeacon.App.ViewModels;
using ProcBeacon.App.Services;

namespace ProcBeacon.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _closing;
    private bool _stopping;
    private readonly AppearanceService? _appearance;

    public MainWindow(MainViewModel viewModel, AppearanceService? appearance = null)
    {
        InitializeComponent();
        _appearance = appearance;
        if (appearance is not null) appearance.PropertyChanged += OnAppearanceChanged;
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeSearchPresentation();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _viewModel.Start();
    }

    private void OnLayoutSizeChanged(object sender, SizeChangedEventArgs e)
    {
        SidebarColumn.Width = (GridLength)FindResource(e.NewSize.Width < (double)FindResource("CompactThreshold")
            ? "NavWidthCompact" : "NavWidth");
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closing) return;
        e.Cancel = true;
        if (_stopping) return;
        if (!_viewModel.Workspaces.Sessions.TryBeginClose())
        {
            _viewModel.ShowWorkspacesCommand.Execute(null);
            _viewModel.Workspaces.ShowAllCommand.Execute(null);
            _viewModel.Workspaces.SelectedTab = 2;
            MessageBox.Show(this, "Chiusura annullata: ci sono sessioni gestite attive o in avvio. Lascia terminare i task oppure usa esplicitamente Termina radice nella sessione. ProcBeacon non termina task automaticamente alla chiusura; i figli non sono gestiti.", "Sessioni task attive", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _stopping = true;
        IsEnabled = false;
        await _viewModel.StopAsync();
        PortContent.StopViewport();
        ProcessView.StopViewport();
        WorkspaceView.StopViewport();
        if (_appearance is not null) _appearance.PropertyChanged -= OnAppearanceChanged;
        _closing = true;
        // StopAsync may complete synchronously. Let the current Closing event
        // unwind before asking WPF to close the now-stopped window again.
        _ = Dispatcher.BeginInvoke(new Action(Close));
    }

    private void OnShellKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleSearchGesture(e.Key, Keyboard.Modifiers)) { e.Handled = true; return; }
        if (e.Key == Key.F4 && _viewModel.IsWorkspacesActive)
        {
            if (_viewModel.Workspaces.SelectedTab == 0) _viewModel.Workspaces.ToggleInspectorCommand.Execute(null);
            else if (_viewModel.Workspaces.SelectedTab == 1) _viewModel.Workspaces.Sessions.TaskInspectorExpanded = !_viewModel.Workspaces.Sessions.TaskInspectorExpanded;
            else _viewModel.Workspaces.Sessions.ToggleInspectorCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.F4 && _viewModel.IsPortsActive)
        { _viewModel.TogglePortsInspectorCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.F4 && _viewModel.IsProcessesActive)
        { _viewModel.Processes.ToggleInspectorCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            TextBox? search = _viewModel.IsWorkspacesActive && _viewModel.Workspaces.SelectedTab == 0 ? WorkspaceView.FindName("WorkspaceSearch") as TextBox
                : _viewModel.IsPortsActive ? PortContent.FindName("SearchBox") as TextBox : _viewModel.IsProcessesActive ? ProcessView.FindName("ProcessSearch") as TextBox : null;
            if (search is not null) { search.Focus(); e.Handled = true; }
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        // WorkArea is in WPF device-independent units; keep the first window within
        // a typical 1080p desktop even at 125%/150% scaling, without changing Windows DPI.
        Rect workArea = SystemParameters.WorkArea;
        Width = Math.Min(Width, Math.Max(MinWidth, workArea.Width - 32));
        Height = Math.Min(Height, Math.Max(MinHeight, workArea.Height - 32));
        UpdateCaption();
    }
    private void OnAppearanceChanged(object? sender, PropertyChangedEventArgs e)
    { if (e.PropertyName == nameof(AppearanceService.IsDark)) UpdateCaption(); }
    private void OnAppearance(object sender, RoutedEventArgs e)
    { if (_appearance is not null) new AppearanceWindow(_appearance) { Owner = this }.ShowDialog(); }
    private void UpdateCaption()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        int enabled = _appearance?.IsDark == false ? 0 : 1;
        // Changes this window's caption appearance only; no Windows settings are modified.
        _ = DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
