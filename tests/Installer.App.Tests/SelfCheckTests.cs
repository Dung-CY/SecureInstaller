using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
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

    /// <summary>Only the binding of the tab: what IsServer is in each mode is tested in AdminViewModelTests.</summary>
    [Fact]
    public void The_server_tab_is_shown_only_when_IsServer()
    {
        (object, string?, bool) seen = default;
        OnWpfThread(() =>
        {
            new App().InitializeComponent();   // resources only: the dispatcher never runs, so OnStartup does not either (nor do bindings)
            var tab = ((Grid)new AdminView().Content).Children.OfType<TabControl>().Single().Items.OfType<TabItem>().Single(t => (string)t.Header == "Máy chủ");   // tabs follow it (Driver)
            var b = BindingOperations.GetBinding(tab, UIElement.VisibilityProperty);
            seen = (tab.Header, b?.Path.Path, b?.Converter is BooleanToVisibilityConverter);
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        Assert.Equal(("Máy chủ", "IsServer", true), seen);
        Assert.Null(Application.Current);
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
