using System.Globalization;
using System.Windows.Data;

namespace Installer.App.Converters;

/// <summary>true ⇄ false, for "show this while that is off".</summary>
public sealed class Not : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object? value, Type targetType, object parameter, CultureInfo culture) => value is not true;
}

/// <summary>A count of 0 → true: the "nothing here" line of a list.</summary>
public sealed class ZeroToTrue : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture) => value is 0;
    public object ConvertBack(object? value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A count pill: collapsed at 0.</summary>
public sealed class ZeroHides : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture) => value is int and > 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public object ConvertBack(object? value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Visible when the bound index equals the parameter: the header action of one admin tab.</summary>
public sealed class TabIs : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture) =>
        value is int i && int.TryParse(parameter as string, out var p) && i == p ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public object ConvertBack(object? value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
