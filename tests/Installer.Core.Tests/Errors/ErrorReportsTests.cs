using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Installer.Core.Drivers;
using Installer.Core.Errors;
using Installer.Core.Install;
using Installer.Core.Logging;
using Installer.Core.Model;

namespace Installer.Core.Tests.Errors;

public class ErrorReportsTests : IDisposable
{
    static readonly DateTimeOffset Now = new(2026, 12, 13, 9, 0, 0, TimeSpan.FromHours(7));
    readonly string _tmp = Directory.CreateTempSubdirectory("SI_err_").FullName;
    public void Dispose() => Directory.Delete(_tmp, true);

    static Catalog Vault(params PackageEntry[] p) => Catalog.Empty() with { Packages = p.ToList(), Units = new() { "LamThao", "Công an xã" } };
    static PackageEntry Pkg(string id, string name, string version) =>
        new(id, name, version, InstallerType.Msi, "a.msi", "", null, 900, new DetectRule(null, null), new(), new(), new(), "b", "s", "k");

    static LogEntry E(string action, string? pkg, string? version, string status, int? exit, string? detail, string host = "PTH-TT-01", DateTimeOffset? at = null, string app = "3.3.0", string win = "Windows 11 24H2 (26100)", string user = "dungcy") =>
        new(at ?? Now, user, host, "SN12345", action, pkg, version, status, exit, detail, AppVersion: app, Windows: win);

    static AppError Thrown(string text = "x")
    {
        try { Throws(text); return null!; } catch (Exception ex) { return ErrorReports.From(ex, "app", "màn hình Danh sách máy")!; }
    }
    static void Throws(string text) => throw new InvalidOperationException(text);

    static List<ErrorRow> Rows(params LogEntry[] log) => ErrorReports.Group(log, Vault(Pkg("libreoffice", "LibreOffice", "25.8")), Now.AddHours(1));

    [Fact]
    public void The_same_fault_on_many_machines_is_one_row_without_any_machine()
    {
        var rows = Rows(
            E("install", "libreoffice", "25.8", "Failed", 1603, "Lỗi cài đặt", "PC-1"),
            E("install", "libreoffice", "25.8", "Failed", 1603, "Lỗi cài đặt", "PC-2", Now.AddDays(-2), "3.2.0", "Windows 10 22H2 (19045)") with { Excerpt = "Return value 3" },
            E("install", "libreoffice", "25.9", "Failed", 1603, "Lỗi cài đặt", "PC-1", Now.AddDays(-1)),
            E("install", "libreoffice", "25.8", "Success", 0, null), E("install", "libreoffice", "25.8", "Failed", 1602, ErrorText.Cancelled),
            E("install", "libreoffice", "25.8", "Failed", 1603, "Lỗi cài đặt", at: Now.AddDays(-91)));
        Assert.Equal(2, rows.Count);
        var r = rows[0];
        Assert.Equal("LibreOffice 25.8: bộ cài MSI báo lỗi chung (đã thử lại 1 lần)", r.Title);
        Assert.Equal(("Cài phần mềm", 2, "Mới", Now, "Return value 3"), (r.Category, r.Count, r.StateText, r.Last, r.Excerpt));
        Assert.Equal(new[] { "3.2.0", "3.3.0" }, r.Versions);
        Assert.Equal(new[] { "Windows 10 22H2 (19045)", "Windows 11 24H2 (26100)" }, r.Windows);
        Assert.DoesNotContain("PC-", JsonSerializer.Serialize(rows));
    }

    [Fact]
    public void Program_errors_are_grouped_by_where_they_happened_not_by_their_words()
    {
        var (a, b) = (Thrown("tệp 'C:\\a.txt' dòng 1"), Thrown("tệp 'D:\\b.txt' dòng 22"));
        Assert.Equal(ErrorReports.KeyOf(a), ErrorReports.KeyOf(b));
        var other = new AppError("app", null, "InvalidOperationException", "x\n   at Installer.App.ViewModels.MachinesViewModel.<LoadAsync>d__12.MoveNext() in C:\\x.cs:line 3");
        Assert.EndsWith("|MachinesViewModel.LoadAsync", ErrorReports.KeyOf(other));
        var row = Assert.Single(Rows(ErrorReports.ToLog(a, Now, "u", "PC"), ErrorReports.ToLog(b, Now, "u", "PC")));
        Assert.Equal(("Chương trình báo lỗi ở màn hình Danh sách máy", "Chương trình", 2), (row.Title, row.Category, row.Count));
        Assert.StartsWith("InvalidOperationException", row.Sub);
        Assert.Empty(Rows(ErrorReports.ToLog(a, Now, "u", "PC") with { Detail = "{x" }, ErrorReports.ToLog(a, Now, "u", "PC") with { Detail = null }));
    }

