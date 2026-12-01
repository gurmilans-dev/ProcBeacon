using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ProcBeacon.App.Views;

namespace ProcBeacon.App.Tests;

public sealed class InspectorWorkbenchTests
{
    [Fact]
    public Task LayoutCollapseAndOrientationPreserveUsefulDataAndPanelSizes() => Sta.Run(() =>
    {
        var host = new InspectorWorkbench { MainContent = new DataGrid(), InspectorContent = new TextBlock { Text = "Selected identity" } };
        void Layout(double width, double height) { host.Measure(new(width, height)); host.Arrange(new Rect(0, 0, width, height)); host.UpdateLayout(); }
        Layout(1080, 600);
        Assert.Equal(320, host.ColumnDefinitions[2].ActualWidth);
        Assert.True(host.ColumnDefinitions[0].ActualWidth >= 700);
        var splitter = Assert.Single(host.Children.OfType<GridSplitter>());
        Assert.True(splitter.Focusable); Assert.Equal("Ridimensiona inspector", AutomationProperties.GetName(splitter));
        host.ColumnDefinitions[2].Width = new(420); Layout(1080, 600);
        host.IsInspectorOpen = false; Layout(1080, 600);
        Assert.Equal(1080, host.ColumnDefinitions[0].ActualWidth);
        host.IsInspectorOpen = true; Layout(1080, 600);
        Assert.Equal(420, host.ColumnDefinitions[2].ActualWidth);
        host.IsCompact = true; Layout(780, 400);
        Assert.True(host.RowDefinitions[0].ActualHeight >= 115);
        Assert.InRange(host.RowDefinitions[2].ActualHeight, 160, 200);
        Assert.Equal(GridResizeDirection.Rows, splitter.ResizeDirection);
        host.IsCompact = false; Layout(1080, 600);
        Assert.Equal(420, host.ColumnDefinitions[2].ActualWidth);
        host.WideInspector = true; Layout(1080, 600); Assert.Equal(560, host.ColumnDefinitions[2].ActualWidth);
        host.ColumnDefinitions[2].Width = new(600); Layout(1080, 600);
        host.WideInspector = false; Layout(1080, 600); Assert.Equal(420, host.ColumnDefinitions[2].ActualWidth);
        host.WideInspector = true; Layout(1080, 600); Assert.Equal(600, host.ColumnDefinitions[2].ActualWidth);
        host.IsCompact = true; Layout(780, 400); Assert.Equal(240, host.RowDefinitions[2].ActualHeight);
        host.IsInspectorOpen = false; Layout(780, 400); Assert.Equal(400, host.RowDefinitions[0].ActualHeight);
        host.IsInspectorOpen = true; Layout(780, 400); Assert.Equal(240, host.RowDefinitions[2].ActualHeight);
    });
}
