using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Installer.App.ViewModels;

namespace Installer.App.Controls;

/// <summary>A line over a light area, one point in the middle of each equal column (the labels and tooltips are the columns laid
/// over it). Starts at zero; only the first and the last value are written.</summary>
public sealed class TrendLine : FrameworkElement
{
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(nameof(Points), typeof(IReadOnlyList<TrendPoint>),
        typeof(TrendLine), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public IReadOnlyList<TrendPoint>? Points { get => (IReadOnlyList<TrendPoint>?)GetValue(PointsProperty); set => SetValue(PointsProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        const double top = 24;
        double w = ActualWidth, h = ActualHeight;
        if (Points is not { Count: > 0 } pts || w < 1 || h <= top) return;
        var accent = (SolidColorBrush)FindResource("AccentBrush");
        var grid = new Pen((Brush)FindResource("BorderBrushSoft"), 1);
        foreach (var y in new[] { (top + h) / 2, h }) dc.DrawLine(grid, new(0, Math.Round(y) - 0.5), new(w, Math.Round(y) - 0.5));

        double max = Math.Max(1, pts.Max(p => p.Value));
        var at = pts.Select((p, i) => new Point((i + 0.5) * w / pts.Count, h - p.Value / max * (h - top))).ToList();
        var area = new StreamGeometry();
        using (var g = area.Open())
        {
            g.BeginFigure(new(at[0].X, h), true, true);
            g.PolyLineTo(at.Append(new Point(at[^1].X, h)).ToList(), false, false);
        }
        dc.DrawGeometry(new SolidColorBrush(accent.Color) { Opacity = 0.1 }, null, area);
        var line = new StreamGeometry();
        using (var g = line.Open()) { g.BeginFigure(at[0], false, false); g.PolyLineTo(at.Skip(1).ToList(), true, true); }
        dc.DrawGeometry(null, new Pen(accent, 2) { LineJoin = PenLineJoin.Round }, line);
        dc.DrawEllipse(accent, new Pen((Brush)FindResource("CardBrush"), 2), at[^1], 5, 5);

        Value(dc, pts[^1], at[^1], w, true);
        if (pts.Count > 1) Value(dc, pts[0], at[0], w, false);
    }

    void Value(DrawingContext dc, TrendPoint p, Point at, double w, bool strong)
    {
        var face = new Typeface((FontFamily)FindResource("UiFont"), FontStyles.Normal, strong ? FontWeights.Bold : FontWeights.SemiBold, FontStretches.Normal);
        var t = new FormattedText(p.Value.ToString("N0", CultureInfo.GetCultureInfo("vi-VN")), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, 12.5,
            (Brush)FindResource(strong ? "TextBrush" : "MutedBrush"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(t, new(Math.Clamp(at.X - t.Width / 2, 0, Math.Max(0, w - t.Width)), at.Y - t.Height - 6));
    }
}
