namespace Installer.Core.Notices;

public sealed record Notice(string Id, string Title, string Body, bool Important, DateOnly From, DateOnly To, List<string>? Units,
    DateTimeOffset SentAt, string SentBy);

public sealed record NoticeDraft(string Title, string Body, bool Important, DateOnly From, DateOnly To, List<string>? Units)
{
    public const int MaxTitle = 80, MaxBody = 500;

    /// <summary>null = fine, else the reason in Vietnamese.</summary>
    public static string? Check(NoticeDraft d) =>
        string.IsNullOrWhiteSpace(d.Title) ? "Chưa nhập tiêu đề."
        : d.Title.Length > MaxTitle ? "Tiêu đề quá 80 ký tự."
        : string.IsNullOrWhiteSpace(d.Body) ? "Chưa nhập nội dung."
        : d.Body.Length > MaxBody ? "Nội dung quá 500 ký tự."
        : d.To < d.From ? "Ngày kết thúc trước ngày bắt đầu."
        : null;
}

public sealed record NoticeAdminRow(Notice Notice, int Received, int Read);

public sealed record NoticeRead(string Ids, List<string> Notices);
