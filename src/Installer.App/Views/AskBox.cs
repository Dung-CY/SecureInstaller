using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Installer.App.Views;

/// <summary>A Có / Không question in the app's own look: Windows' message box has English buttons on an English Windows.</summary>
public sealed class AskBox : Window
{
    /// <param name="careful">For what cannot be undone: Enter means Không.</param>
    internal AskBox(string message, bool careful, string yes = "Có", string no = "Không")
    {
        Title = "Xác nhận";
        (Width, SizeToContent, ResizeMode, ShowInTaskbar) = (520, SizeToContent.Height, ResizeMode.NoResize, false);
        Background = (Brush)FindResource("WindowBrush");
        FontFamily = (FontFamily)FindResource("UiFont");
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/SecureInstaller;component/AppIcon.ico"));
        var (soft, strong, glyph) = careful ? ("DangerBgBrush", "DangerBrush", "") : ("AccentSoftBrush", "AccentBrush", "");

        var mark = new Border { Width = 44, Height = 44, CornerRadius = new(14), Background = (Brush)FindResource(soft), Margin = new(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock { Text = glyph, FontFamily = new("Segoe MDL2 Assets"), FontSize = 18, Foreground = (Brush)FindResource(strong),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        DockPanel.SetDock(mark, Dock.Left);
        var text = new TextBlock { Text = message, FontSize = 15, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var question = new DockPanel { Children = { mark, new ScrollViewer { Content = text, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalAlignment = VerticalAlignment.Center } } };

        Button Answer(string label, bool value, bool enter, string? style)
        {
            var b = new Button { Content = label, MinWidth = 130, Padding = new(16, 10, 16, 10), Margin = new(10, 0, 0, 0), IsDefault = enter, IsCancel = !value };
            if (style != null) b.Style = (Style)FindResource(style);
            b.Click += (_, _) => DialogResult = value;
            if (enter) Loaded += (_, _) => b.Focus();
            return b;
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 22, 0, 0),
            Children = { Answer(no, false, careful, "SecondaryButton"), Answer(yes, true, !careful, careful ? "DangerOutline" : null) } };
        System.Windows.Automation.AutomationProperties.SetName(this, message);
        Content = new StackPanel { Margin = new(24, 22, 24, 22), Children = { question, buttons } };
    }

    /// <summary>True = Có; Esc and the window's ✕ mean Không.</summary>
    public static bool Ask(string message, bool careful = false, string yes = "Có", string no = "Không") => Dim.While(() =>
    {
        // over the dialog that asks, else over the main window; a window never shown cannot own another
        var owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.MainWindow;
        var box = new AskBox(message, careful, yes, no);
        if (owner is { IsLoaded: true } && owner != box) { box.Owner = owner; box.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        else box.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return box.ShowDialog() == true;
    });
}
