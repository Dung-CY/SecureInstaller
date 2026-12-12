using System.Text;
using Installer.Core.Drivers;
using Xunit;

namespace Installer.Core.Tests.Drivers;

public class DriverGuideTests
{
    static string Plain(int step) => string.Concat(DriverGuide.Steps[step - 1].Select(p => p.Text));

    [Fact]
    public void Six_steps_with_bold_parts_and_no_markup()
    {
        Assert.Equal(6, DriverGuide.Steps.Count);
        Assert.All(DriverGuide.Steps, s => Assert.Contains(s, p => p.Bold));
        Assert.All(DriverGuide.Steps.SelectMany(s => s), p => { Assert.NotEqual("", p.Text); Assert.DoesNotContain("*", p.Text); });
        Assert.Equal("Cắm cáp USB và bật nguồn máy in hoặc máy scan. Đợi khoảng 1 phút xem Windows có tự nhận không.", Plain(1));
        Assert.Contains(("bật nguồn", true), DriverGuide.Steps[0]);
    }

    [Fact]
    public void Step_4_starts_the_exported_installer_and_not_the_inf_menu()
    {
        Assert.Contains(Path.GetFileNameWithoutExtension(DriverExport.InstallerName), Plain(4));
        Assert.DoesNotContain(".inf", Plain(4));
    }

    [Fact]
    public void File_is_utf8_with_bom_and_crlf_and_holds_every_step()
    {
        var dir = Path.Combine(Path.GetTempPath(), "SI_guide_" + Guid.NewGuid().ToString("N"), "Dự án 1");
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, DriverGuide.FileName);
            File.WriteAllText(path, "old text that is longer than nothing");
            DriverGuide.Save(path);
            var bytes = File.ReadAllBytes(path);
            Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]);
            var text = File.ReadAllText(path);
            Assert.DoesNotContain("\n", text.Replace("\r\n", ""));
            for (var i = 1; i <= 6; i++) Assert.Contains($"{i}. {Plain(i)}\r\n", text);
            Assert.EndsWith("\r\n\r\n" + DriverGuide.Fallback + "\r\n", text);
            Assert.Equal([path], Directory.GetFiles(dir));
        }
        finally { Directory.Delete(Path.GetDirectoryName(dir)!, true); }
    }
}
