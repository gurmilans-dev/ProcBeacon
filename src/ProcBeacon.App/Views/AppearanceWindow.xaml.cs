using System.Windows;
using System.Windows.Controls;
using ProcBeacon.App.Services;

namespace ProcBeacon.App.Views;

public partial class AppearanceWindow : Window
{
    private readonly AppearanceService _appearance;
    public AppearanceWindow(AppearanceService appearance)
    {
        _appearance = appearance;
        InitializeComponent(); DataContext = appearance;
        ThemeChoice.SelectedValue = appearance.Mode.ToString();
    }
    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThemeChoice.SelectedValue is string value && Enum.TryParse<AppearanceMode>(value, out var mode) && _appearance.Mode != mode)
            _appearance.Select(mode);
    }
}
