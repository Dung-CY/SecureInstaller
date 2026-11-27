using Installer.App.ViewModels;

namespace Installer.App.Tests;

public class SessionSetupViewModelTests
{
    readonly List<string> _renamed = new();
    SessionInfo? _done;

    SessionSetupViewModel Make(bool domain = false, string? pending = null, string? lastUnit = null, Action<string>? rename = null) =>
        new("DESKTOP-ABC", pending, domain, lastUnit, rename ?? _renamed.Add, s => _done = s);

    [Fact]
    public void A_new_name_already_in_the_master_is_warned_not_refused()
    {
        var taken = new Installer.Core.Scanning.SystemMachine("KeToan", "PTH-KT-01", "S1 | |", "Dell OptiPlex");
        var vm = new SessionSetupViewModel("DESKTOP-ABC", null, false, "KeToan", _renamed.Add, s => _done = s,
            nameTakenBy: n => n == "PTH-KT-01" ? new[] { taken } : Array.Empty<Installer.Core.Scanning.SystemMachine>());
        vm.WantRename = true;
        vm.NewName = "pth-kt-02";
        Assert.Null(vm.NameClash);
        vm.NewName = "pth-kt-01";
        Assert.Equal("⚠ Tên PTH-KT-01 đã có trong Dữ liệu tổng (KeToan · Dell OptiPlex). Đặt trùng tên sẽ khó phân biệt máy và có thể xung đột trong mạng LAN.", vm.NameClash);
        vm.ContinueCommand.Execute(null);                               // a warning only: the rename still goes ahead
        Assert.Equal(new[] { "PTH-KT-01" }, _renamed);
    }

    [Fact]
    public void Unit_is_required_and_normalized()
    {
        var vm = Make();
        vm.ContinueCommand.Execute(null);
        Assert.Equal("Nhập tên đơn vị", vm.Error);
        Assert.Null(_done);

        vm.Unit = "lâm thao";
        Assert.Equal("Sẽ lưu là: LamThao", vm.UnitPreview);
        vm.ContinueCommand.Execute(null);
        Assert.Equal(new SessionInfo("LamThao", null), _done);
        Assert.Empty(_renamed);
    }

    [Fact]
    public void Rename_is_upper_cased_validated_and_applied()
    {
        var vm = Make(lastUnit: "HoaBinh");
        vm.WantRename = true;
        vm.NewName = "pth_01";
        vm.ContinueCommand.Execute(null);
        Assert.NotNull(vm.Error);
        Assert.Empty(_renamed);

        vm.NewName = "pth-lamthao-qlvbdh01";
        Assert.True(vm.NameTooLong);
        Assert.Equal("20/15 ký tự", vm.NameLengthText);
        vm.ContinueCommand.Execute(null);   // too long for NetBIOS is a warning, not an error
        Assert.Equal(new[] { "PTH-LAMTHAO-QLVBDH01" }, _renamed);
        Assert.Equal(new SessionInfo("HoaBinh", "PTH-LAMTHAO-QLVBDH01"), _done);
    }

    [Fact]
    public void Rename_failure_stays_on_the_screen()
    {
        var vm = Make(lastUnit: "HoaBinh", rename: _ => throw new UnauthorizedAccessException());
        vm.WantRename = true;
        vm.NewName = "PTH-01";
        vm.ContinueCommand.Execute(null);
        Assert.StartsWith("Không đổi được tên máy", vm.Error);
        Assert.Null(_done);
    }

    [Fact]
    public void Domain_joined_machine_cannot_rename()
    {
        var vm = Make(domain: true, pending: "OLD-PENDING", lastUnit: "HoaBinh");
        Assert.False(vm.CanRename);
        vm.WantRename = true;
        vm.NewName = "PTH-01";
        vm.ContinueCommand.Execute(null);
        Assert.Empty(_renamed);
        Assert.Equal(new SessionInfo("HoaBinh", "OLD-PENDING"), _done);
    }

    [Fact]
    public void No_bitlocker_notice_when_the_feature_is_off()
    {
        var vm = new SessionSetupViewModel("PC", null, false, null, _ => { }, _ => { });
        Assert.Null(vm.BitLockerNotice);
    }

