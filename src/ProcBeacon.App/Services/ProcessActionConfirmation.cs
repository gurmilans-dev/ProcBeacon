using System.Windows;
using ProcBeacon.App.Views;
using ProcBeacon.Core.Actions;

namespace ProcBeacon.App.Services;

public interface IProcessActionConfirmation
{
    Task<bool> ConfirmAsync(ProcessActionTarget target, ProcessControlKind kind, CancellationToken cancellationToken);
}

public sealed class WpfProcessActionConfirmation : IProcessActionConfirmation
{
    public Task<bool> ConfirmAsync(ProcessActionTarget target, ProcessControlKind kind, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (kind != ProcessControlKind.ForceTerminate) return Task.FromResult(false);
        var dialog = new ProcessConfirmationWindow(target) { Owner = Application.Current?.MainWindow };
        using var registration = cancellationToken.Register(() => dialog.Dispatcher.BeginInvoke(new Action(dialog.Close)));
        if (cancellationToken.IsCancellationRequested) return Task.FromResult(false);
        return Task.FromResult(dialog.ShowDialog() == true && !cancellationToken.IsCancellationRequested);
    }
}
