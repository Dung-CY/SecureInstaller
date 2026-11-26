using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Installer.App.Controls;

/// <summary>
/// A heading in the app's one look (Be Vietnam Pro, upper case). Style "ScreenHeading" is the screen title — a dark
/// blue band with white text; "SectionHeading" heads a part of a screen — a light band with a thick blue bar.
/// </summary>
public sealed class Heading : Control
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(Heading));
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(Heading));
    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(nameof(Subtitle), typeof(string), typeof(Heading));

    public string? Text { get => (string?)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    /// <summary>A Segoe MDL2 Assets glyph shown before the text; none when empty.</summary>
    public string? Glyph { get => (string?)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public string? Subtitle { get => (string?)GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }
}

/// <summary>Upper case the Vietnamese way ("đ" → "Đ", marks kept).</summary>
public sealed class UpperConverter : IValueConverter
{
    static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => (value as string)?.ToUpper(Vi);
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
