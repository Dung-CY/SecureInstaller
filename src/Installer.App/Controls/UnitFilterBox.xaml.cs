using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Installer.App.ViewModels;

namespace Installer.App.Controls;

/// <summary>Unit filter of a list: type to narrow (marks ignored), pick from the units that list really has, with their counts.
/// ↑ ↓ move, Enter takes the marked unit, Esc closes the list. Matching is <see cref="UnitPick.Shown"/>.</summary>
public partial class UnitFilterBox : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(UnitFilterBox),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((UnitFilterBox)d).ShowText()));
    public static readonly DependencyProperty UnitsProperty = DependencyProperty.Register(nameof(Units), typeof(IEnumerable<UnitCount>), typeof(UnitFilterBox),
        new PropertyMetadata(null, (d, _) => ((UnitFilterBox)d).Narrow()));
    public static readonly DependencyProperty CountLabelProperty = DependencyProperty.Register(nameof(CountLabel), typeof(string), typeof(UnitFilterBox), new PropertyMetadata(" máy"));

    public UnitFilterBox() => InitializeComponent();

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public IEnumerable<UnitCount>? Units { get => (IEnumerable<UnitCount>?)GetValue(UnitsProperty); set => SetValue(UnitsProperty, value); }
    public string CountLabel { get => (string)GetValue(CountLabelProperty); set => SetValue(CountLabelProperty, value); }

    private bool _showing;

    private void ShowText()
    {
        var t = Text is null or MachinesViewModel.AllUnitsText ? "" : Text;
        if (Box.Text == t) return;
        _showing = true; Box.Text = t; _showing = false;
    }

    private void Narrow(string? typed = null)
    {
        var q = typed?.Trim() ?? "";
        var rows = (Units ?? Array.Empty<UnitCount>()).Where(u => q.Length == 0 || MachinesViewModel.Has(u.Name, q)).ToList();
        List.ItemsSource = rows;
        List.SelectedIndex = q.Length > 0 && rows.Count > 0 ? 0 : -1;
        if (rows.Count == 0) Drop.IsOpen = false;
    }

    private void Open(string? typed) { Narrow(typed); Drop.IsOpen = List.Items.Count > 0; }

    private void Pick(UnitCount? u)
    {
        if (u != null) Text = u.Name;
        Drop.IsOpen = false;
        Box.CaretIndex = Box.Text.Length;
    }

    private void Box_TextChanged(object sender, TextChangedEventArgs e)
    {
        ClearButton.Visibility = Box.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_showing) return;
        Text = Box.Text;
        Open(Box.Text);
    }

    private void Box_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down when !Drop.IsOpen: Open(null); break;
            case Key.Down: List.SelectedIndex = Math.Min(List.SelectedIndex + 1, List.Items.Count - 1); List.ScrollIntoView(List.SelectedItem); break;
            case Key.Up when Drop.IsOpen: List.SelectedIndex = Math.Max(List.SelectedIndex - 1, 0); List.ScrollIntoView(List.SelectedItem); break;
            case Key.Enter when Drop.IsOpen: Pick(List.SelectedItem as UnitCount); break;
            case Key.Escape when Drop.IsOpen: Drop.IsOpen = false; break;
            default: return;
        }
        e.Handled = true;
    }

    // a unit is already chosen: offer every unit again, not only the one in the box
    private void Box_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) { Box.SelectAll(); Open(null); }
    private void Box_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e) { if (!Drop.IsOpen) Open(null); }
    private void Box_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => Drop.IsOpen = false;
    private void Clear_Click(object sender, RoutedEventArgs e) { Text = ""; Drop.IsOpen = false; }

    private void List_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d is Visual && d != List; d = VisualTreeHelper.GetParent(d))   // not on the scrollbar
            if (d is ListBoxItem { DataContext: UnitCount u }) { Pick(u); return; }
    }
}
