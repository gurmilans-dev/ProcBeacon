using System.Text.Json;
using System.Windows;
using ProcBeacon.App.ViewModels;
using ProcBeacon.Core.Sessions;
using ProcBeacon.Core.Workspaces;
namespace ProcBeacon.App.Views;
public partial class TaskDefinitionWindow : Window
{
    private readonly DevelopmentTask? _original;
    public DevelopmentTask? Result { get; private set; }
    public TaskDefinitionWindow(DevelopmentTask? task, IReadOnlyList<WorkspaceRegistration> workspaces, Guid? selectedWorkspace)
    {
        InitializeComponent(); _original = task;
        WorkspaceField.ItemsSource = workspaces; WorkspaceField.SelectedItem = workspaces.FirstOrDefault(w => w.Id == (task?.WorkspaceId ?? selectedWorkspace)) ?? workspaces.FirstOrDefault();
        NameField.Text = task?.Name ?? ""; ExecutableField.Text = task?.Executable ?? "";
        DirectoryField.Text = task?.WorkingDirectory ?? (WorkspaceField.SelectedItem as WorkspaceRegistration)?.Directory ?? "";
        ArgumentsField.Text = JsonSerializer.Serialize(task?.Arguments ?? [], new JsonSerializerOptions { WriteIndented = true }); MultipleField.IsChecked = task?.AllowMultipleInstances ?? false;
    }
    private void OnSave(object sender, RoutedEventArgs args)
    {
        if (WorkspaceField.SelectedItem is not WorkspaceRegistration workspace) { ErrorText.Text = "Seleziona un workspace registrato."; return; }
        try
        {
            var arguments = JsonSerializer.Deserialize<string[]>(ArgumentsField.Text, new JsonSerializerOptions { MaxDepth = 8 });
            var task = new DevelopmentTask(_original?.Id ?? Guid.NewGuid(), workspace.Id, NameField.Text.Trim(), ExecutableField.Text.Trim(), arguments!, DirectoryField.Text.Trim(), MultipleField.IsChecked == true);
            if (DevelopmentTaskRules.Validate(task) is { } error) { ErrorText.Text = error; return; }
            Result = DevelopmentTaskRules.Freeze(task); DialogResult = true;
        }
        catch (JsonException)
        {
            ErrorText.Text = "Argomenti non validi: usa un array JSON di stringhe, per esempio [\"C:\\\\project\\\\server.cjs\", \"--watch\"].";
            ArgumentsField.Focus();
            ArgumentsField.BringIntoView();
        }
    }
}
public sealed class WpfTaskDefinitionEditor : ITaskDefinitionEditor
{
    public DevelopmentTask? Edit(DevelopmentTask? task, IReadOnlyList<WorkspaceRegistration> workspaces, Guid? selectedWorkspace)
    { var dialog = new TaskDefinitionWindow(task, workspaces, selectedWorkspace) { Owner = Application.Current?.MainWindow }; return dialog.ShowDialog() == true ? dialog.Result : null; }
}
