using System.Windows;
using System.Windows.Media;

namespace Z8Wall.Controls;

/// <summary>Lightweight line/area chart for CPU and RAM history. No external chart library.</summary>
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values),
        typeof(IReadOnlyList<double>),
        typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke),
        typeof(Brush),
        typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill),
        typeof(Brush),
        typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum),
        typeof(double),
        typeof(Sparkline),
        new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public Brush? Stroke
    {
        get => (Brush?)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public Brush? Fill
    {
        get => (Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 4 || h < 4) return;

        var stroke = Stroke ?? Brushes.DeepSkyBlue;
        var max = Math.Max(1e-6, Maximum);
        var values = Values;

        if (values is null || values.Count < 2)
        {
            var flatPen = new Pen(stroke, 1.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            flatPen.Freeze();
            var y0 = h - 2;
            dc.DrawLine(flatPen, new Point(1, y0), new Point(w - 1, y0));
            return;
        }

        var n = values.Count;
        var dx = (w - 2) / (n - 1);
        double MapY(double value) => h - 2 - Math.Clamp(value / max, 0, 1) * (h - 4);

        var area = new StreamGeometry();
        using (var ctx = area.Open())
        {
            ctx.BeginFigure(new Point(1, MapY(values[0])), true, true);
            for (var i = 1; i < n; i++) ctx.LineTo(new Point(1 + i * dx, MapY(values[i])), true, false);
            ctx.LineTo(new Point(w - 1, h), false, false);
            ctx.LineTo(new Point(1, h), false, false);
        }
        area.Freeze();

        var fill = Fill;
        if (fill is null)
        {
            var color = stroke is SolidColorBrush scb ? scb.Color : Color.FromRgb(69, 200, 255);
            fill = new LinearGradientBrush(Color.FromArgb(70, color.R, color.G, color.B), Color.FromArgb(0, color.R, color.G, color.B), 90);
            fill.Freeze();
        }
        dc.DrawGeometry(fill, null, area);

        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(new Point(1, MapY(values[0])), false, false);
            for (var i = 1; i < n; i++) ctx.LineTo(new Point(1 + i * dx, MapY(values[i])), true, false);
        }
        line.Freeze();

        var pen = new Pen(stroke, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        dc.DrawGeometry(null, pen, line);

        // Highlight the most recent sample.
        var last = new Point(1 + (n - 1) * dx, MapY(values[n - 1]));
        dc.DrawEllipse(Brushes.White, null, last, 2.4, 2.4);
    }
}
