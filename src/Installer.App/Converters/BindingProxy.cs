using System.Windows;

namespace Installer.App.Converters;

/// <summary>
/// Carries the view's DataContext into places outside the visual tree when they bind, such as a DataGrid column header
/// created while its grid is still collapsed (a RelativeSource lookup there fails once and never retries).
/// As a Freezable in Resources it inherits the DataContext.
/// </summary>
public sealed class BindingProxy : Freezable
{
    public static readonly DependencyProperty DataProperty =
        DependencyProperty.Register(nameof(Data), typeof(object), typeof(BindingProxy));

    public object? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    protected override Freezable CreateInstanceCore() => new BindingProxy();
}
