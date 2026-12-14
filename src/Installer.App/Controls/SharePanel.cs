using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Installer.App.Controls;

/// <summary>One bar divided between its children by <see cref="ShareProperty"/>, with a small gap between the parts and rounded ends.
/// A child without a share takes no room.</summary>
public sealed class SharePanel : Panel
{
    const double Gap = 3, Radius = 8, MinPart = 4;

    public static readonly DependencyProperty ShareProperty = DependencyProperty.RegisterAttached("Share", typeof(double), typeof(SharePanel),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsParentArrange));
    public static double GetShare(DependencyObject d) => (double)d.GetValue(ShareProperty);
    public static void SetShare(DependencyObject d, double value) => d.SetValue(ShareProperty, value);

    protected override Size MeasureOverride(Size available)
    {
        foreach (UIElement c in InternalChildren) c.Measure(available);
        return new(0, 0);
    }

    protected override Size ArrangeOverride(Size size)
    {
        var parts = InternalChildren.Cast<UIElement>().Where(c => GetShare(c) > 0).ToList();
        // every part keeps a sliver, however small its share; the rest is divided
        var room = Math.Max(0, size.Width - Gap * (parts.Count - 1) - MinPart * parts.Count);
        double total = parts.Sum(GetShare), x = 0;
        foreach (UIElement c in InternalChildren)
        {
            if (GetShare(c) <= 0) { c.Arrange(new(0, 0, 0, 0)); continue; }
            var w = MinPart + room * GetShare(c) / total;
            c.Arrange(new(x, 0, w, size.Height));
            x += w + Gap;
        }
        Clip = new RectangleGeometry(new(size), Radius, Radius);
        return size;
    }
}
