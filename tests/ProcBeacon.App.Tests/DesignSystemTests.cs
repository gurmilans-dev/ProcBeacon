using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ProcBeacon.App.Tests;

public sealed class DesignSystemTests
{
    [Theory]
    [InlineData("TextBrush", "CanvasBrush", 4.5)]
    [InlineData("SecondaryBrush", "SurfaceBrush", 4.5)]
    [InlineData("MutedBrush", "SurfaceBrush", 4.5)]
    [InlineData("DisabledBrush", "SidebarBrush", 4.5)]
    [InlineData("TextBrush", "AccentSurfaceBrush", 4.5)]
    [InlineData("OnAccentBrush", "PrimaryBrush", 4.5)]
    [InlineData("OnAccentBrush", "PrimaryPressedBrush", 4.5)]
    [InlineData("WarningBrush", "SurfaceBrush", 4.5)]
    [InlineData("ErrorBrush", "SurfaceBrush", 4.5)]
    [InlineData("SuccessBrush", "SurfaceBrush", 4.5)]
    [InlineData("ChartPrimaryBrush", "CanvasBrush", 3)]
    [InlineData("ChartSecondaryBrush", "CanvasBrush", 3)]
    [InlineData("ControlBorderBrush", "SurfaceBrush", 3)]
    [InlineData("FocusBrush", "HoverBrush", 3)]
    public Task SemanticPairsKeepContrast(string foreground, string background, double minimum) => Sta.Run(() =>
    {
        foreach (string theme in new[] { "Dark", "Light" })
        {
        var resources = Theme(theme);
        double first = Luminance(((SolidColorBrush)resources[foreground]).Color);
        double second = Luminance(((SolidColorBrush)resources[background]).Color);
        Assert.True((Math.Max(first, second) + .05) / (Math.Min(first, second) + .05) >= minimum, $"{theme}: {foreground}/{background}");
        }
    });

    [Fact]
    public Task TemplatesRetainNativePartsAndTableVirtualization() => Sta.Run(() =>
    {
        var root = new Grid(); root.Resources.MergedDictionaries.Add(Theme());
        var search = new TextBox(); var filter = new ComboBox(); var table = new DataGrid();
        root.Children.Add(search); root.Children.Add(filter); root.Children.Add(table);
        root.Measure(new Size(800, 400)); root.Arrange(new Rect(0,0,800,400));
        Assert.NotNull(search.Template.FindName("PART_ContentHost", search));
        Assert.NotNull(filter.Template.FindName("PART_Popup", filter));
        Assert.True(table.EnableRowVirtualization && table.EnableColumnVirtualization);
        Assert.Equal(VirtualizationMode.Recycling, VirtualizingPanel.GetVirtualizationMode(table));
        Assert.True(ScrollViewer.GetCanContentScroll(table));
        Assert.Equal(32, table.RowHeight);
        Assert.NotNull(filter.FocusVisualStyle);
        Assert.NotNull(root.FindResource("PrimaryButton"));
        Assert.NotNull(root.FindResource("IconButton"));
    });

    private static ResourceDictionary Theme(string name = "Dark")
    {
        // Initialize WPF's application resource package even when this test runs
        // before DesktopLayoutTests. No Application instance or window is created.
        _ = Application.Current;
        return new() { Source = new Uri($"/ProcBeacon.App;component/Themes/{name}.xaml", UriKind.Relative) };
    }
    private static double Luminance(Color color)
    {
        static double Linear(byte channel) { double value = channel / 255.0; return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4); }
        return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
    }
}
