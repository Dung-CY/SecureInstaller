using System.Windows;
using System.Windows.Controls;
using Installer.App.Controls;

namespace Installer.App.Views;

/// <summary>The side panel beside the page: open, or folded to a rail of icons by its button; the choice is kept on this machine.</summary>
public partial class SidePanel : UserControl
{
    public const double Narrow = 76, Wide = 252;

    /// <summary>Open or a rail; the labels fade and the width moves along (<see cref="Expansion"/>).</summary>
    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(nameof(IsOpen), typeof(bool), typeof(SidePanel), new PropertyMetadata(true));
    public bool IsOpen { get => (bool)GetValue(IsOpenProperty); private set => SetValue(IsOpenProperty, value); }

    /// <summary>0 = rail, 1 = open; labels fade with it.</summary>
    public static readonly DependencyProperty ExpansionProperty = DependencyProperty.Register(nameof(Expansion), typeof(double), typeof(SidePanel),
        new PropertyMetadata(0.0, (d, e) => ((SidePanel)d).Collapse = 1 - (double)e.NewValue));
    public double Expansion { get => (double)GetValue(ExpansionProperty); set => SetValue(ExpansionProperty, value); }

    /// <summary>1 − Expansion: what shows only on the rail (the machine tile, the badge dot).</summary>
    public static readonly DependencyProperty CollapseProperty = DependencyProperty.Register(nameof(Collapse), typeof(double), typeof(SidePanel),
        new PropertyMetadata(1.0));
    public double Collapse { get => (double)GetValue(CollapseProperty); private set => SetValue(CollapseProperty, value); }

    /// <summary>A short window: the items stand closer, so an admin still sees all of them.</summary>
    public static readonly DependencyProperty IsTightProperty = DependencyProperty.Register(nameof(IsTight), typeof(bool), typeof(SidePanel));
    public bool IsTight { get => (bool)GetValue(IsTightProperty); private set => SetValue(IsTightProperty, value); }
    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo) { base.OnRenderSizeChanged(sizeInfo); IsTight = sizeInfo.NewSize.Height < 770; }

    private readonly string? _statePath;

    public SidePanel() : this(null) { }

    /// <param name="statePath">The ui.json to use (null = this user's own; tests pass theirs).</param>
    internal SidePanel(string? statePath)
    {
        _statePath = statePath;
        InitializeComponent();
        Show(UiState.Load(statePath).SidePanelOpen);
    }

    private void Toggle(object sender, RoutedEventArgs e)
    {
        var open = !IsOpen;
        if (Motion.Enabled)
        {
            IsOpen = open;
            Rail.BeginAnimation(WidthProperty, Motion.To(open ? Wide : Narrow));
            BeginAnimation(ExpansionProperty, Motion.To(open ? 1 : 0));
        }
        else Show(open);
        (open ? FoldButton : UnfoldButton).Focus();   // the pressed button is hidden now: keyboard focus goes to its counterpart
        new UiState(open).Save(_statePath);
    }

    /// <summary>Open or a rail at once, without motion (the start, screenshots).</summary>
    internal void Show(bool open)
    {
        IsOpen = open;
        Rail.BeginAnimation(WidthProperty, null);
        BeginAnimation(ExpansionProperty, null);
        Rail.Width = open ? Wide : Narrow;
        Expansion = open ? 1 : 0;
    }
}
