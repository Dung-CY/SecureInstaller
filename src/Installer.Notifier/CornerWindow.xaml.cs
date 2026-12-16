using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Installer.Notifier
{
    /// <summary>The one corner box. Text only; its buttons call back into Program.</summary>
    public partial class CornerWindow : Window
    {
        public CornerWindow(Pick pick, Action open, Action later)
        {
            InitializeComponent();
            // amber = Phần mềm, red = Quan trọng, blue = Thường (Theme.xaml)
            var color = pick.Kind == Kind.Updates ? "#8A5A00" : pick.Kind == Kind.Important ? "#B42318" : "#3461C9";
            var brush = (Brush)new BrushConverter().ConvertFromString(color);
            Stripe.Background = brush; LabelText.Foreground = brush;
            LabelText.Text = pick.Label; TitleText.Text = pick.Title; BodyText.Text = pick.Body;
            MainBtn.Content = pick.Kind == Kind.Updates ? "Mở SecureInstaller" : "Xem chi tiết";
            MainBtn.Click += (s, e) => open();
            LaterBtn.Click += (s, e) => later();
            CloseBtn.Click += (s, e) => later();
            MouseLeftButtonUp += (s, e) => { if (!(e.OriginalSource is DependencyObject d && IsButton(d))) open(); };
            Loaded += (s, e) => Place();
            SizeChanged += (s, e) => Place();
            if (pick.Kind == Kind.Normal)
            {
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
                t.Tick += (s, e) => { t.Stop(); later(); };
                t.Start();
            }
        }

        static bool IsButton(DependencyObject d)
        {
            for (; d != null; d = VisualTreeHelper.GetParent(d)) if (d is System.Windows.Controls.Primitives.ButtonBase) return true;
            return false;
        }

        // The card has a 12 px shadow margin, so the window sits flush with the work area.
        void Place()
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Right - Width; Top = wa.Bottom - ActualHeight;
        }
    }
}