    [Fact]
    public void Removing_an_old_version_is_named_by_its_failure_and_no_server_is_no_fault()
    {
        var old = Rows(E("uninstall", "libreoffice", "24.2", "Failed", 1, "LibreOffice 24.2; Gỡ chưa xong", at: Now));
        var now = Rows(E("uninstall", "libreoffice", "24.2", "Failed", 1, "Gỡ chưa xong; LibreOffice 24.2", at: Now));
        Assert.Equal(now[0].Key, old[0].Key);
        Assert.DoesNotContain("24.2: libreOffice", old[0].Title);
        Assert.Empty(Rows(E("install", "libreoffice", "25.8", "Failed", null, Strings.ServerUnreachable + "; chi tiết")));
        var msi = Rows(E("install", "libreoffice", "25.8", "Failed", 1625, @"Cài đặt thất bại (mã 1625). Log chi tiết: C:\ProgramData\a.log"))[0];
        Assert.DoesNotContain("a.log", msi.Title + msi.Sub);
    }

    [Fact]
    public void A_wrong_clock_does_not_hide_later_reports_behind_a_mark()
    {
        LogEntry Fail(int minutes) => E("install", "libreoffice", "25.8", "Failed", 1603, "x", at: Now.AddMinutes(minutes));
        var mark = ErrorReports.FixedLog(Rows(Fail(60 * 24 * 30)), null, "admin", "PC-ADMIN", Now);
        Assert.Equal("Vẫn còn lỗi", Rows(Fail(5), mark)[0].State);
    }

    [Fact]
    public void Expected_stops_are_not_errors()
    {
        static Exception T(Exception ex) { try { throw ex; } catch (Exception e) { return e; } }
        Assert.Null(ErrorReports.From(T(new OperationCanceledException()), "app", null));
        Assert.Null(ErrorReports.From(T(new UserMessageException("x")), "app", null));
        Assert.Null(ErrorReports.From(T(new AggregateException(T(new TaskCanceledException()))), "app", null));
        Assert.Equal("IOException", ErrorReports.From(T(new AggregateException(T(new IOException("x")))), "app", null)!.Type);
        Assert.InRange(ErrorReports.From(T(new IOException(new string('x', 100_000))), "app", null)!.Text.Length, 1, 8000);
    }

    [Fact]
    public void A_fix_by_version_hides_the_row_until_that_version_fails_too()
    {
        LogEntry Fail(string v, int minutes = 0) => E("install", "libreoffice", "25.8", "Failed", 1603, "x", at: Now.AddMinutes(minutes), app: v);
        LogEntry Mark(string? v, params LogEntry[] seen) => ErrorReports.FixedLog(Rows(seen), v, "admin", "PC-ADMIN", Now);
        var mark = Mark("3.3.1", Fail("3.3.0"));
        Assert.Equal(("Đã sửa", "Đã sửa ở 3.3.1"), (Rows(Fail("3.3.0"), mark)[0].State, Rows(Fail("3.3.0"), mark)[0].StateText));
        Assert.Equal("Đã sửa", Rows(Fail("3.3.0"), Fail("3.3.0", 30), mark)[0].State);                // an old program still fails: known
        Assert.Equal("Vẫn còn lỗi (3.4.0)", Rows(Fail("3.3.0"), Fail("3.4.0", 1), mark)[0].StateText);
        var package = Mark(null, Fail("3.3.0"));
        Assert.Equal("Đã sửa gói", Rows(Fail("3.3.0"), package)[0].StateText);
        Assert.Equal("Vẫn còn lỗi", Rows(Fail("3.3.0"), Fail("3.3.0", 5), package)[0].State);
        Assert.Equal("Mới", ErrorReports.Group(new[] { Fail("3.3.0"), mark with { Username = "lamthao" } }, Vault(), Now, "admin")[0].State);   // server: not the admin's mark
        Assert.Equal("LibreOffice 25.8: bộ cài MSI báo lỗi chung (đã thử lại 1 lần)", ErrorReports.DetailText(mark));
    }

