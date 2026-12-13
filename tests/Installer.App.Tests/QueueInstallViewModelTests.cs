using Installer.App.ViewModels;
using Installer.Core.Errors;
using Installer.Core.Install;
using Installer.Core.Model;

namespace Installer.App.Tests;

public class QueueInstallViewModelTests
{
    internal sealed class SyncProgress : IProgress<InstallProgress>
    {
        readonly Action<InstallProgress> _a;
        public SyncProgress(Action<InstallProgress> a) => _a = a;
        public void Report(InstallProgress v) => _a(v);
    }

    static PackageEntry Pkg(string name) =>
        new("id-" + name, name, "1.0", InstallerType.Zip, "a.zip", "", null, 60,
            new DetectRule(null, "^" + name + "$"), new(), new(), new(), "b.enc", "00", "AA==");

    static InstallOutcome Out(InstallStatus s, string msg = "m") => new(s, 0, msg);

    static QueueInstallViewModel Make(IReadOnlyList<PackageEntry> items,
        Func<PackageEntry, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>> run,
        Action? back = null, string runningText = "Đang cài") =>
        new("Cài đặt", items, run, back ?? (() => { }), a => new SyncProgress(a), runningText);

    [Fact]
    public async Task Install_selected_runs_in_order_and_reports_each_status()
    {
        var order = new List<string>();
        var a = Pkg("A"); var b = Pkg("B"); var c = Pkg("C");
        var vm = Make(new[] { a, b, c }, (p, pr, ct) =>
        {
            order.Add(p.Name);
            return Task.FromResult(p.Name switch
            {
                "A" => Out(InstallStatus.Success),
                "B" => Out(InstallStatus.RebootRequired),
                _ => Out(InstallStatus.Timeout, "Quá thời gian"),
            });
        });
        await vm.Completion;
        Assert.Equal(new[] { "A", "B", "C" }, order);
        Assert.Equal(new[] { "Thành công", "Cần khởi động lại", "Lỗi" }, vm.Items.Select(i => i.Status));
        Assert.StartsWith("Quá thời gian", vm.Items[2].Message);
        Assert.True(vm.IsDone);
        Assert.Contains(QueueInstallViewModel.RebootLine, vm.Result);
        Assert.True(vm.BackCommand.CanExecute(null));
        Assert.False(vm.CancelCommand.CanExecute(null));
    }

    [Fact]
    public async Task While_running_a_waiting_item_can_be_removed_and_more_added_at_the_end()
    {
        var gate = new TaskCompletionSource<InstallOutcome>();
        var ran = new List<string>();
        var vm = Make(new[] { Pkg("A"), Pkg("B"), Pkg("C") }, (p, pr, ct) =>
        {
            ran.Add(p.Name);
            return p.Name == "A" ? gate.Task : Task.FromResult(Out(InstallStatus.Success));
        });
        vm.PickMore = () => new[] { Pkg("D"), Pkg("C") };              // C is already waiting: not added twice
        Assert.True(vm.CanAddMore);
        Assert.Equal("Phần mềm 1/3", vm.Header);

        vm.RemoveCommand.Execute(vm.Items[0]);                          // A is running: cannot be removed
        vm.RemoveCommand.Execute(vm.Items[1]);                          // B is waiting: removed
        Assert.Equal(new[] { "A", "C" }, vm.Items.Select(i => i.Name));
        Assert.Equal("Phần mềm 1/2", vm.Header);
        Assert.Equal(new[] { 1, 2 }, vm.Items.Select(i => i.Stt));
        vm.AddMoreCommand.Execute(null);
        Assert.Equal(new[] { "A", "C", "D" }, vm.Items.Select(i => i.Name));
        Assert.Equal(("Phần mềm 1/3", "Đang cài 1/3: A 1.0"), (vm.Header, vm.MiniText));

        gate.SetResult(Out(InstallStatus.Success));
        await vm.Completion;
        Assert.Equal(new[] { "A", "C", "D" }, ran);
        Assert.Equal("Đã xong 3/3", vm.MiniText);
        Assert.False(vm.AddMoreCommand.CanExecute(null));
    }

