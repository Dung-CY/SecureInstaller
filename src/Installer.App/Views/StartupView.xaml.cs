using System.ComponentModel;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using Installer.App.ViewModels;

namespace Installer.App.Views;

public partial class StartupView : UserControl
{
    public StartupView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is CardViewModel old) old.PropertyChanged -= OnCardChanged;
            if (e.NewValue is CardViewModel card) card.PropertyChanged += OnCardChanged;
        };
        Loaded += (_, _) => Focus();   // no-op while the login form shows instead of it
    }

    /// <summary>WPF never announces a live region by itself. Null peer: no screen reader is listening.</summary>
    private void OnCardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CardViewModel.Spoken))
            Dispatcher.BeginInvoke(() => UIElementAutomationPeer.FromElement(Live)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged), DispatcherPriority.Input);   // once the new text is bound
    }
}
