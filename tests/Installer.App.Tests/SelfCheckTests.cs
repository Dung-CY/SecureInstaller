using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Installer.App.Views;

namespace Installer.App.Tests;

[CollectionDefinition(nameof(SelfCheckTests), DisableParallelization = true)]
public class SelfCheckCollection { }

/// <summary>Alone, because it creates the one WPF Application of the process; that is forgotten again afterwards.</summary>
[Collection(nameof(SelfCheckTests))]
public class SelfCheckTests
{
    static FieldInfo Static(string name) => typeof(Application).GetField(name, BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>What "--self-check" runs: App resources, MainWindow, the startup card and the login, without showing or starting anything.</summary>
    [Fact]
    public void The_resources_and_the_main_window_can_be_built()
    {
        var code = -1;
        OnWpfThread(() => code = App.SelfCheck());
        Assert.Equal(0, code);
        Assert.Null(Application.Current);
    }

    /// <summary>Only the binding of the tab (ShowServerTab = IsServer and the Cài đặt group open): what IsServer is in each mode is tested in AdminViewModelTests.</summary>
    [Fact]
    public void The_server_tab_is_shown_only_when_IsServer()
    {
        (object, string?, bool) seen = default;
        OnWpfThread(() =>
        {
            new App().InitializeComponent();   // resources only: the dispatcher never runs, so OnStartup does not either (nor do bindings)
            var tab = ((Grid)new AdminView().Content).Children.OfType<TabControl>().Single().Items.OfType<TabItem>().Single(t => t.Header as string == "Máy chủ");   // tabs follow it (Driver)
            var b = BindingOperations.GetBinding(tab, UIElement.VisibilityProperty);
            seen = (tab.Header, b?.Path.Path, b?.Converter is BooleanToVisibilityConverter);
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        Assert.Equal(("Máy chủ", "ShowServerTab", true), seen);
        Assert.Null(Application.Current);
    }

    /// <summary>The side panel starts open and folds only by its buttons; the choice is kept for the next start. On the rail every
    /// button says its name; hidden buttons cannot be reached.</summary>
    [Fact]
    public void The_side_panel_folds_by_its_button_and_remembers_it()
    {
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SI_panel_" + Guid.NewGuid().ToString("N"));
        var path = System.IO.Path.Combine(dir, "ui.json");
        var log = new List<string>();
        var unnamed = new List<string>();
        try
        {
            OnWpfThread(() =>
            {
                new App().InitializeComponent();
                Controls.Motion.Override = false;
                try
                {
                    SidePanel Panel()
                    {
                        var p = new SidePanel(path) { DataContext = new ViewModels.MainViewModel() };
                        p.Measure(new Size(400, 800)); p.Arrange(new Rect(0, 0, 400, 800));
                        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                        return p;
                    }
                    void Say(SidePanel p) => log.Add($"{p.IsOpen} {p.DesiredSize.Width} {p.FoldButton.IsVisibleIn(p)} {p.UnfoldButton.IsVisibleIn(p)}");
                    void Click(SidePanel p, Button b)
                    {
                        b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        p.Measure(new Size(400, 800)); p.Arrange(new Rect(0, 0, 400, 800));
                        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    }

                    var panel = Panel();
                    Say(panel);
                    panel.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
                    Click(panel, panel.FoldButton);
                    Say(panel);
                    foreach (var b in Buttons(panel).Where(b => b.IsVisibleIn(panel)))
                        if (System.Windows.Automation.AutomationProperties.GetName(b) is not { Length: > 0 } name || b.ToolTip is not string tip || !tip.StartsWith(name))
                            unnamed.Add($"{System.Windows.Automation.AutomationProperties.GetName(b)}: {b.ToolTip}");
                    var next = Panel();   // the next start
                    Say(next);
                    Click(next, next.UnfoldButton);
                    Say(next);
                    Say(Panel());
                }
                finally { Controls.Motion.Override = null; Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
        }
        finally { try { System.IO.Directory.Delete(dir, true); } catch { } }
        const string open = "True 252 True False", rail = "False 76 False True";
        Assert.Equal(new[] { open, rail, rail, open, open }, log);
        Assert.Empty(unnamed);
    }

    /// <summary>At the smallest window (960x600, drawn at 80%) an admin's open panel shows every item without scrolling.</summary>
    [Fact]
    public void The_open_admin_panel_fits_the_smallest_window()
    {
        var log = new List<string>();
        OnWpfThread(() =>
        {
            new App().InitializeComponent();
            try
            {
                var home = PackageListViewModelTests.AdminHome();
                var main = new ViewModels.MainViewModel { Home = home };
                main.SetVault(Installer.Core.Model.Catalog.Empty(), false);
                var panel = new SidePanel(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SI_none_" + Guid.NewGuid().ToString("N"))) { DataContext = main };
                for (var i = 0; i < 2; i++)   // the second pass after the panel has learnt its height
                {
                    panel.Measure(new Size(252, 714)); panel.Arrange(new Rect(0, 0, 252, 714));
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                }
                log.AddRange(Buttons(panel.Menu).Where(b => b.IsVisibleIn(panel)).Select(System.Windows.Automation.AutomationProperties.GetName).Where(n => n != "Quét lại máy"));
                log.Add($"hidden {panel.Menu.ScrollableHeight}");
            }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        Assert.Equal(new[] { "Tổng quan", "Cài phần mềm", "Máy in, máy scan", "Báo cáo quét", "Danh sách máy", "Duyệt máy", "Sửa chữa, cài đặt", "Quản trị", "hidden 0" }, log);
    }

    /// <summary>"Hướng dẫn cài chung" is folded at first; Enter and Space on its row open and fold it, and a screen reader hears which.</summary>
    [Fact]
    public void The_guide_opens_and_folds_by_keyboard_and_tells_its_state()
    {
        var log = new List<string>();
        OnWpfThread(() =>
        {
            new App().InitializeComponent();
            Controls.Motion.Override = false;
            try
            {
                var view = new DevicesView { DataContext = new ViewModels.DevicesViewModel() };
                using var src = new HwndSource(new HwndSourceParameters("t", 1200, 800) { WindowStyle = 0, PositionX = -5000, PositionY = -5000 }) { RootVisual = view };
                void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Pump();
                var row = (System.Windows.Controls.Primitives.ToggleButton)view.Guide.Template.FindName("HeaderSite", view.Guide);
                var save = ((Grid)VisualTreeHelper.GetParent(row)).Children.OfType<Button>().Single();
                void Say(string after)
                {
                    Pump();
                    var state = ((System.Windows.Automation.Provider.IExpandCollapseProvider)System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(view.Guide)
                        .GetPattern(System.Windows.Automation.Peers.PatternInterface.ExpandCollapse)).ExpandCollapseState;
                    log.Add($"{after}: {state}, steps {view.Steps.IsVisible}, save {save.IsVisible}");
                }
                void Press(Key k)
                {
                    foreach (var e in new[] { UIElement.KeyDownEvent, UIElement.KeyUpEvent }) row.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, k) { RoutedEvent = e });
                }
                Say("start");
                Press(Key.Enter); Say("Enter");
                Press(Key.Space); Say("Space");
            }
            finally { Controls.Motion.Override = null; Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        Assert.Equal(new[] { "start: Collapsed, steps False, save False", "Enter: Expanded, steps True, save True", "Space: Collapsed, steps False, save False" }, log);
    }

    static IEnumerable<Button> Buttons(DependencyObject d)
    {
        foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())
        {
            if (c is Button b) yield return b;
            foreach (var x in Buttons(c)) yield return x;
        }
    }

    /// <summary>The scan-app box of a driver row publishes every change: closed, the wheel and the keys must leave it alone, and
    /// in the open list only Enter picks.</summary>
    [Fact]
    public void The_closed_scan_app_box_ignores_wheel_and_keys()
    {
        var log = new List<string>();
        OnWpfThread(() =>
        {
            new App().InitializeComponent();
            var tabs = ((Grid)new AdminView().Content).Children.OfType<TabControl>().Single().Items.OfType<TabItem>();
            var card = (ContentControl)tabs.Single(t => t.Header as string == "Driver").Content;
            var row = (Grid)((DockPanel)card.Content).Children.OfType<ListBox>().Single().ItemTemplate.LoadContent();
            var host = row.Children.OfType<Grid>().Single();
            var box = host.Children.OfType<ComboBox>().Single();
            row.Children.Remove(host);
            BindingOperations.ClearAllBindings(host); BindingOperations.ClearAllBindings(box);
            box.DisplayMemberPath = ""; box.ItemsSource = new[] { "a", "b", "c" }; box.SelectedIndex = 1;
            var wheels = 0;
            host.MouseWheel += (_, _) => wheels++;
            using var src = new HwndSource(new HwndSourceParameters("t", 200, 60) { WindowStyle = 0, PositionX = -5000, PositionY = -5000 }) { RootVisual = host };
            void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            void Key(UIElement on, Key k)
            {
                var p = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, k) { RoutedEvent = UIElement.PreviewKeyDownEvent };
                on.RaiseEvent(p);
                if (!p.Handled) on.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, k) { RoutedEvent = UIElement.KeyDownEvent });
                Pump();
            }
            Pump();

            var w = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            box.RaiseEvent(w);
            log.Add($"wheel {w.Handled} {wheels} {box.SelectedItem} {box.IsDropDownOpen}");
            Key(box, System.Windows.Input.Key.Down);
            log.Add($"down {box.SelectedItem} {box.IsDropDownOpen}");
            Key(box, System.Windows.Input.Key.Down);
            log.Add($"open, down {box.SelectedItem} {box.IsDropDownOpen}");
            Key(box, System.Windows.Input.Key.Enter);
            log.Add($"enter {box.SelectedItem} {box.IsDropDownOpen}");
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        Assert.Equal(new[] { "wheel True 1 b False", "down b True", "open, down b True", "enter c False" }, log);
    }

    /// <summary>The focus starts on the user name, goes to the card while the login runs, and to the password after a failure.</summary>
    [Fact]
    public void The_card_replaces_the_login_form_and_a_failure_brings_it_back_ready_to_type()
    {
        var log = new List<string>();
        OnWpfThread(() =>
        {
            new App().InitializeComponent();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var answer = new TaskCompletionSource<bool>();
            var vm = new ViewModels.LoginViewModel((_, _, _) => throw new Installer.Core.Vault.BadCredentialsException("x"), null, _ => Task.CompletedTask, () => null, () => answer.Task);
            var view = new LoginView { DataContext = vm };
            using var src = new HwndSource(new HwndSourceParameters("t", 1200, 800) { WindowStyle = 0, PositionX = -5000, PositionY = -5000 }) { RootVisual = view };
            void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            void Say() { Pump(); log.Add($"form {view.UserBox.IsVisible}, card {view.Progress.IsVisible}, focus {(view.UserBox.IsFocused ? "name" : view.PwBox.IsFocused ? "password" : view.Progress.IsFocused ? "card" : "?")}, steps {Shown(view.Progress)}"); }
            static int Shown(DependencyObject d) => (d is TextBlock { Name: "Label", IsVisible: true } ? 1 : 0)
                + Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(d)).Sum(i => Shown(VisualTreeHelper.GetChild(d, i)));
            Say();
            vm.Username = "admin"; view.PwBox.Password = "pw";
            var login = vm.LoginCommand.ExecuteAsync(null);
            Say();
            answer.SetResult(true);
            for (var i = 0; i < 200 && !login.IsCompleted; i++) { Pump(); Thread.Sleep(10); }
            Say();
            log.Add($"{vm.Username}/{view.PwBox.Password}/{vm.Error}");
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        Assert.Equal(new[] { "form True, card False, focus name, steps 0", "form False, card True, focus card, steps 4", "form True, card False, focus password, steps 0",
            "admin//" + Installer.Core.Strings.BadCredentials }, log);
    }

    static void OnWpfThread(Action act)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { act(); }
            catch (Exception ex) { error = ex; }
            finally
            {
                Static("_appInstance").SetValue(null, null);
                Static("_appCreatedInThisAppDomain").SetValue(null, false);
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error != null) throw new InvalidOperationException("WPF thread", error);
    }
}

static class Visuals
{
    /// <summary>Nothing from the element up to <paramref name="root"/> is collapsed (IsVisible needs a window).</summary>
    public static bool IsVisibleIn(this FrameworkElement e, FrameworkElement root)
    {
        for (DependencyObject? d = e; d != null && d != root; d = LogicalTreeHelper.GetParent(d))
            if (d is UIElement { Visibility: not Visibility.Visible }) return false;
        return true;
    }
}
