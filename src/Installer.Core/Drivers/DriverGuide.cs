using System.Text;
using Installer.Core.Platform;

namespace Installer.Core.Drivers;

/// <summary>"Hướng dẫn cài chung": one text for the page (bold parts) and for the file beside exported drivers.</summary>
public static class DriverGuide
{
    public const string FileName = "HUONG-DAN-CAI-DRIVER.txt";
    public const string Title = "Hướng dẫn cài chung";
    public const string Subtitle = "Dùng cho mọi máy in, máy scan cắm USB.";
    /// <summary>A note of its own after the steps.</summary>
    public const string Fallback = "Nếu CAI-DRIVER bị chặn: mở Device Manager, bấm chuột phải thiết bị → Update driver → Browse my computer for drivers → chọn thư mục driver đó.";

    /// <summary>The six steps; each is a run of parts, bold or not.</summary>
    public static IReadOnlyList<IReadOnlyList<(string Text, bool Bold)>> Steps { get; } = new[]
    {
        "Cắm cáp USB và **bật nguồn** máy in hoặc máy scan. Đợi khoảng 1 phút xem Windows có tự nhận không.",
        "Máy có SecureInstaller: mở mục **Máy in, máy scan**, bấm **Cài ngay**.",
        "Máy không có SecureInstaller: trên máy có SecureInstaller, mở mục **Máy in, máy scan**, tích driver (máy scan thì giữ dấu tích **Kèm phần mềm scan**), bấm **Tải về…**, lưu vào USB.",
        // Not "right-click the .inf → Install": Microsoft documents that menu for [DefaultInstall] sections, which signed device drivers must not have.
        "Sang máy kia, mở thư mục **Driver may in**, vào thư mục mang tên máy, **bấm đúp tệp CAI-DRIVER**, bấm Yes, đợi báo XONG.",
        "**Rút cáp USB rồi cắm lại.** Windows tự nhận thiết bị.",
        "In thử: Settings → Printers & scanners → chọn máy in (Windows 10: bấm thêm Manage) → Printer properties → **Print Test Page**.",
    }.Select(s => (IReadOnlyList<(string, bool)>)s.Split("**").Select((t, i) => (t, i % 2 == 1)).Where(p => p.t.Length > 0).ToList()).ToList();

    /// <summary>Writes the guide as plain text (UTF-8 with BOM, CRLF), replacing a file of that name. Throws when it cannot be written.</summary>
    public static void Save(string path)
    {
        var lines = Steps.Select((s, i) => $"{i + 1}. {string.Concat(s.Select(p => p.Text))}\r\n");
        var text = $"{Title.ToUpperInvariant()}\r\n{Subtitle}\r\n\r\n{string.Join("\r\n", lines)}\r\n{Fallback}\r\n";
        AtomicCopy.Write(path, [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text)]);
    }
}
