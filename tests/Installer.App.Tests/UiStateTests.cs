using System.IO;

namespace Installer.App.Tests;

public class UiStateTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "SI_ui_" + Guid.NewGuid().ToString("N"), "Dự án 1");
    string File1 => Path.Combine(_dir, "ui.json");
    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_dir)!, true); } catch { } }

    [Fact]
    public void State_round_trips_and_a_missing_file_means_open()
    {
        Assert.True(UiState.Load(File1).SidePanelOpen);
        new UiState(false).Save(File1);
        Assert.Equal("{\"sidePanelOpen\":false}", File.ReadAllText(File1));
        Assert.False(UiState.Load(File1).SidePanelOpen);
        new UiState(true).Save(File1);
        Assert.True(UiState.Load(File1).SidePanelOpen);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ hỏng")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"sidePanelOpen\":\"abc\"}")]
    public void A_broken_file_means_open(string text)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(File1, text);
        Assert.True(UiState.Load(File1).SidePanelOpen);
    }

    [Fact]
    public void An_unwritable_place_never_throws()
    {
        Directory.CreateDirectory(File1);   // a folder where the file should be
        new UiState(false).Save(File1);
        Assert.True(UiState.Load(File1).SidePanelOpen);
    }
}
