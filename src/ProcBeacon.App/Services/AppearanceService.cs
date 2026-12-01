using System.IO;
using System.Security;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Win32;

namespace ProcBeacon.App.Services;

public enum AppearanceMode { System, Light, Dark }
public readonly record struct AppearanceEnvironment(bool HighContrast, bool Light);

/// <summary>App-only presentation preference. Never serializes observed data or changes Windows settings.</summary>
public sealed class AppearanceService : ObservableObject
{
    private readonly ResourceDictionary _resources;
    private readonly Func<AppearanceEnvironment> _environment;
    private readonly string? _file;
    private ResourceDictionary? _palette;
    private AppearanceMode _mode;
    private string _status = "";
    private bool _canSave = true;
    public AppearanceService(ResourceDictionary resources, Func<AppearanceEnvironment> environment, string? file = null)
    {
        _resources = resources; _environment = environment; _file = file;
        if (file is not null)
        {
            try
            {
                if (File.Exists(file))
                {
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 2048);
                    if (stream.Length > 2048) throw new InvalidDataException();
                    var preference = JsonSerializer.Deserialize<Preference>(stream);
                    if (preference is not { Version: 1 } || !Enum.IsDefined(preference.Mode)) throw new InvalidDataException();
                    _mode = preference.Mode;
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or SecurityException)
            { _canSave = false; Status = "Preferenza non leggibile: Automatico attivo. File conservato; scelta valida per questa apertura."; }
        }
        Refresh();
    }
    public AppearanceMode Mode => _mode;
    public string EffectiveTheme { get; private set; } = "";
    public bool IsDark { get; private set; }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public static string DefaultFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProcBeacon", "appearance.json");
    public void Select(AppearanceMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        _mode = mode; OnPropertyChanged(nameof(Mode)); Refresh();
        if (_file is null) return;
        if (!_canSave) { Status = "Aspetto applicato per questa apertura. Preferenza non salvata; file conservato."; return; }
        string? temporary = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
            temporary = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Preference(1, mode)));
            File.Move(temporary, _file, true); temporary = null;
            Status = "Aspetto salvato. Le impostazioni Windows restano invariate.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        { Status = "Aspetto applicato per questa apertura; preferenza non salvata."; }
        finally { if (temporary is not null) try { File.Delete(temporary); } catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { } }
    }
    public void Refresh()
    {
        var system = _environment();
        bool dark = Mode == AppearanceMode.Dark || Mode == AppearanceMode.System && !system.Light;
        var next = system.HighContrast ? HighContrastPalette() : new ResourceDictionary
        { Source = new Uri($"/ProcBeacon.App;component/Themes/Palettes/{(dark ? "Dark" : "Light")}.xaml", UriKind.Relative) };
        // Add first so DynamicResource never passes through a missing palette.
        _resources.MergedDictionaries.Add(next);
        if (_palette is not null) _resources.MergedDictionaries.Remove(_palette);
        _palette = next;
        IsDark = !system.HighContrast && dark;
        EffectiveTheme = system.HighContrast ? "Contrasto elevato Windows" : dark ? "Scuro" : "Chiaro";
        OnPropertyChanged(nameof(EffectiveTheme)); OnPropertyChanged(nameof(IsDark));
    }
    public static AppearanceEnvironment ReadWindows()
    {
        bool light = true;
        try { light = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is not int value || value != 0; }
        catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException) { }
        return new(SystemParameters.HighContrast, light);
    }
    private static ResourceDictionary HighContrastPalette()
    {
        var result = new ResourceDictionary();
        void Set(Color color, params object[] keys) { foreach (var key in keys) { var brush = new SolidColorBrush(color); brush.Freeze(); result[key] = brush; } }
        Set(SystemColors.WindowColor, "CanvasBrush", "SidebarBrush", "SurfaceBrush", "RowAlternateBrush", "WarningSurfaceBrush", "InactiveSelectionBrush", "HoverBrush", "PressedBrush", SystemColors.WindowBrushKey, SystemColors.ControlBrushKey);
        Set(SystemColors.WindowTextColor, "TextBrush", "SecondaryBrush", "MutedBrush", "BorderBrush", "ControlBorderBrush", "ErrorBrush", "WarningBrush", "SuccessBrush", "ChartPrimaryBrush", "ChartSecondaryBrush", "ScrollThumbBrush", SystemColors.WindowTextBrushKey, SystemColors.ControlTextBrushKey);
        Set(SystemColors.HighlightColor, "PrimaryBrush", "PrimaryHoverBrush", "PrimaryPressedBrush", "AccentHoverBrush", "AccentPressedBrush", "AccentSurfaceBrush", SystemColors.HighlightBrushKey);
        Set(SystemColors.HighlightTextColor, "OnAccentBrush", "SelectedTextBrush", SystemColors.HighlightTextBrushKey);
        Set(SystemColors.HotTrackColor, "AccentBrush", "InformationBrush", "FocusBrush");
        Set(SystemColors.GrayTextColor, "DisabledBrush", SystemColors.GrayTextBrushKey);
        return result;
    }
    private sealed record Preference(int Version, AppearanceMode Mode);
}
