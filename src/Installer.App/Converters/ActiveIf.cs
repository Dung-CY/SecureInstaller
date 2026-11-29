using System.Globalization;
using System.Windows.Data;

namespace Installer.App.Converters;

/// <summary>"active" when the bound value equals the parameter (side-panel item of the open screen), else null.</summary>
public sealed class ActiveIf : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Equals(value as string, parameter as string) ? "active" : null;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
