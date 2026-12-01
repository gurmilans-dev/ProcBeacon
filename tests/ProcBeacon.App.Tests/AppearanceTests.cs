using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ProcBeacon.App.Services;

namespace ProcBeacon.App.Tests;

public sealed class AppearanceTests
{
    [Fact]
    public Task AutomaticManualAndHighContrastUpdateExistingDynamicResources() => Sta.Run(() =>
    {
        _ = Application.Current;
        var resources = new ResourceDictionary();
        resources.MergedDictionaries.Add(new() { Source = new Uri("/ProcBeacon.App;component/Themes/Dark.xaml", UriKind.Relative) });
        var root = new Grid { Resources = resources };
        var text = new TextBlock(); text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush"); root.Children.Add(text);
        root.Measure(new Size(300, 100)); root.Arrange(new Rect(0, 0, 300, 100));
        var environment = new AppearanceEnvironment(false, true);
        var appearance = new AppearanceService(resources, () => environment);
        Settle();
        Assert.Equal("Chiaro", appearance.EffectiveTheme);
        Assert.Equal(Color.FromRgb(32, 38, 43), ((SolidColorBrush)text.Foreground).Color);
        appearance.Select(AppearanceMode.Dark);
        Settle();
        Assert.Equal(Color.FromRgb(237, 240, 242), ((SolidColorBrush)text.Foreground).Color);
        appearance.Refresh(); Settle(); Assert.Equal("Scuro", appearance.EffectiveTheme);
        environment = new(true, true); appearance.Refresh(); Settle();
        Assert.Equal("Contrasto elevato Windows", appearance.EffectiveTheme);
        Assert.Equal(SystemColors.WindowTextColor, ((SolidColorBrush)text.Foreground).Color);
        environment = new(false, true); appearance.Refresh(); Settle();
        Assert.Equal("Scuro", appearance.EffectiveTheme); // Manual choice survives system overrides.
        appearance.Select(AppearanceMode.System); Settle(); Assert.Equal("Chiaro", appearance.EffectiveTheme);
        environment = new(false, false); appearance.Refresh(); Settle(); Assert.Equal("Scuro", appearance.EffectiveTheme);
        void Settle() { Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle); root.UpdateLayout(); }
        Assert.Equal(2, resources.MergedDictionaries.Count); // Original controls plus one palette, never accumulating.
    });

    [Fact]
    public Task PreferencePersistsOnlyVersionAndModeAndPreservesUnknownFiles() => Sta.Run(() =>
    {
        _ = Application.Current;
        string directory = Path.Combine(Path.GetTempPath(), "ProcBeacon-Appearance-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, "appearance.json");
        try
        {
            var theme = new AppearanceService(new(), () => new(false, true), file);
            Assert.False(File.Exists(file));
            theme.Select(AppearanceMode.Dark);
            Assert.Equal("{\"Version\":1,\"Mode\":2}", File.ReadAllText(file));
            var restored = new AppearanceService(new(), () => new(false, true), file);
            Assert.Equal(AppearanceMode.Dark, restored.Mode);
            const string unknown = "{\"Version\":42,\"Mode\":2}";
            File.WriteAllText(file, unknown);
            var unsupported = new AppearanceService(new(), () => new(false, true), file);
            Assert.Equal(AppearanceMode.System, unsupported.Mode);
            unsupported.Select(AppearanceMode.Light);
            Assert.Equal(unknown, File.ReadAllText(file));
            Assert.Contains("conservato", unsupported.Status);
            File.WriteAllText(file, new string('x', 2049));
            var oversized = new AppearanceService(new(), () => new(false, true), file);
            oversized.Select(AppearanceMode.Dark);
            Assert.Equal(2049, new FileInfo(file).Length);
        }
        finally { File.Delete(file); Directory.Delete(directory); }
    });
}
