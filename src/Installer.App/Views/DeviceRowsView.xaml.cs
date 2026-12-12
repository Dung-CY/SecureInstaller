using System.Collections;
using System.Windows;
using System.Windows.Controls;

namespace Installer.App.Views;

/// <summary>Rows of connected devices: all of them on "Máy in, máy scan", those needing something on the main screen.</summary>
public partial class DeviceRowsView : UserControl
{
    public static readonly DependencyProperty RowsProperty = DependencyProperty.Register(nameof(Rows), typeof(IEnumerable), typeof(DeviceRowsView));
    public IEnumerable? Rows { get => (IEnumerable?)GetValue(RowsProperty); set => SetValue(RowsProperty, value); }

    public DeviceRowsView() => InitializeComponent();
}
