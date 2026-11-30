using Installer.App.ViewModels;

namespace Installer.App.Tests;

public class ChangePasswordViewModelTests
{
    [Fact]
    public async Task Checks_the_fields_then_reports_the_store_result()
    {
        (string, string)? called = null;
        string? answer = "Mật khẩu hiện tại không đúng";
        var vm = new ChangePasswordViewModel("nv01", (c, n) => { called = (c, n); return answer; }, () => { });
        Assert.Equal("Đổi mật khẩu — nv01", vm.Title);

        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Nhập mật khẩu hiện tại", vm.Error);
        vm.Current = "cu"; vm.Next = "moi"; vm.Confirm = "khac";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Mật khẩu nhập lại không khớp", vm.Error);
        Assert.Null(called);

        vm.Confirm = "moi";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Mật khẩu hiện tại không đúng", vm.Error);
        answer = null;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal((("cu", "moi"), true), (called!.Value, vm.Done));
    }
}