    [Fact]
    public async Task Minimise_hands_the_queue_to_the_corner_card_and_closing_it_does_not_navigate()
    {
        var gate = new TaskCompletionSource<InstallOutcome>();
        var vm = Make(new[] { Pkg("A") }, (p, pr, ct) => gate.Task);
        var main = new MainViewModel();
        main.NavigateTo(vm);
        vm.OnMinimize = () => { main.BackgroundQueue = vm; main.NavigateTo("danh sách máy"); };
        vm.MinimizeCommand.Execute(null);
        Assert.Equal((true, (object)"danh sách máy"), (vm.IsMinimized, main.Current!));
        Assert.Equal("Đang cài đặt. Vui lòng đợi hoặc bấm Hủy trước khi thoát.", main.CloseBlockedMessage);

        main.OpenQueueCommand.Execute(null);                            // Mở lại
        Assert.Equal((false, (object)vm, (QueueInstallViewModel?)null), (vm.IsMinimized, main.Current!, main.BackgroundQueue));
        vm.MinimizeCommand.Execute(null);
        Assert.True(vm.MinimizeHintVisible);
        gate.SetResult(Out(InstallStatus.Success));
        await vm.Completion;
        Assert.False(vm.MinimizeHintVisible);
        Assert.Null(main.CloseBlockedMessage);
        main.CloseQueueCommand.Execute(null);                           // Đóng on the finished card
        Assert.Null(main.BackgroundQueue);
    }

    [Fact]
    public async Task Leaving_a_running_queue_from_the_side_panel_keeps_it_behind_the_corner_card()
    {
        var gate = new TaskCompletionSource<InstallOutcome>();
        var vm = Make(new[] { Pkg("A") }, (p, pr, ct) => gate.Task);
        vm.OnMinimize = () => { };
        var main = new MainViewModel();
        main.NavigateTo(vm);
        Assert.Equal("install", main.ActivePage);
        var other = new object();
        main.NavigateTo(other);                                         // e.g. "Danh sách máy" in the side panel
        Assert.Equal((true, (QueueInstallViewModel?)vm, other), (vm.IsMinimized, main.BackgroundQueue, main.Current!));
        gate.SetResult(Out(InstallStatus.Success));
        await vm.Completion;
    }

    [Fact]
    public async Task Header_progress_and_running_text_track_current_item()
    {
        var gate = new TaskCompletionSource<InstallOutcome>();
        var vm = Make(new[] { Pkg("A"), Pkg("B") }, (p, pr, ct) =>
        {
            if (p.Name == "A") return Task.FromResult(Out(InstallStatus.Success));
            pr.Report(new InstallProgress(40, "Đang gỡ bỏ"));
            return gate.Task;
        }, runningText: "Đang gỡ");
        Assert.Equal("Phần mềm 2/2", vm.Header);
        Assert.Equal("Thành công", vm.Items[0].Status);
        Assert.Equal("Đang gỡ", vm.Items[1].Status);
        Assert.Equal(40, vm.Percent);
        Assert.False(vm.IsIndeterminate);
        Assert.Equal("Đang gỡ bỏ", vm.Step);
        Assert.False(vm.IsDone);
        Assert.False(vm.BackCommand.CanExecute(null));
        gate.SetResult(Out(InstallStatus.Success));
        await vm.Completion;
        Assert.DoesNotContain(QueueInstallViewModel.RebootLine, vm.Result);
    }

    [Fact]
    public async Task Failed_item_does_not_stop_queue()
    {
        var ran = new List<string>();
        var vm = Make(new[] { Pkg("A"), Pkg("B"), Pkg("C") }, (p, pr, ct) =>
        {
            ran.Add(p.Name);
            if (p.Name == "A") return Task.FromResult(new InstallOutcome(InstallStatus.Failed, 1603, "Cài đặt thất bại"));
            if (p.Name == "B") throw new InvalidOperationException("boom");
            return Task.FromResult(Out(InstallStatus.Success));
        });
        await vm.Completion;
        Assert.Equal(new[] { "A", "B", "C" }, ran);
        Assert.Equal(new[] { "Lỗi", "Lỗi", "Thành công" }, vm.Items.Select(i => i.Status));
        Assert.StartsWith("Bộ cài MSI báo lỗi chung", vm.Items[0].Message);
        Assert.Equal(Installer.Core.Strings.Unexpected, vm.Items[1].Message);
    }

