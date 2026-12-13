using System.Security.Cryptography;
using Installer.Core.Vault;

namespace Installer.Core.Errors;

public static class ErrorText
{
    public const string CommitPending = "Thay đổi đã ghi một phần; hãy mở lại ứng dụng để hoàn tất.";
    public const string Cancelled = "Người dùng hủy cài đặt";

    /// <summary>Told of errors the user only sees as a general sentence; the app sends them to the admin. Null in tests and tools.</summary>
    public static Action<Exception>? Unexpected { get; set; }

    public static string ForUser(Exception ex)
    {
        var text = Words(ex);
        if (text is Strings.Unexpected or Strings.IoError or Strings.AccessDenied) try { Unexpected?.Invoke(ex); } catch (Exception) { }
        return text;
    }

    static string Words(Exception ex) => ex switch
    {
        CatalogCommitPendingException => CommitPending,
        UnsafePathException or WorkspaceUnsafeException or InvalidDataException or NotAdminException
            or BadCredentialsException or AccountLockedException => ex.Message,
        ServerUnreachableException or SessionBusyException or SessionExpiredException => ex.Message,
        HttpRequestException => Strings.ServerUnreachable,
        VaultNotFoundException => Strings.VaultNotFound,
        PackageCorruptException => Strings.PackageCorrupt,
        VaultTamperedException { ShowMessage: true } => ex.Message,
        VaultTamperedException or CryptographicException => Strings.VaultTampered,
        UnauthorizedAccessException => Strings.AccessDenied,
        IOException => Strings.IoError,
        OperationCanceledException => Cancelled,
        UserMessageException => ex.Message,
        _ => Strings.Unexpected
    };
}
