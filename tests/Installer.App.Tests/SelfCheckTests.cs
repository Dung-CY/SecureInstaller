namespace Installer.App.Tests;

public class SelfCheckTests
{
    /// <summary>What "--self-check" runs: App resources, MainWindow and the login screen, without showing or starting anything.</summary>
    [Fact]
    public void The_resources_and_the_main_window_can_be_built()
    {
        var code = -1;
        var t = new Thread(() => code = App.SelfCheck());
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Equal(0, code);
    }
}
