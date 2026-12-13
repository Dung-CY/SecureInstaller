using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Installer.Core.Drivers;
using Installer.Core.Install;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Platform;
using Installer.Core.Vault;

namespace Installer.Core.Errors;

/// <summary>An error of the program itself, the Detail of an app-error log entry. Kind: "app" or "update".</summary>
public sealed record AppError(string Kind, string? Screen, string Type, string Text);

/// <summary>One row of Quản trị › Lỗi: the same fault on every PC together, without saying which PCs. Every text is masked (<see cref="Redact"/>).
/// State: New, Fixed or Again (StateText is what the admin reads). Newest: the time of its last report, kept by a "fixed" mark.</summary>
public sealed record ErrorRow(string Key, string Title, string Sub, string Category, int Count, IReadOnlyList<string> Versions, IReadOnlyList<string> Windows,
    DateTimeOffset First, DateTimeOffset Last, string State, string StateText, string Detail, string? Excerpt)
{
    public const string New = "Mới", Fixed = "Đã sửa", Again = "Vẫn còn lỗi";
}

public static class ErrorReports
{
    public const string AppAction = "app-error";
    /// <summary>The admin's "Đánh dấu đã sửa".</summary>
    public const string FixedAction = "error-fixed";
    public static readonly TimeSpan Window = TimeSpan.FromDays(90);
    public const string ProgramCategory = "Chương trình", UpdateCategory = "Cập nhật", InstallCategory = "Cài phần mềm", UninstallCategory = "Gỡ phần mềm", DeviceCategory = "Máy in, máy scan";
    const int MaxText = 8000;

    // ---------- on the PC that has the error ----------