    [Fact]
    public async Task Cancel_marks_current_cancelled_and_rest_skipped()
    {
        var started = new TaskCompletionSource();
        var ran = new List<string>();
        var vm = Make(new[] { Pkg("A"), Pkg("B"), Pkg("C"), Pkg("D") }, async (p, pr, ct) =>
        {
            ran.Add(p.Name);
            if (p.Name == "A") return Out(InstallStatus.Success);
            started.SetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { return new InstallOutcome(InstallStatus.Failed, null, "Người dùng hủy cài đặt"); }
            return Out(InstallStatus.Success);
        });
        await started.Task;
        Assert.True(vm.CancelCommand.CanExecute(null));
        vm.CancelCommand.Execute(null);
        await vm.Completion;
        Assert.Equal(new[] { "A", "B" }, ran);
        Assert.Equal(new[] { "Thành công", "Đã hủy", "Đã bỏ qua", "Đã bỏ qua" }, vm.Items.Select(i => i.Status));
        Assert.True(vm.IsDone);
        Assert.False(vm.CancelCommand.CanExecute(null));
    }

    [Fact]
    public async Task Cancel_via_thrown_exception_also_marks_cancelled()
    {
        var started = new TaskCompletionSource();
        var vm = Make(new[] { Pkg("A"), Pkg("B") }, async (p, pr, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return Out(InstallStatus.Success);
        });
        await started.Task;
        vm.CancelCommand.Execute(null);
        await vm.Completion;
        Assert.Equal(new[] { "Đã hủy", "Đã bỏ qua" }, vm.Items.Select(i => i.Status));
    }

    [Fact]
    public async Task Cancel_shows_dang_huy_immediately()
    {
        var gate = new TaskCompletionSource<InstallOutcome>();
        IProgress<InstallProgress>? progress = null;
        var vm = Make(new[] { Pkg("A"), Pkg("B") }, (p, pr, ct) => { progress = pr; return gate.Task; });
        vm.CancelCommand.Execute(null);
        Assert.Equal("Đang hủy…", vm.Step);
        progress!.Report(new InstallProgress(50, "Đang chép tệp")); // late progress must not hide the feedback
        Assert.Equal("Đang hủy…", vm.Step);
        gate.SetResult(Out(InstallStatus.Failed, ErrorText.Cancelled));
        await vm.Completion;
        Assert.Equal(new[] { "Đã hủy", "Đã bỏ qua" }, vm.Items.Select(i => i.Status));
        Assert.False(vm.CancelCommand.CanExecute(null));
        vm.CancelCommand.Execute(null); // after the run (token source disposed) this must be a no-op
    }

    [Fact]
    public async Task Cancellation_not_from_user_is_an_error()
    {
        var ran = new List<string>();
        var vm = Make(new[] { Pkg("A"), Pkg("B") }, (p, pr, ct) =>
        {
            ran.Add(p.Name);
            if (p.Name == "A") throw new TaskCanceledException("timeout");
            return Task.FromResult(Out(InstallStatus.Success));
        });
        await vm.Completion;
        Assert.Equal(new[] { "A", "B" }, ran);
        Assert.Equal(new[] { "Lỗi", "Thành công" }, vm.Items.Select(i => i.Status));
        Assert.Equal("Đã hết thời gian chờ", vm.Items[0].Message);
        Assert.Equal("Hoàn tất", vm.Step);
    }

    [Fact]
    public async Task Empty_queue_is_done_immediately()
    {
        var vm = Make(Array.Empty<PackageEntry>(), (p, pr, ct) => Task.FromResult(Out(InstallStatus.Success)));
        await vm.Completion;
        Assert.True(vm.IsDone);
        Assert.Empty(vm.Items);
        Assert.True(vm.BackCommand.CanExecute(null));
    }

    [Fact]
    public void Waiting_items_and_indeterminate_initially()
    {
        var gate = new TaskCompletionSource<InstallOutcome>();
        var vm = Make(new[] { Pkg("A"), Pkg("B") }, (p, pr, ct) => gate.Task);
        Assert.True(vm.IsIndeterminate);
        Assert.Equal("Phần mềm 1/2", vm.Header);
        Assert.Equal(new[] { "Đang cài", "Đang chờ" }, vm.Items.Select(i => i.Status));
        gate.SetResult(Out(InstallStatus.Success));
    }

    [Fact]
    public async Task Back_invokes_callback_after_done()
    {
        var backs = 0;
        var vm = Make(new[] { Pkg("A") }, (p, pr, ct) => Task.FromResult(Out(InstallStatus.Success)), () => backs++);
        await vm.Completion;
        vm.BackCommand.Execute(null);
        Assert.Equal(1, backs);
    }

