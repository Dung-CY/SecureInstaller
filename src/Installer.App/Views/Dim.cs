using System.Windows;
using Installer.App.Controls;

namespace Installer.App.Views;

/// <summary>Rule: while any dialog is open (app dialogs, Yes/No questions, file pickers) the main window behind it is dimmed.</summary>
public static class Dim
{
    private static int _depth;   // a question asked from inside a dialog keeps the dim until the last one closes

    public static T While<T>(Func<T> show)
    {
        var layer = Application.Current?.MainWindow?.FindName("DimLayer") as UIElement;   // any main window with a DimLayer (the client, SecureInstaller Cập nhật)
        if (layer != null && _depth++ == 0)
        {
            layer.Visibility = Visibility.Visible;
            layer.BeginAnimation(UIElement.OpacityProperty, Motion.To(1));
        }
        try { return show(); }
        finally
        {
            if (layer != null && --_depth == 0)
            {
                layer.BeginAnimation(UIElement.OpacityProperty, null);
                layer.Opacity = 0;
                layer.Visibility = Visibility.Collapsed;
            }
        }
    }

    public static void While(Action show) => While(() => { show(); return 0; });
}