    [Fact]
    public void Bitlocker_notice_lists_turned_off_and_already_off_drives()
    {
        var r = new Installer.Core.Platform.BitLockerResult(true, new[] { "C:", "D:" }, new[] { "E:" });
        var vm = new SessionSetupViewModel("PC", null, false, null, _ => { }, _ => { }, () => r);
        Assert.Equal("BitLocker: đang tắt ổ C:, D: (đang giải mã); ổ E: đã tắt sẵn.", vm.BitLockerNotice);
    }

    [Fact]
    public void Bitlocker_notice_says_unsupported_on_home()
    {
        var vm = new SessionSetupViewModel("PC", null, false, null, _ => { }, _ => { },
            () => new Installer.Core.Platform.BitLockerResult(false, System.Array.Empty<string>(), System.Array.Empty<string>()));
        Assert.Equal("BitLocker: bản Windows này không hỗ trợ quản lý BitLocker.", vm.BitLockerNotice);
    }

    [Theory]
    [InlineData(true, false, false, "IPv6: đã tắt sẵn.")]
    [InlineData(false, true, false, "IPv6: đã tắt (cần khởi động lại máy để có hiệu lực).")]
    [InlineData(false, false, false, "IPv6: không tắt được.")]
    [InlineData(false, true, true, "IPv6: đã tắt và đã bỏ tích IPv6 trên card mạng vật lý (cần khởi động lại máy để có hiệu lực).")]
    [InlineData(true, false, true, "IPv6: đã tắt sẵn và đã bỏ tích IPv6 trên card mạng vật lý.")]
    public void Ipv6_notice(bool already, bool disabled, bool unchecked_, string expected)
    {
        var vm = new SessionSetupViewModel("PC", null, false, null, _ => { }, _ => { }, null,
            () => new Installer.Core.Platform.Ipv6Result(already, disabled, unchecked_));
        Assert.Equal(expected, vm.Ipv6Notice);
    }

    [Fact]
    public void Unit_in_the_official_list_snaps_to_its_spelling_and_an_unknown_one_blocks_a_normal_user()
    {
        var vm = new SessionSetupViewModel("PC", null, false, null, _ => { }, s => _done = s, units: new[] { "KeToan", "LamThao", "VanThu" });
        vm.Unit = "ketoan";
        Assert.Equal("Sẽ lưu là: KeToan  ✓ có trong danh sách đơn vị", vm.UnitPreview);
        Assert.Null(vm.UnitWarning);

        vm.Unit = "Lam Thau";
        Assert.StartsWith("⚠ “LamThau” chưa có trong danh sách đơn vị", vm.UnitWarning);
        Assert.Equal(new[] { "LamThao" }, vm.UnitSuggestions);
        vm.PickUnitCommand.Execute("LamThao");
        Assert.Null(vm.UnitWarning);

        vm.Unit = "PhongMoi";                    // not in the list: a normal user cannot go on
        vm.ContinueCommand.Execute(null);
        Assert.Equal("Đơn vị “PhongMoi” không có trong danh sách đơn vị. Liên hệ quản trị.", vm.Error);
        Assert.Null(_done);
        vm.Unit = "vanthu";
        vm.ContinueCommand.Execute(null);
        Assert.Equal(new SessionInfo("VanThu", null), _done);
    }

    [Fact]
    public void Admin_may_continue_with_a_unit_outside_the_list()
    {
        var vm = new SessionSetupViewModel("PC", null, false, null, _ => { }, s => _done = s, units: new[] { "KeToan" }, isAdmin: true);
        vm.Unit = "PhongMoi";
        Assert.StartsWith("⚠ “PhongMoi” chưa có trong danh sách đơn vị. Bạn là quản trị", vm.UnitWarning);
        vm.ContinueCommand.Execute(null);
        Assert.Equal(new SessionInfo("PhongMoi", null), _done);
    }

    [Fact]
    public void Without_a_unit_list_there_is_no_warning()
    {
        var vm = Make();
        vm.Unit = "BatKy";
        Assert.Null(vm.UnitWarning);
        Assert.Equal("Sẽ lưu là: BatKy", vm.UnitPreview);
    }
}
