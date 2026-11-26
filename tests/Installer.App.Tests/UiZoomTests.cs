using System.IO;

namespace Installer.App.Tests;

public class UiZoomTests
{
    [Theory]
    [InlineData(2560, 1.0)]    // 27" at 100%
    [InlineData(1920, 1.0)]
    [InlineData(1728, 0.9)]
    [InlineData(1536, 0.8)]    // 24" 1920x1080 at 125%
    [InlineData(1000, 0.8)]    // never below 80%
    public void Auto_shrinks_a_narrow_window_to_fit(double width, double scale) =>
        Assert.Equal(scale, UiZoom.Auto(width), 3);

    [Fact]
    public void Steps_round_to_ten_percent_within_bounds_and_a_fixed_level_wins()
    {
        Assert.Equal(0.8, UiZoom.Next(0.86, -1), 3);
        Assert.Equal(1.1, UiZoom.Next(1.04, +1), 3);
        Assert.Equal(0.7, UiZoom.Next(0.7, -1), 3);
        Assert.Equal(1.5, UiZoom.Next(1.5, +1), 3);
        Assert.Equal(1.2, UiZoom.Effective(1.2, 1000), 3);
        Assert.Equal(0.8, UiZoom.Effective(null, 1000), 3);
    }

    [Fact]
    public void Level_is_kept_and_cleared()
    {
        var p = Path.Combine(Path.GetTempPath(), "SI_zoom_" + Guid.NewGuid().ToString("N"), "Dự án 1", "zoom.txt");
        try
        {
            Assert.Null(UiZoom.Load(p));
            UiZoom.Save(0.9, p);
            Assert.Equal(0.9, UiZoom.Load(p));
            UiZoom.Save(null, p);
            Assert.Null(UiZoom.Load(p));
            File.WriteAllText(p, "rác");
            Assert.Null(UiZoom.Load(p));
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(p))!, true); } catch { } }
    }
}
