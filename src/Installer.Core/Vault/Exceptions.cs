namespace Installer.Core.Vault;

public class PackageCorruptException : Exception
{
    public PackageCorruptException(string message) : base(message) { }
    public PackageCorruptException(string message, Exception inner) : base(message, inner) { }
}

public class VaultNotFoundException : Exception
{
    public VaultNotFoundException(string message) : base(message) { }
}

public class VaultTamperedException : Exception
{
    public VaultTamperedException(string message) : base(message) { }
    /// <summary>The message is written for the user (a rolled-back server catalog) and replaces the usual "Kho bị sửa đổi".</summary>
    public bool ShowMessage { get; init; }
}

public class BadCredentialsException : Exception
{
    public BadCredentialsException(string message) : base(message) { }
    public BadCredentialsException(string message, Exception inner) : base(message, inner) { }
}

public class AccountLockedException : Exception
{
    public DateTimeOffset Until { get; }
    public AccountLockedException(DateTimeOffset until) : base(string.Format(Strings.AccountLocked, until.ToLocalTime())) => Until = until;
}

public class GuestDisabledException : Exception
{
    public GuestDisabledException() : base(Strings.GuestDisabled) { }
}

public class NotAdminException : Exception
{
    public NotAdminException(string message) : base(message) { }
}

public class CatalogCommitPendingException : Exception
{
    public CatalogCommitPendingException(Exception inner)
        : base("Catalog đã được ghi nhưng chưa ký xong; sẽ hoàn tất ở lần mở kho tiếp theo", inner) { }
}

public class MasterTamperedException : Exception
{
    public MasterTamperedException() : base("Dữ liệu tổng bị sửa ngoài phần mềm hoặc bị hỏng — đang không dùng. Quản trị khôi phục bản sao lưu ở tab Danh sách máy.") { }
}

public class SessionBusyException : Exception
{
    public SessionBusyException(string message) : base(message) { }
}

public class ServerUnreachableException : Exception
{
    public ServerUnreachableException(string message) : base(message) { }
}

/// <summary>The server no longer knows the token (expired, ended, or the session lock was lost).</summary>
public class SessionExpiredException : Exception
{
    public SessionExpiredException() : base("Phiên làm việc đã hết hạn.") { }
}
