namespace Installer.Core;

public static class Strings
{
    public const string UnsafePath = "Đường dẫn đích không an toàn.";
    public const string WorkspaceUnsafe = "Không tạo được thư mục làm việc an toàn.";
    public const string VaultTampered = "Kho bị sửa đổi, không thể sử dụng.";
    public const string BadCredentials = "Sai tên đăng nhập hoặc mật khẩu.";
    public const string GuestName = "Khách";
    public const string GuestDisabled = "Chế độ khách đang tắt.";
    public const string SessionBusy = "Tài khoản \"{0}\" đang mở trên máy {1} (từ {2:HH:mm}). Đóng phần mềm ở máy đó, hoặc chờ tối đa 3 phút nếu máy đó đã tắt bất thường.";
    public const string AccountLocked = "Tài khoản bị khóa đến {0:HH:mm}.";
    public const string PackageCorrupt = "Gói bị hỏng hoặc không đầy đủ.";
    public const string VaultNotFound = "Không tìm thấy kho (thư mục vault) cạnh SecureInstaller.exe.";
    public const string IoError = "Không đọc/ghi được dữ liệu. Hãy kiểm tra USB hoặc ổ đĩa.";
    public const string AccessDenied = "Không đủ quyền truy cập.";
    public const string Unexpected = "Đã xảy ra lỗi không mong muốn.";
    public const string ReadOnlyNotice = "Kho chỉ đọc — nhật ký được lưu tạm trên máy này";
    public const string VaultInfo = "Kho phiên bản {0} · cập nhật {1:dd/MM/yyyy}";
    public const string NoUninstall = "Phần mềm này không hỗ trợ gỡ tự động";
    public const string Uninstalled = "Đã gỡ cài đặt";
    public const string UninstallTimeout = "Quá thời gian gỡ cài đặt";
    public const string UninstallIncomplete = "Gỡ chưa hoàn tất";
    public const string UninstallFolderFailed = "Không xóa được thư mục cài đặt";
    public const string BcuMissing = "Thiếu công cụ gỡ Bulk Crap Uninstaller (thư mục tools\\BCU cạnh SecureInstaller.exe) — chép lại đủ thư mục tools";
    public const string NotInVault = "Không có trong kho";
    public const string PackageHidden = "Phần mềm đang ẩn";
    public const string ReasonWindowsCracked = "Windows có dấu hiệu crack";
    public const string ReasonOfficeCracked = "Office có dấu hiệu crack";
    public const string ReasonInstalledGte = "Đã cài phiên bản {0} (bằng hoặc mới hơn)";
    public const string ReasonKeywordFiles = "Phát hiện {0} file chứa từ khóa";
    public const string ReasonRequireInternet = "Yêu cầu kết nối internet";
    public const string SecureBootDefaultMessage = "Máy cần tắt Secure Boot trước khi cài đặt phần mềm. Vui lòng tắt Secure Boot trong BIOS rồi khởi động lại.";
    public const string ServerUnreachable = "Không kết nối được máy chủ. Kiểm tra mạng hoặc VPN rồi bấm Thử lại.";
    public const string ServerBusy = "Máy chủ đang bận, hãy thử lại sau ít phút.";
    public const string ServerNotEmpty = "Máy chủ đã có kho — chỉ nhập vào máy chủ còn trống.";
    public const string PushNameClash = "Tên {0} trùng tài khoản quản trị của máy chủ — đổi tên tài khoản trong kho cũ rồi nhập lại.";
    public const string PushNeedsAdmin = "Thiếu tài khoản và mật khẩu quản trị máy chủ để nhập kho.";
    public const string BlobInUse = "Tệp {0} còn được danh mục dùng.";
    public const string ServerCertMismatch = "Máy chủ không đúng chứng thư đã cấu hình — không kết nối.";
    public const string ServerConfigBroken = "Tệp server.json bị hỏng hoặc thiếu thông tin — hãy chép lại thư mục cài đặt.";
    public const string MustChangePassword = "Bạn cần đổi mật khẩu trước khi tiếp tục.";
    public const string SessionLost = "Phiên làm việc đã kết thúc (tài khoản vừa đăng nhập ở máy khác hoặc mất kết nối quá lâu). Hãy đăng nhập lại.";
    public const string ServerAdminLater = "Quản trị qua máy chủ sẽ có ở bản cập nhật sau.";
    public const string OneAdminOnly = "Máy chủ chỉ có một tài khoản quản trị — không tạo, đổi quyền hay đặt lại mật khẩu quản trị ở đây.";
    public const string AccountRefused = "Máy chủ từ chối thay đổi tài khoản này (đơn vị không có trong danh sách, hoặc thay đổi không được phép).";
    public const string SigningKeyNotSaved = "Không cập nhật được khóa ký trên máy chủ nên mật khẩu chưa được đổi. Hãy thử lại.";
    public const string SigningKeyMismatch = "Mật khẩu đã đổi nhưng khóa ký trên máy chủ vẫn theo mật khẩu cũ. Hãy đổi mật khẩu về mật khẩu cũ (mật khẩu hiện tại là mật khẩu mới vừa đặt) rồi thử lại khi mạng ổn định.";
}
