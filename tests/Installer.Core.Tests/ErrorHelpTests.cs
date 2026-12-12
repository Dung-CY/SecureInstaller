using Installer.Core;
using Installer.Core.Errors;
using Installer.Core.Install;
using Xunit;

namespace Installer.Core.Tests;

public class ErrorHelpTests
{
    static ErrorHelp? For(InstallStatus s, int? code, string msg, string? detail = null, bool uninstall = false) =>
        ErrorHelp.For(new InstallOutcome(s, code, msg, detail), "UniKey", uninstall);

    [Fact]
    public void Success_reboot_and_cancel_have_no_help()
    {
        Assert.Null(For(InstallStatus.Success, 0, "ok"));
        Assert.Null(For(InstallStatus.RebootRequired, 3010, "Cần khởi động lại máy"));
        Assert.Null(For(InstallStatus.Failed, null, ErrorText.Cancelled));
    }

    [Fact]
    public void File_in_use_names_the_locked_file_and_points_to_the_tray()
    {
        var h = For(InstallStatus.Failed, null, Strings.IoError,
            "System.IO.IOException: The process cannot access the file 'C:\\Program Files\\UniKey\\UniKeyNT.exe' because it is being used by another process.")!;
        Assert.Equal("File đang mở", h.Label);
        Assert.Contains("UniKeyNT.exe", h.Explain);
        Assert.Contains(h.Steps, s => s.Contains("góc dưới cùng bên tay phải (mũi tên ^ lên)"));
    }

    [Theory]
    [InlineData(1603, "Lỗi 1603")]
    [InlineData(1618, "Đang có bộ cài khác")]
    public void Msi_codes_get_their_label(int code, string label) =>
        Assert.Equal(label, For(InstallStatus.Failed, code, "x")!.Label);

    [Fact]
    public void Other_known_failures_get_their_label()
    {
        Assert.Equal("Quá thời gian", For(InstallStatus.Timeout, null, "Quá thời gian cài đặt")!.Label);
        Assert.Equal("Không xóa được", For(InstallStatus.Failed, null, Strings.UninstallFolderFailed, uninstall: true)!.Label);
        Assert.Equal("Không đủ quyền", For(InstallStatus.Failed, null, Strings.AccessDenied)!.Label);
        Assert.Equal("Ổ đĩa đầy", For(InstallStatus.Failed, null, Strings.IoError, "IOException: There is not enough space on the disk.")!.Label);
        Assert.Equal("Gói bị hỏng", For(InstallStatus.Failed, null, Strings.PackageCorrupt)!.Label);
        Assert.Equal("Thiếu công cụ gỡ", For(InstallStatus.Failed, null, Strings.BcuMissing, uninstall: true)!.Label);
        Assert.Equal("Gỡ chưa xong", For(InstallStatus.Failed, null, Strings.UninstallIncomplete, uninstall: true)!.Label);
        var drv = For(InstallStatus.Failed, 5, Strings.DriverInstallFailed, "pnputil hp.inf: mã thoát 5")!;
        Assert.Equal("Không cài được driver", drv.Label);
        Assert.Contains(drv.Steps, s => s.Contains("Cài ngay"));
        Assert.Equal("Không gỡ tự động được", For(InstallStatus.Blocked, null, Strings.NoUninstall, uninstall: true)!.Label);
    }

    [Fact]
    public void Unknown_failure_still_gets_generic_steps_and_words_follow_the_action()
    {
        var h = For(InstallStatus.Failed, 5, "Lỗi cài đặt (mã 5)")!;
        Assert.Equal("Lỗi", h.Label);
        Assert.Equal("Lỗi cài đặt (mã 5)", h.Explain);
        Assert.NotEmpty(h.Steps);
        Assert.Contains(h.Steps, s => s.Contains("cài lại"));
        Assert.Contains(For(InstallStatus.Failed, 5, "x", uninstall: true)!.Steps, s => s.Contains("gỡ lại"));
    }
}
