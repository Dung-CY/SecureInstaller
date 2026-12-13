using System.Text.RegularExpressions;
using Installer.Core.Install;

namespace Installer.Core.Errors;

/// <summary>A failed install/uninstall told in plain words: a short label, what happened and the steps that fix it.</summary>
public sealed record ErrorHelp(string Label, string Explain, IReadOnlyList<string> Steps)
{
    public const string Tray = "góc dưới cùng bên tay phải (mũi tên ^ lên)";

    /// <summary>Null when there is nothing to fix (success, reboot needed, cancelled by the user).</summary>
    public static ErrorHelp? For(InstallOutcome o, string name, bool uninstall)
    {
        if (o.Status is InstallStatus.Success or InstallStatus.RebootRequired || o.Message == ErrorText.Cancelled) return null;
        var act = uninstall ? "gỡ" : "cài";
        var again = $"Khi hàng đợi chạy xong, {act} lại {name}.";
        var restart = $"Vẫn lỗi: khởi động lại máy rồi {act} ngay sau khi mở máy.";
        var detail = o.Detail ?? "";
        var told = o.Note is null ? o.Message : o.Message + " " + o.Note;

        if (detail.Contains("being used by another process", StringComparison.OrdinalIgnoreCase))
        {
            var file = Regex.Match(detail, @"'([^']+)'") is { Success: true } m ? Path.GetFileName(m.Groups[1].Value) : null;
            return new("File đang mở", (file is null ? "Một file" : $"File {file}") + " đang được một chương trình khác dùng.",
                new[] { $"Tắt {name} đang chạy: nếu biểu tượng nằm ở {Tray}, chuột phải biểu tượng → Thoát (Exit).", again, restart });
        }
        if (detail.Contains("not enough space", StringComparison.OrdinalIgnoreCase) || detail.Contains("disk full", StringComparison.OrdinalIgnoreCase))
            return new("Ổ đĩa đầy", "Ổ đĩa không còn đủ chỗ trống.",
                new[] { "Dọn bớt ổ C: (thùng rác, thư mục Downloads, Disk Cleanup).", again });
        if (o.Status == InstallStatus.Timeout)
            return new("Quá thời gian", o.Message + ": bộ cài chạy quá lâu hoặc đang chờ một hộp thoại.",
                new[] { "Xem thanh tác vụ có cửa sổ nào của bộ cài đang chờ bấm không.", restart, "Nếu lần nào cũng vậy: báo quản trị tăng thời gian chờ của gói." });
        if (o.Status == InstallStatus.Blocked)
            return new("Không gỡ tự động được", o.Message + ".",
                new[] { $"Gỡ {name} bằng tay trong Settings → Apps (Cài đặt → Ứng dụng).", "Báo quản trị để bổ sung cách gỡ cho gói." });

        switch (o.ExitCode)
        {
            case 1603:
                return new("Lỗi 1603", "Bộ cài MSI báo lỗi chung (đã thử lại 1 lần).",
                    new[] { $"Khởi động lại máy rồi {act} lại {name}.", $"Nếu máy có bản {name} cũ: gỡ bản cũ trước.",
                            "Chi tiết lỗi ở file log MSI trong %ProgramData%\\SecureInstaller\\logs\\msi." });
            case 1618:
                return new("Đang có bộ cài khác", "Mã thoát 1618: Windows đang chạy một bộ cài khác (thường là Windows Update).",
                    new[] { $"Đợi 5–10 phút cho Windows Update chạy xong rồi {act} lại {name}; không cần khởi động lại." });
        }

        return o.Message switch
        {
            Strings.UninstallFolderFailed => new("Không xóa được", o.Message + ": có file đang mở hoặc bị khóa.",
                new[] { $"Tắt {name} nếu đang chạy (biểu tượng ở {Tray} → chuột phải → Thoát).", again, restart,
                        "Kiểm tra phần mềm diệt virus có đang chặn thư mục không." }),
            Strings.AccessDenied => new("Không đủ quyền", o.Message,
                new[] { "Kiểm tra phần mềm diệt virus có đang chặn không.", again, restart }),
            Strings.PackageCorrupt or Strings.VaultTampered => new("Gói bị hỏng", o.Message,
                new[] { "Chép lại thư mục SecureInstaller (USB có thể bị lỗi) rồi thử lại.", "Vẫn lỗi: báo quản trị đóng gói lại." }),
            Strings.DriverNotTaken => new("Thiết bị chưa nhận driver", told,
                new[] { "Rút cáp USB của thiết bị, đợi vài giây rồi cắm lại.", "Bấm Cài ngay lần nữa.", restart }),
            Strings.DriverInstallFailed => new("Không cài được driver", told,
                new[] { "Rút cáp USB của thiết bị, đợi vài giây rồi cắm lại, bấm Cài ngay lần nữa.", "Vẫn lỗi: khởi động lại máy rồi bấm Cài ngay ở lần mở đầu tiên.",
                        "Vẫn lỗi: bấm “Chép chi tiết lỗi” (có mã lỗi của Windows) và gửi cho quản trị để đổi driver khác." }),
            Strings.IoError => new("Lỗi đọc/ghi", o.Message,
                new[] { "Kiểm tra USB/ổ đĩa còn cắm chắc và còn chỗ trống.", again }),
            Strings.BcuMissing => new("Thiếu công cụ gỡ", o.Message,
                new[] { "Chép lại đủ thư mục tools\\BCU cạnh SecureInstaller.exe từ bản phát hành.", again }),
            Strings.UninstallIncomplete => new("Gỡ chưa xong", o.Message + ": phần mềm vẫn còn trong danh sách ứng dụng.",
                new[] { $"Tắt {name} nếu đang chạy.", again, $"Vẫn còn: gỡ bằng tay trong Settings → Apps (Cài đặt → Ứng dụng)." }),
            _ => new("Lỗi", o.Message, new[] { again, restart, "Vẫn lỗi: bấm “Chép chi tiết lỗi” và gửi cho quản trị." }),
        };
    }
}
