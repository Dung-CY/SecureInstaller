using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Installer.App.Controls;

namespace Installer.App.Views;

/// <summary>The side panel rests as a rail of icons and opens over the page while the pointer or keyboard focus is on it.</summary>
public partial class SidePanel : UserControl
{
    public const double Narrow = 76, Wide = 252;

    /// <summary>0 = rail, 1 = open; labels fade with it.</summary>
    public static readonly DependencyProperty ExpansionProperty = DependencyProperty.Register(nameof(Expansion), typeof(double), typeof(SidePanel),
        new PropertyMetadata(0.0, (d, e) => ((SidePanel)d).Collapse = 1 - (double)e.NewValue));
    public double Expansion { get => (double)GetValue(ExpansionProperty); set => SetValue(ExpansionProperty, value); }

    /// <summary>1 − Expansion: what shows only on the rail (the machine tile, the badge dot).</summary>
    public static readonly DependencyProperty CollapseProperty = DependencyProperty.Register(nameof(Collapse), typeof(double), typeof(SidePanel),
        new PropertyMetadata(1.0));
    public double Collapse { get => (double)GetValue(CollapseProperty); private set => SetValue(CollapseProperty, value); }

    private readonly DispatcherTimer _timer = new();
    private bool _want;

    public SidePanel()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => { _timer.Stop(); Apply(_want); };
        // a short wait before opening so passing over the rail does not flash it open
        MouseEnter += (_, _) => Schedule(true, 120);
        // a clicked menu item keeps keyboard focus, so focus alone must not hold the panel open: only focus reached by keyboard (Tab) does
        MouseLeave += (_, _) => { if (!(IsKeyboardFocusWithin && ByKeyboard)) Schedule(false, 250); };
        IsKeyboardFocusWithinChanged += (_, e) =>
        {
            if ((bool)e.NewValue) { if (ByKeyboard) Schedule(true, 0); }
            else if (!IsMouseOver) Schedule(false, 250);
        };
    }

    private static bool ByKeyboard => InputManager.Current.MostRecentInputDevice is KeyboardDevice;

    private void Schedule(bool open, int delayMs)
    {
        _want = open;
        _timer.Stop();
        if (delayMs == 0) { Apply(open); return; }
        _timer.Interval = TimeSpan.FromMilliseconds(delayMs);
        _timer.Start();
    }

    private void Apply(bool open)
    {
        Rail.BeginAnimation(WidthProperty, Motion.To(open ? Wide : Narrow));
        BeginAnimation(ExpansionProperty, Motion.To(open ? 1 : 0));
    }

    /// <summary>For screenshots: shows the panel open or as a rail at once.</summary>
    internal void Show(bool open)
    {
        Rail.BeginAnimation(WidthProperty, null);
        BeginAnimation(ExpansionProperty, null);
        Rail.Width = open ? Wide : Narrow;
        Expansion = open ? 1 : 0;
    }
}