    [Fact]
    public void A_device_problem_is_told_once_not_again_by_its_failed_install()
    {
        var d = new UsbDevice(@"USB\VID_04A9&PID_2676\SN1", "VID_04A9&PID_2676", DeviceKind.Printer, "Canon LBP2900", new() { @"USB\VID_04A9&PID_2676" }, new(), 28);
        var problem = E(DriverReports.ProblemAction, null, null, "Failed", null, JsonSerializer.Serialize(
            new DriverReport(d, "LamThao", null, "chưa có driver", "Cài lại driver từ kho: " + Strings.DriverInstallFailed), Json.Options));
        var install = E(DriverReports.InstallAction, "drv-1", "1", "Failed", 1, DriverReports.Detail(d, "LamThao", Strings.DriverInstallFailed));
        var row = Assert.Single(Rows(problem, install));
        Assert.Equal(("Canon LBP2900: cài lỗi (mã 28)", "Máy in, máy scan"), (row.Title, row.Category));
        Assert.DoesNotContain("LamThao", row.Detail);
        var corrupt = E(DriverReports.InstallAction, "drv-1", "1", "Failed", null, DriverReports.Detail(d, null, Strings.PackageCorrupt));
        Assert.Equal(2, Rows(problem, install, corrupt).Count);
    }

    [Theory]
    [InlineData(@"C:\Users\Nguyen Van A\AppData\x.log", @"C:\Users\<đã che>\AppData\x.log")]
    [InlineData(@"tệp '\\srv-01\chung$\a b.txt'", @"tệp '\\<đã che>\a b.txt'")]
    [InlineData("https://may-chu.noibo:8443/api/logs", "https://<đã che>/api/logs")]
    [InlineData("nối tới 10.24.1.9:8443", "nối tới <đã che>:8443")]
    [InlineData("driver 17.0.4.28, MSI 10.0.19041.1", "driver 17.0.4.28, MSI 10.0.19041.1")]
    [InlineData("máy pth-tt-01, tài khoản DungCY.", "máy <đã che>, tài khoản <đã che>.")]
    [InlineData("PTH-TT-01.phong.local", "<đã che>")]
    [InlineData("đơn vị LamThao và Công an xã; SN12345", "đơn vị <đã che> và <đã che>; <đã che>")]
    [InlineData("MAC 00-1A-2B-3C-4D-5E lúc 12:30:45", "MAC <đã che> lúc 12:30:45")]
    [InlineData("fe80::1ff:fe23:4567:890a", "<đã che>")]
    [InlineData("tới 2001:db8::1, hỏng", "tới <đã che>, hỏng")]
    [InlineData("2001:db8:0:1:2:3:4:5", "<đã che>")]
    [InlineData("Action 13:02:11: InstallFiles. [13:02:11:456]: x", "Action 13:02:11: InstallFiles. [13:02:11:456]: x")]
    [InlineData(@"HKU\S-1-5-21-1-2-3-1001\Software", @"HKU\<đã che>\Software")]
    [InlineData("a.b@phutho.vn", "<đã che>")]
    [InlineData("No such host is known. (may-chu.noibo:8443)", "No such host is known. (<đã che>:8443)")]
    [InlineData("No such host is known. (srv01:8443)", "No such host is known. (<đã che>:8443)")]
    [InlineData("MSI (s) (58:04) [13:56:26:573]: x", "MSI (s) (58:04) [13:56:26:573]: x")]
    [InlineData("gọi may-chu.noibo:8443 lỗi 1603", "gọi <đã che>:8443 lỗi 1603")]
    [InlineData("logs/0f0e-20261213-PTH-TT-01.log.enc", "logs/0f0e-20261213-<đã che>.log.enc")]
    [InlineData("LamThao_2.xlsx, SN12345_a.log", "<đã che>_2.xlsx, <đã che>_a.log")]
    [InlineData(@"mở \\?\UNC\srv01\chung\x", @"mở \\<đã che>\x")]
    [InlineData(@"\\srv\Phong Ke toan\a.txt", @"\\<đã che>\a.txt")]
    [InlineData(@"""C:\\Users\\Nguyen Van A\\x""", @"""C:\\Users\\<đã che>\\x""")]
    [InlineData("MAC 001A2B3C4D5E", "MAC <đã che>")]
    [InlineData("PIDKEY=AAAA-BBBB X=1", "PIDKEY=<đã che> X=1")]
    [InlineData("Property(S): LogonUser = Van A", "Property(S): LogonUser = <đã che>")]
    [InlineData(@"USB\VID_04A9&PID_2676\ABC123 lỗi", @"USB\VID_04A9&PID_2676\<đã che> lỗi")]
    [InlineData("{90160000-008C-0000-1000-0000000FF1CE} at Installer.App.MainWindow.Show()", "{90160000-008C-0000-1000-0000000FF1CE} at Installer.App.MainWindow.Show()")]
    public void What_names_a_machine_a_person_or_the_network_is_masked(string text, string expected)
    {
        var log = new[] { E("scan", null, null, "ok", null, null), E("install", "drv", "17.0.4.28", "ok", null, null) };
        Assert.Equal(expected, new Redact(log, Vault()).Text(text));
    }

