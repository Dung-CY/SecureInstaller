using System.Windows;
using System.Windows.Controls;
using Installer.Updater.ViewModels;

namespace Installer.Updater.Views;

public partial class AddWatchView : UserControl
{
    public AddWatchView() => InitializeComponent();

    // leaving the link box uses the pasted link, like Enter
    void OnLinkLostFocus(object sender, RoutedEventArgs e) => (DataContext as AddWatchViewModel)?.UseLinkCommand.Execute(null);
}