    static readonly Lazy<string?> App = new(() => Environment.ProcessPath is { } p && ClientInstall.FileVersion(p) is { } v ? ClientInstall.StripCommit(v) : null);
    /// <summary>The version of the running program, null when its file has none.</summary>
    public static string? AppVersion => App.Value;
    public static string WindowsVersion => Win.Value;
    static readonly Lazy<string> Win = new(() =>
    {
        var build = Environment.OSVersion.Version.Build;
        string? name = null;
        try { name = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion", null) as string; } catch (Exception) { }
        return $"Windows {(build >= 22000 ? "11" : "10")}{(string.IsNullOrWhiteSpace(name) ? "" : " " + name)} ({build})";
    });

    /// <summary>Puts the program's and Windows' version on an entry that tells of an error; every log writer calls it.</summary>
    public static LogEntry Stamp(LogEntry e) => e.AppVersion is null && IsError(e) ? e with { AppVersion = App.Value, Windows = Win.Value } : e;

    static bool IsError(LogEntry e) => e.Action is AppAction or DriverReports.ProblemAction
        || e.Action is "install" or "uninstall" or DriverReports.InstallAction or DriverExport.Action && e.Status is nameof(InstallStatus.Failed) or nameof(InstallStatus.Timeout) or nameof(InstallStatus.Blocked);

    /// <summary>Null for what is not a fault of the program: cancelled, no server, session lost, a message meant for the user.</summary>
    public static AppError? From(Exception ex, string kind, string? screen)
    {
        while (ex is AggregateException { InnerExceptions.Count: 1 } a) ex = a.InnerExceptions[0];
        if (ex is OperationCanceledException or ServerUnreachableException or SessionExpiredException or SessionBusyException or System.Net.Http.HttpRequestException
            or UserMessageException or BadCredentialsException or AccountLockedException || ex.StackTrace is null) return null;
        var text = ex.ToString();
        return new(kind, screen, ex.GetType().Name, text.Length > MaxText ? text[..MaxText] : text);
    }

    public static LogEntry ToLog(AppError e, DateTimeOffset at, string user, string host) =>
        new(at, user, host, null, AppAction, null, null, "Failed", null, JsonSerializer.Serialize(e, Json.Options));

    public static AppError? ReadApp(string? detail)
    {
        if (detail is null || detail.Length > 64 * 1024) return null;
        try { return JsonSerializer.Deserialize<AppError>(detail, Json.Options) is { Type: not null, Text: not null } e ? e : null; }
        catch (Exception) { return null; }
    }

    /// <summary>The same fault has the same key: the exception and the first method of ours it went through.</summary>
    public static string KeyOf(AppError e) => $"{e.Kind}|{e.Type}|{Method(e.Text) ?? Plain(e.Text.Split('\n')[0])}";

    static readonly Regex Frame = new(@"^\s+at (?:SecureInstaller|Installer)\.([\w.<>`+\[\]]+)\(", RegexOptions.Compiled | RegexOptions.Multiline);
    static readonly Regex Async = new(@"<(\w+)>[\w_]*(?:\.MoveNext)?", RegexOptions.Compiled);
    static string? Method(string text) => Frame.Match(text) is { Success: true } m
        ? string.Join('.', Async.Replace(m.Groups[1].Value, "$1").Replace('+', '.').Split('.').Where(p => p is not ("MoveNext" or "")).TakeLast(2)) : null;

    /// <summary>A message without what differs from PC to PC: quoted names, paths, numbers.</summary>
    static string Plain(string s)
    {
        s = Regex.Replace(s, @"'[^']*'|""[^""]*""|[A-Za-z]:\\\S*|\\\\\S+", "…");
        s = Regex.Replace(s, @"\d+", "#").Trim();
        return s.Length > 160 ? s[..160] : s;
    }

    // ---------- for the admin ----------

    sealed record Fault(string Key, string Title, string Sub, string Category, LogEntry Entry, string Detail);

    static Fault? Read(LogEntry e, IReadOnlyDictionary<string, string> names)
    {
        if (!IsError(e)) return null;
        var detail = e.Detail ?? "";
        // no server is not a fault, as in From
        if (e.Action != AppAction && new[] { Strings.ServerUnreachable, Strings.ServerBusy, Strings.SessionLost }.Any(detail.Contains)) return null;
        var parts = detail.Split("; ");
        // entries of before 3.3.2 name the removed version first
        var message = parts[e.Action == "uninstall" && parts.Length > 1 && e.PackageVersion is { Length: > 0 } ver && parts[0].EndsWith(" " + ver) ? 1 : 0].Split(MsiInstaller.LogNote)[0];
        var name = e.PackageId is { } id ? names.GetValueOrDefault(id) ?? id : "phần mềm";
        switch (e.Action)
        {
            case AppAction:
                if (ReadApp(detail) is not { } a) return null;
                var update = a.Kind == "update";
                return new(KeyOf(a), update ? "Lỗi khi cập nhật chương trình" : a.Screen is { } s ? $"Chương trình báo lỗi ở {s}" : "Chương trình báo lỗi",
                    Method(a.Text) is { } at ? $"{a.Type} · {at}" : a.Type, update ? UpdateCategory : ProgramCategory, e, a.Text);
            case DriverReports.ProblemAction:
                if (DriverReports.Parse(detail) is not { } r) return null;
                var state = DriverReports.StateOf(r);
                return new($"device|{r.Device.Key.ToUpperInvariant()}|{state}", $"{r.Device.Name}: {Lower(state)}", r.Tried ?? "Chưa thử sửa được", DeviceCategory, e,
                    $"Thiết bị: {r.Device.Name} ({r.Device.Key}){Environment.NewLine}Mã phần cứng: {string.Join(", ", r.Device.HardwareIds)}{Environment.NewLine}Tình trạng: {r.Problem ?? r.Note}{Environment.NewLine}Đã thử: {r.Tried ?? "—"}");
            case DriverReports.InstallAction or DriverExport.Action:
                var why = DriverReports.Parse(detail)?.Note ?? message;
                // these two already came as driver-problem
                if (why.Contains(ErrorText.Cancelled) || why.Contains(Strings.DriverNotTaken) || why.Contains(Strings.DriverInstallFailed)) return null;
                return new($"{e.Action}|{e.PackageId}|{Plain(why)}", $"{name}: {Lower(why.Split("; ")[0])}", e.Action == DriverExport.Action ? "Tải driver cho máy khác" : "Cài driver",
                    DeviceCategory, e, why);
            default:
                var uninstall = e.Action == "uninstall";
                Enum.TryParse<InstallStatus>(e.Status, out var status);
                if (detail.Contains(ErrorText.Cancelled) || ErrorHelp.For(new(status, e.ExitCode, message, detail), name, uninstall) is not { } help) return null;
                var title = $"{name} {e.PackageVersion}".Trim();
                return new($"{e.Action}|{e.PackageId}|{e.PackageVersion}|{e.ExitCode}|{help.Label}|{(e.ExitCode is null && help.Label == "Lỗi" ? Plain(message) : "")}",
                    $"{title}: {Lower(help.Explain)}".TrimEnd('.'), (e.ExitCode is { } c ? $"Mã thoát {c}. " : "") + (e.Excerpt is null ? message : "Có kèm đoạn log của bộ cài"),
                    uninstall ? UninstallCategory : InstallCategory, e, detail);
        }
    }

    static string Lower(string s) => s.Length > 1 && !char.IsUpper(s[1]) ? char.ToLower(s[0]) + s[1..] : s;

    /// <summary>The errors of the last 90 days, the ones to look at first. <paramref name="marksFrom"/>: on a server any account can write a
    /// log entry, so only this account's marks count. <paramref name="hide"/>: names to mask that the log does not know (the server).</summary>
    public static List<ErrorRow> Group(IReadOnlyList<LogEntry> log, Catalog catalog, DateTimeOffset now, string? marksFrom = null,
        IEnumerable<string>? hide = null)
    {
        var names = catalog.Packages.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.Last().Name);
        var redact = new Redact(log, catalog, hide);
        var marks = log.Where(e => e.Action == FixedAction && (marksFrom is null || string.Equals(e.Username, marksFrom, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(e => e.Ts).SelectMany(e => Marks(e.Detail)).GroupBy(m => m.Key).ToDictionary(g => g.Key, g => g.Last());
        return log.Where(e => e.Ts >= now - Window).Select(e => Read(e, names)).OfType<Fault>().GroupBy(f => f.Key).Select(g =>
        {
            var all = g.OrderByDescending(f => f.Entry.Ts).ToList();
            var last = all[0];
            var (state, text) = State(all, marks.GetValueOrDefault(g.Key));
            return new ErrorRow(g.Key, redact.Text(last.Title), redact.Text(last.Sub), last.Category, all.Count,
                Versions(all.Select(f => f.Entry.AppVersion)), all.Select(f => f.Entry.Windows).OfType<string>().Distinct().Order().ToList(),
                all[^1].Entry.Ts, last.Entry.Ts, state, text, redact.Text(last.Detail),
                all.Select(f => f.Entry.Excerpt).FirstOrDefault(x => x is not null) is { } log1 ? redact.Text(log1) : null);
        }).OrderBy(r => r.State == ErrorRow.Fixed ? 1 : 0).ThenByDescending(r => r.Last).ToList();
    }

    static List<string> Versions(IEnumerable<string?> v) =>
        v.OfType<string>().Distinct().OrderBy(x => x, Comparer<string>.Create((a, b) => ClientInstall.CompareVersions(a, b) ?? string.CompareOrdinal(a, b))).ToList();

    static (string, string) State(List<Fault> all, Mark? mark)
    {
        if (mark is null) return (ErrorRow.New, ErrorRow.New);
        var after = mark.Version is { } fixedIn
            ? all.Where(f => f.Entry.AppVersion is { } v && ClientInstall.CompareVersions(v, fixedIn) >= 0).ToList()
            : all.Where(f => f.Entry.Ts.ToUnixTimeMilliseconds() > mark.Newest).ToList();
        if (after.Count == 0) return (ErrorRow.Fixed, mark.Version is null ? "Đã sửa gói" : $"Đã sửa ở {mark.Version}");
        return (ErrorRow.Again, Versions(after.Select(f => f.Entry.AppVersion)) is [.., var newest] ? $"{ErrorRow.Again} ({newest})" : ErrorRow.Again);
    }

    /// <summary>Version null: the package or driver was fixed, not the program; then a report newer than Newest (Unix ms) brings the row back.</summary>
    sealed record Mark(string Key, string? Version, long Newest, string? Title);

    static IEnumerable<Mark> Marks(string? detail)
    {
        try { return JsonSerializer.Deserialize<List<Mark?>>(detail ?? "[]")?.OfType<Mark>().Where(m => m.Key is not null).ToList() ?? new(); }
        catch (Exception) { return Array.Empty<Mark>(); }
    }

    public static LogEntry FixedLog(IEnumerable<ErrorRow> rows, string? version, string user, string host, DateTimeOffset now) =>
        new(now, user, host, null, FixedAction, null, version, "ok", null,
            JsonSerializer.Serialize(rows.Select(r => new Mark(r.Key, version, Math.Min(r.Last.ToUnixTimeMilliseconds(), now.ToUnixTimeMilliseconds()), r.Title))));

    /// <summary>The Detail of either action for the log screen.</summary>
    public static string? DetailText(LogEntry e) => e.Action switch
    {
        AppAction => ReadApp(e.Detail)?.Text,
        FixedAction => string.Join(Environment.NewLine, Marks(e.Detail).Select(m => m.Title ?? m.Key)),
        _ => null,
    };

    // ---------- "Đóng gói gửi hỗ trợ…" ----------

    /// <summary>One file of the zip: exactly the text the preview shows.</summary>
    public sealed record PackItem(string FileName, string Title, string Text);

    public static List<PackItem> Pack(IReadOnlyList<ErrorRow> rows)
    {
        var items = new List<PackItem>();
        for (var i = 0; i < rows.Count; i++)
        {
            var (r, n) = (rows[i], i + 1);
            var t = new StringBuilder()
                .AppendLine($"Lỗi {n}: {r.Title}").AppendLine(r.Sub)
                .AppendLine($"Loại: {r.Category} · Số lần: {r.Count} · Từ {r.First.ToLocalTime():dd/MM/yyyy} đến {r.Last.ToLocalTime():dd/MM/yyyy HH:mm}")
                .AppendLine($"SecureInstaller: {Or(r.Versions)}").AppendLine($"Windows: {Or(r.Windows)}").AppendLine($"Trạng thái: {r.StateText}")
                .AppendLine().AppendLine("Chi tiết lần gần nhất:").AppendLine(r.Detail.Length == 0 ? "—" : r.Detail);
            items.Add(new($"loi-{n:00}.txt", $"Lỗi {n}: {r.Title}", t.ToString()));
            if (r.Excerpt is { } log) items.Add(new($"loi-{n:00}-log.txt", $"Lỗi {n}: đoạn log của bộ cài", log));
        }
        return items;
        static string Or(IReadOnlyList<string> v) => v.Count == 0 ? "không rõ" : string.Join(", ", v);
    }

    public static void SavePack(IEnumerable<PackItem> items, string path)
    {
        var tmp = path + ".part";
        try
        {
            using (var zip = new System.IO.Compression.ZipArchive(File.Create(tmp), System.IO.Compression.ZipArchiveMode.Create))
                foreach (var i in items)
                    using (var w = new StreamWriter(zip.CreateEntry(i.FileName).Open(), new UTF8Encoding(true))) w.Write(i.Text);
            File.Move(tmp, path, true);
        }
        catch { try { File.Delete(tmp); } catch (Exception) { } throw; }
    }
}
