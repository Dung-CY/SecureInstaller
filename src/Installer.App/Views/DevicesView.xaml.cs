using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Installer.Core.Drivers;

namespace Installer.App.Views;

/// <summary>"Máy in, máy scan".</summary>
public partial class DevicesView : UserControl
{
    public DevicesView()
    {
        InitializeComponent();
        foreach (var step in DriverGuide.Steps)
        {
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 19.5 };
            foreach (var (part, bold) in step) text.Inlines.Add(new Run(part) { FontWeight = bold ? FontWeights.Bold : FontWeights.Normal });
            var number = new Border
            {
                Width = 22, Height = 22, CornerRadius = new(11), Margin = new(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top, Background = (Brush)FindResource("AccentSoftBrush"),
                Child = new TextBlock
                {
                    Text = $"{Steps.Children.Count + 1}", FontSize = 13, FontWeight = FontWeights.Bold, Foreground = (Brush)FindResource("AccentBrush"),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            Steps.Children.Add(new DockPanel { Margin = new(0, 0, 24, 14), Children = { number, text } });
        }
    }
}
