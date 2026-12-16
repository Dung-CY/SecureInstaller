using System.Windows.Controls;

namespace Installer.App.Views;

public partial class NoticesView : UserControl
{
    public NoticesView() => InitializeComponent();

    // typing goes straight into the search box when the unit list opens
    private void UnitsPopup_Opened(object? sender, EventArgs e) => UnitSearch.Focus();
}