    [Fact]
    public void The_zip_holds_exactly_the_previewed_texts()
    {
        var items = ErrorReports.Pack(Rows(E("install", "libreoffice", "25.8", "Failed", 1603, "máy PTH-TT-01") with { Excerpt = @"C:\Users\A\x Return value 3" }));
        Assert.Equal(new[] { "loi-01.txt", "loi-01-log.txt" }, items.Select(i => i.FileName));
        Assert.Contains("Windows: Windows 11 24H2 (26100)", items[0].Text);
        Assert.DoesNotContain("PTH-TT-01", items[0].Text);
        Assert.Equal(@"C:\Users\<đã che>\x Return value 3", items[1].Text);
        var path = Path.Combine(_tmp, "a.zip");
        ErrorReports.SavePack(items, path);
        using var zip = ZipFile.OpenRead(path);
        foreach (var i in items)
            using (var r = new StreamReader(zip.GetEntry(i.FileName)!.Open())) Assert.Equal(i.Text, r.ReadToEnd());
        Assert.ThrowsAny<IOException>(() => ErrorReports.SavePack(items, Path.Combine(_tmp, "không có", "a.zip")));
        Assert.Single(Directory.GetFiles(_tmp));
    }

    [Fact]
    public void Only_failures_get_the_versions_and_old_entries_still_read()
    {
        var ok = new LogEntry(Now, "u", "PC", null, "install", "a", "1", "Success", 0, null);
        Assert.Null(ErrorReports.Stamp(ok).Windows);
        Assert.StartsWith("Windows 1", ErrorReports.Stamp(ok with { Status = "Failed" }).Windows);
        var old = JsonSerializer.Deserialize<LogEntry>("{\"ts\":\"2026-12-01T00:00:00+07:00\",\"username\":\"u\",\"hostname\":\"PC\",\"action\":\"install\",\"package_id\":\"a\",\"status\":\"Failed\",\"exit_code\":5}", Json.Options)!;
        Assert.Contains("SecureInstaller: không rõ", ErrorReports.Pack(Rows(old))[0].Text);
    }

    [Fact]
    public void The_msi_excerpt_is_the_lines_before_the_first_failure()
    {
        var path = Path.Combine(_tmp, "m.log");
        File.WriteAllLines(path, Enumerable.Range(0, 500).Select(i => "dòng " + i).Append("Action ended 9:00:00: InstallServices. Return value 3.").Concat(Enumerable.Range(500, 500).Select(i => "dòng " + i)), Encoding.Unicode);
        var text = MsiLogExcerpt.Read(path)!;
        Assert.Contains("Return value 3", text);
        Assert.Contains("dòng 499", text); Assert.Contains("dòng 503", text);
        Assert.DoesNotContain("dòng 400" + Environment.NewLine, text); Assert.DoesNotContain("dòng 504", text);
        File.WriteAllText(path, new string('a', 50_000));
        Assert.InRange(MsiLogExcerpt.Read(path)!.Length, 1, MsiLogExcerpt.MaxChars);
        Assert.Null(MsiLogExcerpt.Read(Path.Combine(_tmp, "none.log")));
    }
}
