using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using ProcBeacon.App.Services;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Collectors;
using ProcBeacon.Windows.Collectors;
using ProcBeacon.Core.Actions;
using ProcBeacon.Windows.Services;
using ProcBeacon.Windows.Workspaces;
using ProcBeacon.Core.Workspaces;
using ProcBeacon.App.Views;
using ProcBeacon.Core.Sessions;
using ProcBeacon.Windows.Sessions;
using Microsoft.Win32;
using System.ComponentModel;

namespace ProcBeacon.App;

public partial class App : Application
{
    // Setup and Uninstall use this marker to wait for a normal exit, including the P2 close gate.
    private readonly Mutex _installationGuard = new(false, @"Local\ProcBeacon.8AE8999E-6C09-40ED-8814-77E81DD5C5D5.Running");
    private ServiceProvider? _services;
    private AppearanceService? _appearance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _appearance = new(Resources, AppearanceService.ReadWindows, AppearanceService.DefaultFile);
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
        var services = new ServiceCollection();
        services.AddSingleton(_appearance);
        services.AddSingleton<IPortCollector, WindowsPortCollector>();
        services.AddSingleton<IProcessCollector, WindowsProcessCollector>();
        services.AddSingleton<ISystemPerformanceCollector, WindowsSystemPerformanceCollector>();
        services.AddSingleton<IPortScanService, PortScanService>();
        services.AddSingleton<IPortMonitor>(provider => new PortMonitor(provider.GetRequiredService<IPortScanService>(), TimeSpan.FromSeconds(1)));
        services.AddSingleton<IUiDispatcher>(new WpfUiDispatcher(Dispatcher));
        services.AddSingleton<IProcessActions, WindowsProcessActions>();
        services.AddSingleton<IProcessControlService, WindowsProcessControlService>();
        services.AddSingleton<IProcessActionConfirmation, WpfProcessActionConfirmation>();
        services.AddSingleton<WindowsWorkspaceContextReader>();
        services.AddSingleton<IWorkspaceContextReader>(provider => provider.GetRequiredService<WindowsWorkspaceContextReader>());
        services.AddSingleton<IWorkspaceIdentityVerifier>(provider => provider.GetRequiredService<WindowsWorkspaceContextReader>());
        services.AddSingleton<IWorkspacePathResolver, WindowsWorkspacePathResolver>();
        services.AddSingleton<WorkspaceCoordinator>();
        services.AddSingleton<IWorkspaceStore>(new WorkspaceStore(WorkspaceStore.DefaultFile));
        services.AddSingleton<IWorkspaceEditor, WpfWorkspaceEditor>();
        services.AddSingleton<IManagedTaskService, WindowsManagedTaskService>();
        services.AddSingleton<ITaskRegistryStore>(new TaskRegistryStore(TaskRegistryStore.DefaultFile));
        services.AddSingleton<ITaskDefinitionEditor, WpfTaskDefinitionEditor>();
        services.AddSingleton<ITaskLaunchConfirmation, WpfTaskLaunchConfirmation>();
        services.AddSingleton<WorkspaceSessionsViewModel>();
        services.AddSingleton<WorkspaceViewModel>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        MainWindow = _services.GetRequiredService<MainWindow>();
        _services.GetRequiredService<MainViewModel>().ShowWorkspacesCommand.Execute(null);
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        SystemParameters.StaticPropertyChanged -= OnSystemParameterChanged;
        _services?.Dispose();
        base.OnExit(e);
        _installationGuard.Dispose();
    }
    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e) => RefreshAppearance();
    private void OnSystemParameterChanged(object? sender, PropertyChangedEventArgs e)
    { if (e.PropertyName == nameof(SystemParameters.HighContrast)) RefreshAppearance(); }
    private void RefreshAppearance()
    {
        if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(() =>
        { if (!Dispatcher.HasShutdownStarted) _appearance?.Refresh(); });
    }
}
