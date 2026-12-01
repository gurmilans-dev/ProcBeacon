using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProcBeacon.App.Services;
using ProcBeacon.Core.Actions;
using ProcBeacon.Core.Models;

namespace ProcBeacon.App.ViewModels;

public sealed class SafeProcessActionsViewModel : ObservableObject
{
    private readonly IPortMonitor _monitor;
    private readonly IProcessControlService _control;
    private readonly IProcessActionConfirmation _confirmation;
    private readonly Func<ProcessSnapshot?> _selection;
    private CancellationTokenSource _lifetime = new();
    private TaskCompletionSource? _active;
    private bool _stopped;
    private string _status = "";
    public SafeProcessActionsViewModel(IPortMonitor monitor, IProcessControlService control,
        IProcessActionConfirmation confirmation, Func<ProcessSnapshot?> selection)
    {
        _monitor = monitor; _control = control; _confirmation = confirmation; _selection = selection;
        ForceTerminateCommand = new AsyncRelayCommand(ForceTerminateAsync, CanForce);
    }
    public IAsyncRelayCommand ForceTerminateCommand { get; }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string Eligibility => _selection() is not { } observed ? "Seleziona un processo per valutare l'azione."
        : ProcessControlPolicy.PreflightBlock(observed, Environment.ProcessId)
            ?? "Conferma obbligatoria; identità, percorso e criticità saranno riletti sullo stesso handle. Non viene terminato il process tree.";
    public string GracefulCloseLimitation => "Chiusura ordinata disabilitata: il percorso WM_CLOSE non dispone del vincolo atomico HWND/handle processo richiesto. Nessun passaggio automatico alla terminazione forzata.";
    private bool CanForce() => !_stopped && _active is null && _selection() is { } observed && ProcessControlPolicy.PreflightBlock(observed, Environment.ProcessId) is null;
    internal void SelectionChanged() { OnPropertyChanged(nameof(Eligibility)); ForceTerminateCommand.NotifyCanExecuteChanged(); }
    private async Task ForceTerminateAsync()
    {
        if (!CanForce() || _selection() is not { } observed) return;
        var active = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _active = active; SelectionChanged();
        try
        {
            Status = "Verifica del target in corso…";
            var prepared = await _control.PrepareAsync(observed, ProcessControlKind.ForceTerminate, _lifetime.Token);
            using var session = prepared.Session;
            if (_stopped) return;
            if (session is null) { Status = prepared.Failure?.Message ?? "Verifica non riuscita: azione bloccata."; return; }
            var target = session.Target; // Frozen target: later row selection and refresh cannot change this action.
            bool confirmed = await _confirmation.ConfirmAsync(target, ProcessControlKind.ForceTerminate, _lifetime.Token);
            if (_stopped) return;
            if (!confirmed) { Status = "Operazione annullata: nessuna richiesta di terminazione inviata."; return; }
            var result = await session.ExecuteAsync(true, _lifetime.Token);
            if (!_stopped)
            {
                Status = $"{target.Name} · PID {target.Identity.ProcessId}: {result.Message}";
                _monitor.Refresh();
            }
        }
        catch (OperationCanceledException) { if (!_stopped) Status = "Operazione annullata prima dell'invio della richiesta."; }
        catch (Exception error) { if (!_stopped) Status = "Operazione non riuscita; uscita non confermata: " + error.Message; }
        finally { _active = null; active.TrySetResult(); SelectionChanged(); }
    }
    internal void ResumeActions() { if (_stopped) { _lifetime = new(); _stopped = false; SelectionChanged(); } }
    internal async Task StopAsync()
    {
        if (!_stopped) { _stopped = true; _lifetime.Cancel(); }
        if (_active is { } active) await active.Task.ConfigureAwait(false);
        _lifetime.Dispose();
    }
}
