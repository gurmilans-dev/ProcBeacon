using System.Windows;
using Microsoft.Win32;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Workspaces;

namespace ProcBeacon.App.Views;

public sealed class WpfWorkspaceEditor : IWorkspaceEditor
{
    public WorkspaceRegistration? Edit(WorkspaceRegistration? registration)
    {
        var window = new WorkspaceRegistrationWindow(registration);
        if (Application.Current?.MainWindow is { IsVisible: true } owner) window.Owner = owner;
        return window.ShowDialog() == true ? window.Result : null;
    }
}
public partial class WorkspaceRegistrationWindow : Window
{
    private readonly WorkspaceRegistration? _original;
    public WorkspaceRegistration? Result { get; private set; }
    public WorkspaceRegistrationWindow(WorkspaceRegistration? original)
    {
        InitializeComponent(); _original = original;
        WorkspaceName.Text = original?.Name ?? ""; WorkspaceDirectory.Text = original?.Directory ?? "";
        ServiceDefinitions.Text = string.Join(Environment.NewLine, original?.Services.Select(s => $"{s.Name} | {s.RelativeDirectory}") ?? []);
    }
    private void Browse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Scegli la cartella del workspace", Multiselect = false };
        if (dialog.ShowDialog(this) == true) WorkspaceDirectory.Text = dialog.FolderName;
    }
    private void Save(object sender, RoutedEventArgs e)
    {
        var services = new List<WorkspaceService>();
        foreach (string line in ServiceDefinitions.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.Split('|');
            if (parts.Length != 2)
            {
                ValidationMessage.Text = "Per ogni servizio inserisci Nome | cartella relativa.";
                ServiceDefinitions.Focus();
                ServiceDefinitions.BringIntoView();
                return;
            }
            string name = parts[0].Trim(), path = parts[1].Trim();
            Guid id = _original?.Services.FirstOrDefault(s => s.RelativeDirectory == path)?.Id ?? Guid.NewGuid();
            services.Add(new(id, name, path));
        }
        var registration = new WorkspaceRegistration(_original?.Id ?? Guid.NewGuid(), WorkspaceName.Text.Trim(), WorkspaceDirectory.Text.Trim().TrimEnd('\\'), services.ToArray());
        string? error = WorkspaceRules.Validate(new(1, false, [registration]));
        if (error is not null) { ValidationMessage.Text = error; return; }
        Result = registration; DialogResult = true;
    }
}
