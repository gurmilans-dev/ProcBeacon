using System.Windows;
using System.Windows.Threading;

namespace ProcBeacon.App.Tests;

// WPF permits one Application per AppDomain. Share its STA between bounded
// layout Facts rather than appending every migration to a single timed test.
// No window is shown, activated or given an HWND.
public sealed class WpfLayoutFixture : IDisposable
{
    private readonly TaskCompletionSource<Application> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread _thread;

    public WpfLayoutFixture()
    {
        _thread = new Thread(() =>
        {
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                _ready.SetResult(app);
                Dispatcher.Run();
            }
            catch (Exception error) { _ready.TrySetException(error); }
        }) { IsBackground = true, Name = "Offscreen WPF layout tests" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public async Task Run(Action<Application> verify, TimeSpan timeout)
    {
        var app = await _ready.Task.WaitAsync(timeout);
        await app.Dispatcher.InvokeAsync(() =>
        {
            app.Resources.MergedDictionaries.Clear();
            app.Resources.MergedDictionaries.Add(new() { Source = new Uri("/ProcBeacon.App;component/Themes/Dark.xaml", UriKind.Relative) });
            verify(app);
        }).Task.WaitAsync(timeout);
    }

    public void Dispose()
    {
        if (_ready.Task.IsCompletedSuccessfully)
            _ready.Task.Result.Dispatcher.BeginInvoke(() => _ready.Task.Result.Shutdown());
        _thread.Join(TimeSpan.FromSeconds(5));
    }
}
