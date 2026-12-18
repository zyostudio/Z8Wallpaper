using System.Windows;
using System.Windows.Media;

namespace Z8Wall.Controls;

/// <summary>Clips a single child to a rounded rectangle (used for thumbnails and video previews).</summary>
public sealed class RoundedClip : System.Windows.Controls.Decorator
{
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        nameof(Radius),
        typeof(double),
        typeof(RoundedClip),
        new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsRender, OnRadiusChanged));

    public RoundedClip()
    {
        SizeChanged += (_, _) => UpdateClip();
        Loaded += (_, _) => UpdateClip();
    }

    public double Radius
    {
        get => (double)GetValue(RadiusProperty);
        set => SetValue(RadiusProperty, value);
    }

    private static void OnRadiusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((RoundedClip)d).UpdateClip();
    }

    private void UpdateClip()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0)
        {
            Clip = null;
            return;
        }
        var radius = Math.Max(0, Math.Min(Radius, Math.Min(ActualWidth, ActualHeight) / 2));
        var geometry = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), radius, radius);
        geometry.Freeze();
        Clip = geometry;
    }
}
