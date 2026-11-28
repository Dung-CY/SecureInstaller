using System.Windows;
using System.Windows.Controls;
using Installer.App.ViewModels;

namespace Installer.App.Views;

public partial class PackageListView : UserControl
{
    public PackageListView() => InitializeComponent();

    /// <summary>"Hướng dẫn": one guide opens at once; several are offered in a short menu under the button.</summary>
    private void OnDocs(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PackageRowViewModel row } button || row.Docs.Count == 0) return;
        if (row.Docs.Count == 1) { row.OpenDocCommand.Execute(row.Docs[0]); return; }
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var doc in row.Docs) menu.Items.Add(new MenuItem { Header = doc, Command = row.OpenDocCommand, CommandParameter = doc });
        menu.IsOpen = true;
    }
}
