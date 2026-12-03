using System.Reflection;
using System.Windows;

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
        var t = new Thread(() =>
        {
            try { code = App.SelfCheck(); }
            finally
            {
                Static("_appInstance").SetValue(null, null);
                Static("_appCreatedInThisAppDomain").SetValue(null, false);
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Equal(0, code);
        Assert.Null(Application.Current);
    }
}
