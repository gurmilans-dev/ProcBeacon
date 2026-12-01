using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using ProcBeacon.App.Models;
using ProcBeacon.App.ViewModels;

namespace ProcBeacon.App.Views;

/// <summary>One drawing visual per chart; at most 121 points, with real time spacing and explicit gaps.</summary>
public sealed class TimeSeriesChart : FrameworkElement
{
    private static DependencyProperty BrushProperty(string name) => DependencyProperty.Register(name, typeof(Brush), typeof(TimeSeriesChart),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PrimarySeriesBrushProperty = BrushProperty("PrimarySeriesBrush");
    public static readonly DependencyProperty SecondarySeriesBrushProperty = BrushProperty("SecondarySeriesBrush");
    public static readonly DependencyProperty AxisBrushProperty = BrushProperty("AxisBrush");
    public static readonly DependencyProperty GridBrushProperty = BrushProperty("GridBrush");
    public static readonly DependencyProperty HistoryProperty = DependencyProperty.Register(nameof(History), typeof(PerformanceHistory),
        typeof(TimeSeriesChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, HistoryChanged));
    public static readonly DependencyProperty MetricProperty = DependencyProperty.Register(nameof(Metric), typeof(ChartMetric),
        typeof(TimeSeriesChart), new FrameworkPropertyMetadata(ChartMetric.Cpu, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty CompactAxesProperty = DependencyProperty.Register(nameof(CompactAxes), typeof(bool),
        typeof(TimeSeriesChart), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public PerformanceHistory? History { get => (PerformanceHistory?)GetValue(HistoryProperty); set => SetValue(HistoryProperty, value); }
    public ChartMetric Metric { get => (ChartMetric)GetValue(MetricProperty); set => SetValue(MetricProperty, value); }
    public bool CompactAxes { get => (bool)GetValue(CompactAxesProperty); set => SetValue(CompactAxesProperty, value); }
    private PerformanceHistory? _subscribed;
    public TimeSeriesChart()
    {
        SetResourceReference(PrimarySeriesBrushProperty, "ChartPrimaryBrush");
        SetResourceReference(SecondarySeriesBrushProperty, "ChartSecondaryBrush");
        SetResourceReference(AxisBrushProperty, "SecondaryBrush");
        SetResourceReference(GridBrushProperty, "BorderBrush");
        Loaded += (_, _) => UpdateSubscription();
        Unloaded += (_, _) => Detach();
        IsVisibleChanged += (_, _) => UpdateSubscription();
        ClipToBounds = true;
    }
    private static void HistoryChanged(DependencyObject source, DependencyPropertyChangedEventArgs args)
    {
        ((TimeSeriesChart)source).UpdateSubscription();
    }
    private void UpdateSubscription()
    {
        Detach();
        if (!IsLoaded || !IsVisible) return;
        _subscribed = History;
        if (_subscribed is not null) _subscribed.Changed += Changed;
        InvalidateVisual();
    }
    private void Detach() { if (_subscribed is not null) _subscribed.Changed -= Changed; _subscribed = null; }
    private void Changed(object? sender, EventArgs e) => InvalidateVisual();
    protected override AutomationPeer OnCreateAutomationPeer() => new ChartPeer(this);
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth < 100 || ActualHeight < 60) return;
        double inset = CompactAxes ? 22 : 40;
        double verticalInset = CompactAxes ? (ActualHeight < 80 ? 16 : 18) : 24;
        var plot = new Rect(inset, verticalInset, ActualWidth - inset - 1, ActualHeight - verticalInset * 2);
        var muted = (Brush)GetValue(AxisBrushProperty);
        var grid = new Pen((Brush)GetValue(GridBrushProperty), 1);
        int divisions = CompactAxes ? 2 : 4;
        for (int line = 0; line <= divisions; line++)
        {
            double y = plot.Top + plot.Height * line / divisions;
            dc.DrawLine(grid, new(plot.Left, y), new(plot.Right, y));
        }
        bool percent = Metric is ChartMetric.Cpu or ChartMetric.Memory;
        double max = percent ? 100 : Math.Max(1, History?.SelectMany(point => new[] { Value(point, false), Value(point, true) }).Max() ?? 1);
        Label(percent ? "100%" : MetricText.Bytes(max) + "/s", 0, 0);
        Label("0", CompactAxes ? 6 : 16, plot.Bottom - 14);
        Label("−120 s", plot.Left, plot.Bottom + 4);
        Label("ultimo", plot.Right, plot.Bottom + 4, alignRight: true);
        if (History is not { Count: > 0 } history || !history.Any(point => Value(point, false) is not null || Value(point, true) is not null))
        { Label("Nessun campione valido", plot.Left + 16, plot.Top + plot.Height / 2 - 8); return; }
        Draw(false, (Brush)GetValue(PrimarySeriesBrushProperty));
        if (!percent) Draw(true, (Brush)GetValue(SecondarySeriesBrushProperty));

        void Draw(bool secondary, Brush brush)
        {
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                bool connected = false; long? previous = null;
                foreach (var point in history)
                {
                    var value = Value(point, secondary);
                    if (value is null || !double.IsFinite(value.Value) || value < 0) { connected = false; previous = null; continue; }
                    double age = Stopwatch.GetElapsedTime(point.Timestamp, history[^1].Timestamp).TotalSeconds;
                    if (age > 120 || age < 0) { connected = false; continue; }
                    if (point.BreakBefore || previous is { } stamp && Stopwatch.GetElapsedTime(stamp, point.Timestamp) > TimeSpan.FromSeconds(5)) connected = false;
                    var position = new Point(plot.Right - age / 120 * plot.Width, plot.Bottom - Math.Clamp(value.Value / max, 0, 1) * plot.Height);
                    if (!connected) context.BeginFigure(position, false, false); else context.LineTo(position, true, false);
                    connected = true; previous = point.Timestamp;
                }
            }
            geometry.Freeze();
            var pen = new Pen(brush, 1.7);
            if (secondary) pen.DashStyle = DashStyles.Dash;
            dc.DrawGeometry(null, pen, geometry);
        }
        void Label(string text, double x, double y, bool alignRight = false)
        {
            var label = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), CompactAxes ? 11 : 12, muted, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(label, new(alignRight ? x - label.Width : x, y));
        }
    }
    private double? Value(PerformancePoint point, bool secondary) => Metric switch
    {
        ChartMetric.Cpu => secondary ? null : point.Cpu,
        ChartMetric.Memory => secondary ? null : point.Memory,
        ChartMetric.Disk => secondary ? point.DiskWrite : point.DiskRead,
        _ => secondary ? point.Send : point.Receive
    };
    private sealed class ChartPeer(TimeSeriesChart owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => nameof(TimeSeriesChart);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
        protected override string GetHelpTextCore() => "Storico degli ultimi 120 secondi. Le interruzioni indicano campioni mancanti; valori e stato sono disponibili nel pannello.";
    }
}