    [Fact]
    public async Task A_failed_item_on_screen_shows_how_to_fix_it_and_the_queue_waits_for_the_box()
    {
        var gate = new TaskCompletionSource<InstallOutcome>();
        var ran = new List<string>();
        var vm = Make(new[] { Pkg("A"), Pkg("B"), Pkg("C") }, (p, pr, ct) =>
        {
            ran.Add(p.Name);
            return p.Name == "A" ? gate.Task : Task.FromResult(Out(p.Name == "B" ? InstallStatus.Failed : InstallStatus.Success, "Lỗi cài đặt (mã 5)"));
        });
        var events = new List<string>();
        vm.ShowDialog = d =>
        {
            var h = Assert.IsType<FixHelpViewModel>(d);
            events.Add($"help {h.Title} | {h.Remaining} | ran {ran.Count}");
            return true;
        };
        gate.SetResult(Out(InstallStatus.Success));
        await vm.Completion;

        Assert.Equal(new[] { "help Cài B 1.0 không thành công | Còn 1 phần mềm trong hàng đợi — đóng hộp này để cài tiếp. | ran 2" }, events);
        Assert.Equal(new[] { "A", "B", "C" }, ran);
        Assert.Equal("✕ Lỗi", vm.Items[1].PillText);
        Assert.Equal("Thành công", vm.Items[0].PillText);
        Assert.True(vm.Items[1].HasHelp);
        Assert.False(vm.Items[0].HasHelp);

        // "Xem cách khắc phục" opens it again, without a queue line
        events.Clear();
        vm.ShowHelpCommand.Execute(vm.Items[1]);
        Assert.Equal(new[] { "help Cài B 1.0 không thành công |  | ran 3" }, events);
    }

    [Fact]
    public async Task A_failed_item_while_minimised_shows_the_box_on_the_current_screen_and_the_queue_waits_for_it()
    {
        var gate = new TaskCompletionSource<InstallOutcome>();
        var ran = new List<string>();
        var vm = Make(new[] { Pkg("A"), Pkg("B"), Pkg("C") }, (p, pr, ct) =>
        {
            ran.Add(p.Name);
            return p.Name == "A" ? gate.Task : Task.FromResult(Out(p.Name == "B" ? InstallStatus.Failed : InstallStatus.Success, "Lỗi cài đặt (mã 5)"));
        });
        var events = new List<string>();
        vm.ShowDialog = d => { events.Add($"{((FixHelpViewModel)d).Remaining} | ran {ran.Count} | min {vm.IsMinimized}"); return true; };
        vm.OnMinimize = () => { };
        vm.MinimizeCommand.Execute(null);
        gate.SetResult(Out(InstallStatus.Success));
        await vm.Completion;

        // C starts only after the box closed, and the queue stayed minimised (the user's screen was not switched)
        Assert.Equal(new[] { "Còn 1 phần mềm trong hàng đợi — đóng hộp này để cài tiếp. | ran 2 | min True" }, events);
        Assert.Equal(new[] { "A", "B", "C" }, ran);
        Assert.True(vm.IsMinimized);
    }

    [Fact]
    public async Task Cancelled_items_and_reboots_show_no_help()
    {
        var shown = 0;
        var gate = new TaskCompletionSource<InstallOutcome>();
        var vm = Make(new[] { Pkg("A"), Pkg("B") }, (p, pr, ct) => p.Name == "A" ? gate.Task : Task.FromResult(Out(InstallStatus.RebootRequired)));
        vm.ShowDialog = _ => { shown++; return true; };
        gate.SetResult(new InstallOutcome(InstallStatus.Failed, null, ErrorText.Cancelled));
        await vm.Completion;
        Assert.Equal(0, shown);
    }

    [Fact]
    public async Task Queue_step_shows_cho_mang_while_waiting()
    {
        var gate = new TaskCompletionSource<InstallOutcome>();
        IProgress<InstallProgress>? progress = null;
        var vm = Make(new[] { Pkg("A") }, (p, pr, ct) => { progress = pr; return gate.Task; });
        progress!.Report(new InstallProgress(10, "Đang giải mã"));
        Assert.Equal("Đang giải mã", vm.Step);

        vm.SetWaiting(true);
        Assert.Equal("Chờ mạng…", vm.Step);
        progress.Report(new InstallProgress(20, "Đang giải mã 2"));   // a step reported meanwhile does not hide the wait...
        Assert.Equal("Chờ mạng…", vm.Step);
        vm.SetWaiting(false);
        Assert.Equal("Đang giải mã 2", vm.Step);                      // ...and is what comes back

        vm.SetWaiting(true);
        gate.SetResult(Out(InstallStatus.Success));
        await vm.Completion;
        vm.SetWaiting(false);
        Assert.Equal("Hoàn tất", vm.Step);
    }
}
