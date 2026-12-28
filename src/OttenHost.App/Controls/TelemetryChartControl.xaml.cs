using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using OttenHost.Core.Models;

namespace OttenHost.Controls;

public partial class TelemetryChartControl : UserControl
{
    public static readonly DependencyProperty ChartTitleProperty =
        DependencyProperty.Register(nameof(ChartTitle), typeof(string), typeof(TelemetryChartControl),
            new PropertyMetadata(string.Empty, (d, _) => ((TelemetryChartControl)d).UpdateHeader()));

    public static readonly DependencyProperty ValueDisplayProperty =
        DependencyProperty.Register(nameof(ValueDisplay), typeof(string), typeof(TelemetryChartControl),
            new PropertyMetadata("-", (d, _) => ((TelemetryChartControl)d).UpdateHeader()));

    public static readonly DependencyProperty StrokeColorHexProperty =
        DependencyProperty.Register(nameof(StrokeColorHex), typeof(string), typeof(TelemetryChartControl),
            new PropertyMetadata("#3B82F6", (d, _) => ((TelemetryChartControl)d).RenderChart()));

    public static readonly DependencyProperty FixedMaxValueProperty =
        DependencyProperty.Register(nameof(FixedMaxValue), typeof(double?), typeof(TelemetryChartControl),
            new PropertyMetadata(null, (d, _) => ((TelemetryChartControl)d).RenderChart()));

    public static readonly DependencyProperty UnitSuffixProperty =
        DependencyProperty.Register(nameof(UnitSuffix), typeof(string), typeof(TelemetryChartControl),
            new PropertyMetadata(string.Empty, (d, _) => ((TelemetryChartControl)d).RenderChart()));

    public static readonly DependencyProperty ValuesProperty =
        DependencyProperty.Register(nameof(Values), typeof(IReadOnlyList<double>), typeof(TelemetryChartControl),
            new PropertyMetadata(null, (d, _) => ((TelemetryChartControl)d).RenderChart()));

    public string ChartTitle
    {
        get => (string)GetValue(ChartTitleProperty);
        set => SetValue(ChartTitleProperty, value);
    }

    public string ValueDisplay
    {
        get => (string)GetValue(ValueDisplayProperty);
        set => SetValue(ValueDisplayProperty, value);
    }

    public string StrokeColorHex
    {
        get => (string)GetValue(StrokeColorHexProperty);
        set => SetValue(StrokeColorHexProperty, value);
    }

    public double? FixedMaxValue
    {
        get => (double?)GetValue(FixedMaxValueProperty);
        set => SetValue(FixedMaxValueProperty, value);
    }

    public string UnitSuffix
    {
        get => (string)GetValue(UnitSuffixProperty);
        set => SetValue(UnitSuffixProperty, value);
    }

    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public TelemetryChartControl()
    {
        InitializeComponent();
        UpdateHeader();
    }

    private void UpdateHeader()
    {
        TitleText.Text = ChartTitle;
        CurrentValueText.Text = ValueDisplay;
    }

    private void ChartCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RenderChart();

    private void RenderChart()
    {
        ChartCanvas.Children.Clear();
        var data = Values;
        var stats = TelemetryStats.Compute(data);
        if (data is null || !stats.HasData)
        {
            EmptyHintText.Visibility = Visibility.Visible;
            StatsFooterPanel.Visibility = Visibility.Collapsed;
            return;
        }

        EmptyHintText.Visibility = Visibility.Collapsed;
        StatsFooterPanel.Visibility = Visibility.Visible;
        MinValueRun.Text = FormatStatValue(stats.Min, UnitSuffix);
        AvgValueRun.Text = FormatStatValue(stats.Avg, UnitSuffix);
        PeakValueRun.Text = FormatStatValue(stats.Peak, UnitSuffix);

        var w = ChartCanvas.ActualWidth;
        var h = ChartCanvas.ActualHeight;
        if (w <= 8 || h <= 8)
            return;

        // Horizontal subtle gridlines
        var gridBrush = new SolidColorBrush(Color.FromArgb(40, 148, 163, 184));
        foreach (var frac in new[] { 0.25, 0.5, 0.75 })
        {
            var y = h * frac;
            ChartCanvas.Children.Add(new Line
            {
                X1 = 0,
                X2 = w,
                Y1 = y,
                Y2 = y,
                Stroke = gridBrush,
                StrokeThickness = 1,
                StrokeDashArray = [3, 3]
            });
        }

        var color = ParseColor(StrokeColorHex);
        var strokeBrush = new SolidColorBrush(color);
        var fillBrush = new SolidColorBrush(Color.FromArgb(45, color.R, color.G, color.B));

        var maxVal = FixedMaxValue ?? Math.Max(1.0, stats.Peak * 1.15);
        if (maxVal <= 0) maxVal = 1.0;

        const double padY = 8;
        var plotH = Math.Max(10, h - padY * 2);

        var linePoints = new PointCollection(data.Count);
        var areaPoints = new PointCollection(data.Count + 2);

        for (int i = 0; i < data.Count; i++)
        {
            var raw = double.IsFinite(data[i]) ? data[i] : 0;
            var x = data.Count == 1 ? w : i * w / (data.Count - 1);
            var clamped = Math.Clamp(raw, 0, maxVal);
            var y = padY + plotH * (1.0 - clamped / maxVal);
            var pt = new Point(x, y);
            linePoints.Add(pt);
            areaPoints.Add(pt);
        }

        if (data.Count == 1)
        {
            linePoints.Insert(0, new Point(0, linePoints[0].Y));
            areaPoints.Insert(0, new Point(0, linePoints[0].Y));
        }

        areaPoints.Add(new Point(w, h));
        areaPoints.Add(new Point(0, h));

        ChartCanvas.Children.Add(new Polygon
        {
            Points = areaPoints,
            Fill = fillBrush
        });

        ChartCanvas.Children.Add(new Polyline
        {
            Points = linePoints,
            Stroke = strokeBrush,
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round
        });
    }

    private static string FormatStatValue(double value, string? unitSuffix)
    {
        var suffix = unitSuffix ?? string.Empty;
        if (suffix.Contains('%'))
            return $"{value:F1}{suffix}";
        if (suffix.Contains("MB", StringComparison.OrdinalIgnoreCase))
            return $"{value:F0}{suffix}";
        return $"{value:0.#}{suffix}";
    }

    private static Color ParseColor(string hex)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }
        catch
        {
            return Color.FromRgb(59, 130, 246);
        }
    }
}
