using System.IO;

namespace Installer.App;

/// <summary>
/// Whole-window zoom. Auto: a window narrower than <see cref="DesignWidth"/> (a 24" 1080p screen at 125% scaling is 1536 wide) shrinks
/// the UI to fit, never below <see cref="AutoMin"/>. Ctrl +/- picks a fixed level, kept per machine; Ctrl 0 = auto.
/// </summary>
public static class UiZoom
{
    public const double DesignWidth = 1920, AutoMin = 0.8, Min = 0.7, Max = 1.5, Step = 0.1;

    public static double Auto(double windowWidth) => Math.Clamp(windowWidth / DesignWidth, AutoMin, 1.0);

    /// <summary>The scale to apply: the fixed level when one is set, otherwise auto.</summary>
    public static double Effective(double? fixedLevel, double windowWidth) => fixedLevel ?? Auto(windowWidth);

    /// <summary>One step up or down from what is shown now, rounded to 10% and kept within Min..Max.</summary>
    public static double Next(double shown, int direction) =>
        Math.Clamp(Math.Round(shown * 10 + direction, MidpointRounding.AwayFromZero) / 10, Min, Max);

    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SecureInstaller", "zoom.txt");

    public static double? Load(string? path = null)
    {
        try
        {
            return double.TryParse(File.ReadAllText(path ?? FilePath).Trim(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= Min && v <= Max ? v : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Null clears the fixed level (back to auto). Never throws: zoom is a convenience.</summary>
    public static void Save(double? level, string? path = null)
    {
        try
        {
            var p = path ?? FilePath;
            if (level is null) { File.Delete(p); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, level.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (Exception) { }
    }
}
