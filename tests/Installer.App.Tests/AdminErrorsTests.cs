using System.IO;
using System.IO.Compression;
using Installer.App.ViewModels;
using Installer.Core.Errors;
using Installer.Core.Logging;
using Installer.Core.Server;
using Xunit;

namespace Installer.App.Tests;

public class AdminErrorsTests : IDisposable
{
    readonly string _tmp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "SI_loi_" + Guid.NewGuid().ToString("N"), "Dự án 1")).FullName;
    readonly FakeServerAdmin _b = new();

    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_tmp)!, true); } catch { } }

    void App(string type, string host, string version = "3.3.0", int hoursAgo = 2) => _b.Logs.Add(
        ErrorReports.ToLog(new("app", "màn hình Danh sách máy", type, $"System.{type}: hỏng\n   at Installer.App.X.{type}Run()"), DateTimeOffset.Now.AddHours(-hoursAgo), "lamthao", host)
            with { AppVersion = version, Windows = "Windows 11 24H2 (26100)" });

    async Task<AdminViewModel> Open(Func<object, bool>? dialog = null)
    {
        var vm = new AdminViewModel(_b, () => null, () => null, _ => true, () => { }, pickSaveAs: n => Path.Combine(_tmp, n)) { ShowDialog = dialog };
        await vm.InitialLoad;
        await vm.ErrorsLoad;
        return vm;
    }

    [Fact]
    public async Task Same_fault_of_two_PCs_is_one_row_without_the_PCs()
    {
        App("NullReferenceException", "PC-KT-01"); App("NullReferenceException", "PC-KT-02", "3.3.1", 1); App("IOException", "PC-KT-02", hoursAgo: 5);
        var vm = await Open();

        Assert.Equal("Lỗi (2)", vm.ErrorsTitle);
        Assert.Equal(new[] { 1, 2 }, vm.ErrorTicks.Rows.Select(r => r.Stt));
        var row = vm.ErrorTicks.Rows[0];
        Assert.Equal((2, "3.3.0, 3.3.1", "Win 11", "danger"), (row.Row.Count, row.VersionsText, row.WindowsText, row.Tone));
        Assert.DoesNotContain(vm.ErrorTicks.Rows, r => (r.Row.Title + r.Row.Sub + r.Row.Detail).Contains("PC-KT"));
    }

    [Fact]
    public async Task Filters_and_empty_text()
    {
        var vm = await Open();
        Assert.Equal("Không có lỗi nào trong 90 ngày gần nhất.", vm.ErrorsEmptyText);
        App("IOException", "pc1");
        vm = await Open();
        vm.ErrorCategoryFilter = ErrorReports.DeviceCategory;
        Assert.Equal("Không có lỗi nào khớp bộ lọc.", vm.ErrorsEmptyText);
        Assert.Equal("Lỗi (1)", vm.ErrorsTitle);
        vm.ErrorCategoryFilter = AdminViewModel.AllCategories;
        vm.ErrorSearch = "danh sach may";
        Assert.Single(vm.ErrorTicks.Rows);
    }

    [Fact]
    public async Task Marking_writes_one_entry_and_the_row_turns_fixed()
    {
        App("IOException", "pc1"); App("NullReferenceException", "pc1");
        MarkFixedViewModel? shown = null;
        var vm = await Open(d => { shown = (MarkFixedViewModel)d; shown.Choice = shown.Choices[^1]; return true; });
        Assert.False(vm.MarkErrorsFixedCommand.CanExecute(null));
        vm.ErrorTicks.Rows.Single(r => r.Row.Sub.Contains("IOException")).IsChecked = true;
        await vm.MarkErrorsFixedCommand.ExecuteAsync(null);

        Assert.Equal("1 lỗi đã chọn", shown!.CountText);
        Assert.Single(_b.Logs, l => l.Action == ErrorReports.FixedAction);
        Assert.Equal("Lỗi (1)", vm.ErrorsTitle);
        Assert.Equal(("Đã sửa gói", "ok", false), (vm.ErrorTicks.Rows[^1].Row.StateText, vm.ErrorTicks.Rows[^1].Tone, vm.ErrorTicks.Rows[^1].IsChecked));
    }

    [Fact]
    public async Task Zip_holds_only_what_is_ticked_and_the_note()
    {
        App("IOException", "PC-KT-01"); App("NullReferenceException", "PC-KT-01");
        var vm = await Open(d =>
        {
            var p = (SupportPackViewModel)d;
            Assert.Equal(p.Items[0].Item.Text, p.PreviewText);
            p.AllChecked = false;
            Assert.False(p.SaveCommand.CanExecute(null));
            p.Items[1].IsChecked = true;
            p.Note = "bấm nút là lỗi";
            var ok = false;
            p.Close = r => ok = r;
            p.SaveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            return ok;
        });
        vm.ErrorTicks.AllChecked = true;
        Assert.Equal("Đóng gói gửi hỗ trợ… (2)", vm.PackErrorsLabel);
        await Task.Run(() => vm.PackErrorsCommand.Execute(null));

        var file = Assert.Single(Directory.GetFiles(_tmp));
        Assert.Equal($"Đã lưu {file}", vm.Status);
        using var zip = ZipFile.OpenRead(file);
        Assert.Equal(new[] { "loi-02.txt", "mo-ta.txt" }, zip.Entries.Select(e => e.Name).Order());
        Assert.All(zip.Entries, e => Assert.DoesNotContain("PC-KT-01", new StreamReader(e.Open()).ReadToEnd()));
    }

    [Fact]
    public void Choices_name_the_server_release_first()
    {
        var row = new ErrorRow("k", "t", "s", ErrorReports.ProgramCategory, 1, new[] { "3.3.0" }, new[] { "Windows 11" }, default, default, ErrorRow.New, ErrorRow.New, "", null);
        var vm = new MarkFixedViewModel(new[] { row }, "3.3.1", "3.3.0");
        Assert.Equal(new[] { "3.3.1", "3.3.0", null }, vm.Choices.Select(c => c.Version));
        Assert.Equal("3.3.1", vm.Version);
        Assert.Null(new MarkFixedViewModel(new[] { row with { Category = ErrorReports.InstallCategory } }, "3.3.1", "3.3.1").Version);
    }

    static Exception Thrown(Exception e) { try { throw e; } catch (Exception x) { return x; } }

    [Fact]
    public async Task Queue_keeps_errors_until_a_session_and_sends_them_once()
    {
        var path = Path.Combine(_tmp, "cho", "loi.jsonl");
        var q = new ErrorQueue(path) { Screen = () => "màn hình Đăng nhập" };
        var ex = Thrown(new InvalidOperationException("x"));
        q.Add(ex); q.Add(ex);   // logged and shown: one error
        q.Add(Thrown(new OperationCanceledException()));
        Assert.Single(File.ReadAllLines(path));

        var sent = new List<AppError>();
        q = new ErrorQueue(path);   // the next start
        q.Attach(w => { lock (sent) sent.Add(w.Error); });
        await q.Last;
        Assert.Equal("màn hình Đăng nhập", Assert.Single(sent).Screen);
        Assert.False(File.Exists(path));

        for (var i = 0; i < 10; i++) { q.Add(Thrown(new InvalidOperationException("x"))); await q.Last; }
        Assert.Equal(4, sent.Count);   // three per fault and run
        q.Attach(null); await q.Last;
        q.Add(Thrown(new IOException("y"))); await q.Last;
        Assert.Single(File.ReadAllLines(path));
        q.Attach(w => { lock (sent) sent.Add(w.Error); }); await q.Last;
        q.Add(Thrown(new FormatException("z")), dying: true); await q.Last;   // only written: the next start sends it
        Assert.Equal(5, sent.Count);
        Assert.Single(File.ReadAllLines(path));
    }

    [Fact]
    public void Queue_survives_a_broken_file_and_a_path_it_cannot_write()
    {
        var path = Path.Combine(_tmp, "loi.jsonl");
        File.WriteAllText(path, "{hỏng\nnull\n{}\n");
        var q = new ErrorQueue(path);
        q.Add(Thrown(new IOException("y")));
        Assert.Equal(4, File.ReadAllLines(path).Length);
        new ErrorQueue(_tmp).Add(Thrown(new IOException("z")));
    }

    [Fact]
    public void Log_shows_both_actions_in_words()
    {
        var e = ErrorReports.ToLog(new("app", null, "IOException", "System.IO.IOException: hỏng"), DateTimeOffset.Now, "u", "pc");
        Assert.Equal(("Chương trình báo lỗi", "System.IO.IOException: hỏng"), (new LogRow(e).ActionText, new LogRow(e).DetailTip));
    }
}
