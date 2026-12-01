using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace ProcBeacon.App.Views;

/// <summary>Presentation-only table/detail host. Uses the native splitter and preserves each orientation's size.</summary>
public sealed class InspectorWorkbench : Grid
{
    public static readonly DependencyProperty MainContentProperty = DependencyProperty.Register(nameof(MainContent), typeof(UIElement), typeof(InspectorWorkbench),
        new PropertyMetadata(null, (d, e) => ((InspectorWorkbench)d)._main.Child = (UIElement?)e.NewValue));
    public static readonly DependencyProperty InspectorContentProperty = DependencyProperty.Register(nameof(InspectorContent), typeof(UIElement), typeof(InspectorWorkbench),
        new PropertyMetadata(null, (d, e) => ((InspectorWorkbench)d)._detail.Child = (UIElement?)e.NewValue));
    public static readonly DependencyProperty IsInspectorOpenProperty = DependencyProperty.Register(nameof(IsInspectorOpen), typeof(bool), typeof(InspectorWorkbench),
        new PropertyMetadata(true, Changed));
    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(nameof(IsCompact), typeof(bool), typeof(InspectorWorkbench),
        new PropertyMetadata(false, Changed));
    public static readonly DependencyProperty WideInspectorProperty = DependencyProperty.Register(nameof(WideInspector), typeof(bool), typeof(InspectorWorkbench),
        new PropertyMetadata(false, Changed));
    private readonly Border _main = new() { ClipToBounds = true };
    private readonly Border _detail = new() { ClipToBounds = true };
    private readonly GridSplitter _splitter = new() { ResizeBehavior = GridResizeBehavior.PreviousAndNext, KeyboardIncrement = 16, DragIncrement = 1, Focusable = true };
    private double _width = 320, _wideWidth = 560, _height = 200, _wideHeight = 240;
    private bool _lastCompact, _lastOpen, _lastWide;
    public UIElement? MainContent { get => (UIElement?)GetValue(MainContentProperty); set => SetValue(MainContentProperty, value); }
    public UIElement? InspectorContent { get => (UIElement?)GetValue(InspectorContentProperty); set => SetValue(InspectorContentProperty, value); }
    public bool IsInspectorOpen { get => (bool)GetValue(IsInspectorOpenProperty); set => SetValue(IsInspectorOpenProperty, value); }
    public bool IsCompact { get => (bool)GetValue(IsCompactProperty); set => SetValue(IsCompactProperty, value); }
    public bool WideInspector { get => (bool)GetValue(WideInspectorProperty); set => SetValue(WideInspectorProperty, value); }
    public InspectorWorkbench()
    {
        ClipToBounds = true;
        for (int i = 0; i < 3; i++) { RowDefinitions.Add(new()); ColumnDefinitions.Add(new()); }
        Children.Add(_main); Children.Add(_splitter); Children.Add(_detail);
        _detail.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        _splitter.SetResourceReference(BackgroundProperty, "BorderBrush");
        _splitter.SetResourceReference(FocusVisualStyleProperty, "KeyboardFocus");
        AutomationProperties.SetName(_splitter, "Ridimensiona inspector");
        _splitter.DragCompleted += (_, _) => CaptureSize();
        _splitter.KeyUp += (_, _) => CaptureSize();
        SizeChanged += (_, _) => LayoutPanels();
        LayoutPanels();
    }
    private static void Changed(DependencyObject source, DependencyPropertyChangedEventArgs args)
    { var host = (InspectorWorkbench)source; host.CaptureSize(); host.LayoutPanels(); }
    private void CaptureSize()
    {
        if (!_lastOpen) return;
        if (_lastCompact && RowDefinitions[2].ActualHeight >= 160)
        { if (_lastWide) _wideHeight = RowDefinitions[2].ActualHeight; else _height = RowDefinitions[2].ActualHeight; }
        else if (!_lastCompact && ColumnDefinitions[2].ActualWidth >= 280)
        { if (_lastWide) _wideWidth = ColumnDefinitions[2].ActualWidth; else _width = ColumnDefinitions[2].ActualWidth; }
    }
    private void LayoutPanels()
    {
        if (RowDefinitions.Count != 3) return;
        bool side = IsInspectorOpen && !IsCompact, bottom = IsInspectorOpen && IsCompact;
        ColumnDefinitions[0].MinWidth = side ? 320 : 0;
        ColumnDefinitions[2].MinWidth = side ? 280 : 0;
        ColumnDefinitions[2].MaxWidth = side ? Math.Max(280, Math.Min(WideInspector ? 720 : 520, ActualWidth * (WideInspector ? .65 : .48))) : double.PositiveInfinity;
        RowDefinitions[0].MinHeight = bottom ? 128 : 0;
        RowDefinitions[2].MinHeight = bottom ? 160 : 0;
        RowDefinitions[2].MaxHeight = bottom ? Math.Max(160, Math.Min(320, Math.Min(ActualHeight * .60, ActualHeight - 133))) : double.PositiveInfinity;
        RowDefinitions[0].Height = new(1, GridUnitType.Star);
        RowDefinitions[1].Height = new(bottom ? 5 : 0);
        RowDefinitions[2].Height = new(bottom ? Math.Clamp(WideInspector ? _wideHeight : _height, 160, RowDefinitions[2].MaxHeight) : 0);
        ColumnDefinitions[0].Width = new(1, GridUnitType.Star);
        ColumnDefinitions[1].Width = new(side ? 5 : 0);
        ColumnDefinitions[2].Width = new(side ? Math.Clamp(WideInspector ? _wideWidth : _width, 280, Math.Min(ColumnDefinitions[2].MaxWidth, Math.Max(280, ActualWidth - 325))) : 0);
        _detail.Visibility = _splitter.Visibility = IsInspectorOpen ? Visibility.Visible : Visibility.Collapsed;
        SetRow(_detail, bottom ? 2 : 0); SetColumn(_detail, bottom ? 0 : 2);
        SetColumnSpan(_detail, bottom ? 3 : 1); SetRowSpan(_detail, side ? 3 : 1);
        SetRow(_splitter, bottom ? 1 : 0); SetColumn(_splitter, bottom ? 0 : 1);
        SetColumnSpan(_splitter, bottom ? 3 : 1); SetRowSpan(_splitter, side ? 3 : 1);
        _splitter.HorizontalAlignment = HorizontalAlignment.Stretch; _splitter.VerticalAlignment = VerticalAlignment.Stretch;
        _splitter.ResizeDirection = bottom ? GridResizeDirection.Rows : GridResizeDirection.Columns;
        AutomationProperties.SetHelpText(_splitter, bottom ? "Usa Su e Giù per ridimensionare; F4 comprime i dettagli." : "Usa Sinistra e Destra per ridimensionare; F4 chiude i dettagli.");
        _lastCompact = IsCompact; _lastOpen = IsInspectorOpen; _lastWide = WideInspector;
    }
}
