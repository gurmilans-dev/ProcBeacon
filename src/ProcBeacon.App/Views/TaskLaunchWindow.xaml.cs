using System.Text.Json;
using System.Windows;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Sessions;
namespace ProcBeacon.App.Views;
public partial class TaskLaunchWindow : Window
{
    public TaskLaunchWindow(DevelopmentTask definition)
    { InitializeComponent(); PreviewText.Text = $"Task: {definition.Name}\n\nEseguibile: {definition.Executable}\n\nWorking directory: {definition.WorkingDirectory}\n\nArgomenti strutturati (array JSON):\n{JsonSerializer.Serialize(definition.Arguments, new JsonSerializerOptions { WriteIndented = true })}\n\nPiù istanze: {(definition.AllowMultipleInstances ? "consentite, ciascuna con avvio esplicito" : "non consentite mentre il processo gestito è attivo")}\n\nNessuna shell aggiunta da ProcBeacon. I programmi avviati possono a loro volta eseguire codice o generare figli non gestiti."; }
    private void OnLaunch(object sender, RoutedEventArgs args) { if (ConsentBox.IsChecked == true) DialogResult = true; }
}
public sealed class WpfTaskLaunchConfirmation : ITaskLaunchConfirmation
{
    public Task<bool> ConfirmAsync(DevelopmentTask task, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); var dialog = new TaskLaunchWindow(task) { Owner = Application.Current?.MainWindow };
        using var registration = token.Register(() => dialog.Dispatcher.BeginInvoke(new Action(dialog.Close)));
        return Task.FromResult(!token.IsCancellationRequested && dialog.ShowDialog() == true && !token.IsCancellationRequested);
    }
}
