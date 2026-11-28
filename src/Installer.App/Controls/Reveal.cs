using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Installer.App.Controls;

/// <summary>Shared motion: one duration and easing for every expand/collapse; none when Windows has animations off.</summary>
public static class Motion
{
    public static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(220);

    /// <summary>Settings › Accessibility › Animation effects; tests may force it off.</summary>
    public static bool? Override { get; set; }
    public static bool Enabled => Override ?? SystemParameters.ClientAreaAnimation;

    public static DoubleAnimation To(double value) =>
        new(value, Enabled ? Duration : TimeSpan.Zero) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
}

/// <summary><c>ctl:Reveal.IsOpen="{Binding …}"</c>: the element slides open (height) and fades in, or folds away and is
/// collapsed once the motion ends. The first value is applied at once, so a screen never opens mid-animation.</summary>
public static class Reveal
{
    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.RegisterAttached(
        "IsOpen", typeof(bool), typeof(Reveal), new PropertyMetadata(true, OnChanged));

    public static bool GetIsOpen(DependencyObject d) => (bool)d.GetValue(IsOpenProperty);
    public static void SetIsOpen(DependencyObject d, bool value) => d.SetValue(IsOpenProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement el) return;
        var open = (bool)e.NewValue;
        if (el.LayoutTransform is not ScaleTransform scale || scale.IsFrozen)
            el.LayoutTransform = scale = new ScaleTransform(1, 1);
        if (!el.IsLoaded || !Motion.Enabled)
        {
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            el.BeginAnimation(UIElement.OpacityProperty, null);
            scale.ScaleY = open ? 1 : 0;
            el.Opacity = open ? 1 : 0;
            el.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        if (open) el.Visibility = Visibility.Visible;
        var fold = Motion.To(open ? 1 : 0);
        if (!open) fold.Completed += (_, _) => { if (!GetIsOpen(el)) el.Visibility = Visibility.Collapsed; };
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, fold);
        el.BeginAnimation(UIElement.OpacityProperty, Motion.To(open ? 1 : 0));
    }
}
