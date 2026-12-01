using System.Windows;
using ProcBeacon.Core.Actions;

namespace ProcBeacon.App.Views;

public partial class ProcessConfirmationWindow : Window
{
    public ProcessConfirmationWindow(ProcessActionTarget target) { InitializeComponent(); DataContext = target; }
    private void OnContentRendered(object? sender, EventArgs e) => CancelButton.Focus();
    private void OnConfirm(object sender, RoutedEventArgs e) { if (Acknowledgement.IsChecked == true) DialogResult = true; }
}
