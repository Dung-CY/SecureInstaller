using System.Windows;
using Installer.App.ViewModels;

namespace Installer.App.Views;

/// <summary>Modal window for a <see cref="DialogViewModel"/>; the view model closes it (true = confirmed).</summary>
public partial class DialogWindow : Window
{
    public DialogWindow(DialogViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        vm.Close = ok => { DialogResult = ok; };
    }

    /// <summary>Shows <paramref name="vm"/> over the main window; true when the dialog was confirmed.</summary>
    public static bool Show(object vm) =>
        vm is DialogViewModel d && Dim.While(() => new DialogWindow(d) { Owner = Application.Current.MainWindow }.ShowDialog() == true);
}
