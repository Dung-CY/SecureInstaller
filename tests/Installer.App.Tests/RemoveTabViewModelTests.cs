using Installer.App.ViewModels;
using Installer.Core.Install;
using Installer.Core.Licensing;
using Installer.Core.Model;
using Installer.Core.Scanning;
using Installer.Core.Versioning;

namespace Installer.App.Tests;

public class RemoveTabViewModelTests
{
    static LicenseInfo Lic() => new("Windows", "Pro", LicenseChannel.Retail, true, null, null, LicenseVerdict.Genuine, new());

    static ScanReport Report() => new(DateTimeOffset.Now,
        new HardwareInfo("PC1", "Dell", "Opti", "SN1", new(), new(), new(), new()),
        new NetworkHistory(new(), true), Lic(), Lic(), new KeywordScanResult(new(), false, false));

    static PackageEntry Pkg(string name, string ver) =>
        new("id-" + name + ver, name, ver, InstallerType.Exe, "a.exe", "", null, 60,
            new DetectRule(null, "^" + name), new(), new(), new(), "b.enc", "00", "AA==");

    static readonly InstalledApp Zip = new("7-Zip 26.06 (x64 edition)", "26.06", "7-Zip", true, false,
        Publisher: "Igor Pavlov", SizeKb: 6 * 1024, InstallDate: new DateOnly(2026, 12, 16));
    static readonly InstalledApp Go = new("Gõ tiếng Việt", "1.0", "GoTV", true, false, Publisher: "Nhóm ABC");
    static readonly InstalledApp Idm = new("Internet Download Manager", "6.42.3", "Internet Download Manager", false, false, Publisher: "Tonec Inc.");
    static readonly InstalledApp Rar = new("WinRAR 7.01 (64-bit)", "7.01.0", "WinRAR archiver", true, false,
        Publisher: "win.rar GmbH", SizeKb: 8 * 1024, InstallDate: new DateOnly(2026, 12, 2));

    static InstallOutcome Ok => new(InstallStatus.Success, 0, "ok");

    sealed class H
    {
        public List<object> Nav = new();
        public List<object> Dialogs = new();
        public Func<object, bool> Dialog = _ => true;
        public int ListCalls;
        public List<(string Pkg, int Matches)> Uninstalls = new();
        public List<string> Removes = new();
        public PackageListViewModel Vm = null!;
        public PackageEntry Seven = Pkg("7-Zip", "26.06");

        public static H Create() => Create(null, null, null);

        /// <summary>Another vault and PC: the packages, what each one finds, and the programs of the PC.</summary>
        public static H Create(List<PackageEntry>? pkgs, Func<PackageEntry, IReadOnlyList<InstalledApp>>? find, List<InstalledApp>? apps,
            List<Installer.Core.Drivers.DriverInfo>? drivers = null, bool admin = false, Func<PackageEntry, IReadOnlyList<InstalledApp>, bool>? canUninstall = null)
        {
            var h = new H();
            h.Vm = new PackageListViewModel(Catalog.Empty() with { Packages = pkgs ?? new() { h.Seven }, Drivers = drivers }, Report(),
                find ?? (p => p.Name == "7-Zip" ? new List<InstalledApp> { Zip } : new List<InstalledApp>()),
                (_, _, _) => Task.FromResult(Ok), (_, _, _) => Task.FromResult(""), _ => true, _ => { }, h.Nav.Add,
                (p, m, pr, ct) => { h.Uninstalls.Add((p.Name, m.Count)); return Task.FromResult(Ok); },
                () => { h.ListCalls++; return apps ?? new List<InstalledApp> { Zip, Go, Idm, Rar }; },
                (a, pr, ct) => { h.Removes.Add(a.DisplayName); return Task.FromResult(Ok); }, openAdmin: admin ? () => { } : null)
            { ShowDialog = d => { h.Dialogs.Add(d); return h.Dialog(d); }, CanUninstall = canUninstall };
            h.Vm.CreateQueueVm = (t, items, run, back, running) =>
                new QueueInstallViewModel(t, items, run, back, a => new QueueInstallViewModelTests.SyncProgress(a), running);
            return h;
        }

        public RemoveTabViewModel Open() { Vm.ShowRemoveTabCommand.Execute(null); return Vm.RemoveTab!; }
    }

    static RemoveRow Row(RemoveTabViewModel t, InstalledApp a) => t.Rows.Single(r => r.App == a);

    [Fact]
    public void SubLine_is_publisher_and_description_without_version()
    {
        var h = H.Create();
        var t = h.Open();
        Assert.Equal("Igor Pavlov", Row(t, Zip).SubLine);
        var described = h.Seven with { Description = "Nén tệp" };
        Assert.Equal("Igor Pavlov · Nén tệp", new RemoveRow(Zip, described, new List<InstalledApp>(), t).SubLine);
        Assert.Equal("Nén tệp", new RemoveRow(Zip with { Publisher = null }, described, new List<InstalledApp>(), t).SubLine);
    }

    [Fact]
    public void Remove_tab_lists_programs_with_vault_tag()
    {
        var h = H.Create();
        var t = h.Open();
        Assert.Equal(ListTab.Remove, h.Vm.Tab);
        Assert.False(h.Vm.ShowBundles);
        Assert.Equal("Phần mềm · 4 trên máy", t.NameHeader);
        Assert.Equal(new[] { 1, 2, 3, 4 }, t.VisibleRows.Select(r => r.Stt));
        var zip = Row(t, Zip);
        Assert.True(zip.IsInVault);
        Assert.Same(h.Seven, zip.Package);
        Assert.Equal(("Igor Pavlov", "26.06", "6 MB", "16/12/2026"), (zip.Publisher, zip.Version, zip.SizeText, zip.DateText));
        Assert.False(Row(t, Rar).IsInVault);
        Assert.Equal(("", ""), (Row(t, Idm).SizeText, Row(t, Idm).DateText));
    }

    [Theory]
    [InlineData("winrar", "WinRAR 7.01 (64-bit)")]
    [InlineData("igor", "7-Zip 26.06 (x64 edition)")]
    [InlineData("Go tieng", "Gõ tiếng Việt")]
    public void Search_filters_by_name_or_publisher_ignoring_marks(string q, string name)
    {
        var t = H.Create().Open();
        t.SearchText = q;
        Assert.Equal(name, Assert.Single(t.VisibleRows).Name);
        Assert.Equal(1, t.VisibleRows[0].Stt);
    }

    [Fact]
    public void Batch_label_counts_ticks()
    {
        var t = H.Create().Open();
        Assert.Equal("Gỡ phần mềm đã chọn", t.BatchLabel);
        Assert.False(t.RemoveSelectedCommand.CanExecute(null));
        Row(t, Rar).IsSelected = true;
        Row(t, Idm).IsSelected = true;
        Assert.Equal("Gỡ 2 phần mềm đã chọn", t.BatchLabel);
        Assert.Equal("Đã chọn: Internet Download Manager, WinRAR 7.01 (64-bit)", t.SelectedSummary);
        Assert.True(t.RemoveSelectedCommand.CanExecute(null));
        t.ClearSelectionCommand.Execute(null);
        Assert.Equal(0, t.SelectedCount);
        t.AllSelected = true;
        Assert.Equal(4, t.SelectedCount);
    }

    [Fact]
    public void Confirm_lists_names_and_versions()
    {
        var h = H.Create();
        h.Dialog = _ => false;
        var t = h.Open();
        Row(t, Rar).IsSelected = true;
        Row(t, Idm).IsSelected = true;
        t.RemoveSelectedCommand.Execute(null);
        var d = Assert.IsType<ConfirmRemoveViewModel>(Assert.Single(h.Dialogs));
        Assert.Equal(("Gỡ 2 phần mềm khỏi máy?", "Gỡ 2 phần mềm"), (d.Title, d.ConfirmText));
        Assert.Equal(new[] { ("Internet Download Manager", "6.42.3"), ("WinRAR 7.01 (64-bit)", "7.01.0") }, d.Rows.Select(r => (r.Name, r.Version)));

        Row(t, Rar).RemoveCommand.Execute(null);
        var one = Assert.IsType<ConfirmRemoveViewModel>(h.Dialogs[1]);
        Assert.Equal(("Gỡ WinRAR 7.01 (64-bit) khỏi máy?", "Gỡ"), (one.Title, one.ConfirmText));
    }

    [Fact]
    public async Task Vault_row_without_a_route_of_its_own_and_other_programs_go_to_bcu_on_the_ticked_row()
    {
        var h = H.Create();
        var t = h.Open();
        Row(t, Zip).IsSelected = true;
        Row(t, Rar).IsSelected = true;
        t.RemoveSelectedCommand.Execute(null);
        var q = Assert.IsType<QueueInstallViewModel>(Assert.Single(h.Nav));
        await q.Completion;
        Assert.Equal((PackageListViewModel.UninstallQueueTitle, true), (q.Title, q.IsUninstall));
        Assert.Equal(QueueInstallViewModel.UninstallRunningText, q.RunningText);
        Assert.Equal(new[] { "7-Zip 26.06 (x64 edition)", "WinRAR 7.01 (64-bit)" }, q.Items.Select(i => i.Name));
        Assert.Equal("khac:64|WinRAR archiver", q.Items[1].Package.Id);
        Assert.Empty(h.Uninstalls);
        Assert.Equal(new[] { "7-Zip 26.06 (x64 edition)", "WinRAR 7.01 (64-bit)" }, h.Removes);
        Assert.False(t.RemoveSelectedCommand.CanExecute(null));   // locked while the queue is open
    }

    static PackageEntry Kind(string name, string ver, InstallerType type, string? uninstallScript = null, UninstallSpec? spec = null) =>
        Pkg(name, ver) with { InstallerType = type, UninstallScript = uninstallScript, Uninstall = spec, TargetDir = type == InstallerType.Zip ? @"C:\Tools\" + name : null };

    static async Task<QueueInstallViewModel> RemoveTicked(H h, params InstalledApp[] ticked)
    {
        var t = h.Open();
        foreach (var a in ticked) Row(t, a).IsSelected = true;
        t.RemoveSelectedCommand.Execute(null);
        var q = Assert.IsType<QueueInstallViewModel>(Assert.Single(h.Nav));
        await q.Completion;
        return q;
    }

    [Fact]
    public async Task Zip_package_known_only_by_its_marker_is_listed_and_removed_its_own_way()
    {
        var uni = Kind("UniKey", "4.6", InstallerType.Zip);
        var marker = new InstalledApp("UniKey", "4.6", "marker:" + uni.Id, true, false, IsMarker: true);
        var h = H.Create(new() { uni }, p => p == uni ? new List<InstalledApp> { marker } : new List<InstalledApp>(), new() { Zip, Rar });
        var t = h.Open();
        Assert.Equal(new[] { "7-Zip 26.06 (x64 edition)", "UniKey", "WinRAR 7.01 (64-bit)" }, t.Rows.Select(r => r.Name));
        var row = Row(t, marker);
        Assert.Same(uni, row.Package);
        Assert.Equal("4.6", row.Version);
        await RemoveTicked(h, marker);
        Assert.Equal(new[] { ("UniKey", 1) }, h.Uninstalls);
        Assert.Empty(h.Removes);
    }

    [Fact]
    public async Task Packages_with_a_route_of_their_own_use_it()
    {
        var a = new InstalledApp("Kas A", "1", "KA", true, false);
        var b = new InstalledApp("Kas B", "1", "KB", true, false);
        var withScript = Kind("Kas A", "1", InstallerType.Script, uninstallScript: "un.ps1");
        var withSpec = Kind("Kas B", "1", InstallerType.Exe, spec: new UninstallSpec("command", @"C:\x.exe"));
        var h = H.Create(new() { withScript, withSpec }, p => p == withScript ? new List<InstalledApp> { a } : new List<InstalledApp> { b }, new() { a, b });
        await RemoveTicked(h, a, b);
        Assert.Equal(new[] { ("Kas A", 1), ("Kas B", 1) }, h.Uninstalls);
        Assert.Empty(h.Removes);
    }

    [Fact]
    public async Task Script_package_without_uninstall_script_removes_the_ticked_row_through_bcu()
    {
        var kes = new InstalledApp("Kaspersky Endpoint Security", "12.1", "{KES}", true, false);
        var pkg = Kind("Kaspersky Endpoint Security", "12.1", InstallerType.Script);
        var h = H.Create(new() { pkg }, _ => new List<InstalledApp> { kes }, new() { kes });
        Assert.True(h.Open().Rows.Single().IsInVault);
        await RemoveTicked(h, kes);
        Assert.Empty(h.Uninstalls);
        Assert.Equal(new[] { "Kaspersky Endpoint Security" }, h.Removes);
    }

    [Fact]
    public async Task Side_by_side_versions_remove_exactly_the_ticked_one()
    {
        var pn2 = new InstalledApp("PN 2", "2.0", "PN2", true, false);
        var pn3 = new InstalledApp("PN 3", "3.0", "PN3", true, false);
        var pkg = Kind("PN", "3.0", InstallerType.Exe);
        var h = H.Create(new() { pkg }, _ => new List<InstalledApp> { pn2, pn3 }, new() { pn2, pn3 });
        await RemoveTicked(h, pn2);
        Assert.Empty(h.Uninstalls);
        Assert.Equal(new[] { "PN 2" }, h.Removes);
    }

    [Fact]
    public async Task X64_and_x86_rows_of_one_package_are_two_items_both_removed()
    {
        var x64 = new InstalledApp("Java 8", "8.4", "{J}", true, false);
        var x86 = new InstalledApp("Java 8", "8.4", "{J}", false, false);
        var pkg = Kind("Java", "8.4", InstallerType.Exe);
        var h = H.Create(new() { pkg }, _ => new List<InstalledApp> { x64, x86 }, new() { x64, x86 });
        var q = await RemoveTicked(h, x64, x86);
        Assert.Equal(new[] { "khac:64|{J}", "khac:32|{J}" }, q.Items.Select(i => i.Package.Id));
        Assert.Equal(2, h.Removes.Count);
    }

    [Theory]
    [InlineData(true, "Không đọc được danh sách phần mềm trên máy.")]
    [InlineData(false, "Máy chưa có phần mềm nào để gỡ.")]
    public void Empty_list_says_why(bool failed, string text)
    {
        var t = new RemoveTabViewModel(new List<InstalledApp>(), _ => (null, new List<InstalledApp>()), _ => { }, () => false, failed);
        Assert.Equal(text, t.EmptyText);
        Assert.Equal("Không có phần mềm nào khớp tìm kiếm.", H.Create().Open().EmptyText);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Only_the_admin_sees_vault_rows_alone(bool admin)
    {
        var t = H.Create(null, null, null, admin: admin).Open();
        Assert.Equal(admin ? new[] { "7-Zip 26.06 (x64 edition)" } : new[] { "7-Zip 26.06 (x64 edition)", "Gõ tiếng Việt", "Internet Download Manager", "WinRAR 7.01 (64-bit)" },
            t.Rows.Select(r => r.Name));
    }

    [Fact]
    public void A_vault_row_without_any_uninstall_route_cannot_be_removed()
    {
        var pkg = Kind("KES", "12.1", InstallerType.Script);
        var marker = new InstalledApp("KES", "12.1", "marker:" + pkg.Id, true, false, IsMarker: true);
        var h = H.Create(new() { pkg }, _ => new List<InstalledApp> { marker }, new() { Rar }, canUninstall: (_, _) => false);
        var t = h.Open();
        var row = Row(t, marker);
        Assert.True(row.NoRoute);
        Assert.False(row.RemoveCommand.CanExecute(null));
        Assert.Equal(Installer.Core.Strings.NoUninstall, row.NoRouteText);
        Assert.False(Row(t, Rar).NoRoute);
        Assert.True(Row(t, Rar).RemoveCommand.CanExecute(null));
    }

    [Fact]
    public void Driver_packages_are_not_looked_up()
    {
        var drv = Kind("drv", "1", InstallerType.Zip) with { Id = "drv-0123456789ab", Hidden = true };
        var looked = new List<string>();
        var info = new Installer.Core.Drivers.DriverInfo(drv.Id, "HP", "Printer", null, null, new(), new(), "00", "MS");
        var h = H.Create(new() { drv }, p => { looked.Add(p.Id); return new List<InstalledApp>(); }, new() { Rar }, new() { info });
        looked.Clear();
        h.Open();
        Assert.Empty(looked);
    }

    [Fact]
    public void Cancelled_confirm_starts_nothing()
    {
        var h = H.Create();
        h.Dialog = _ => false;
        var t = h.Open();
        Row(t, Rar).RemoveCommand.Execute(null);
        Assert.Single(h.Dialogs);
        Assert.Empty(h.Nav);
        Assert.Empty(h.Removes);
        Assert.False(h.Vm.IsInstalling);
    }

    [Fact]
    public async Task Remove_tab_rebuilt_after_queue()
    {
        var h = H.Create();
        var t = h.Open();
        h.Vm.ShowAllTabCommand.Execute(null);
        h.Vm.ShowRemoveTabCommand.Execute(null);
        Assert.Equal(1, h.ListCalls);   // built on first open only
        Row(t, Rar).RemoveCommand.Execute(null);
        var q = (QueueInstallViewModel)h.Nav[0];
        await q.Completion;
        q.BackCommand.Execute(null);
        Assert.Equal(2, h.ListCalls);
        Assert.NotSame(t, h.Vm.RemoveTab);
        Assert.True(h.Vm.RemoveTab!.RemoveSelectedCommand.CanExecute(null) == false);
    }

    [Fact]
    public void All_tab_installed_row_has_no_uninstall()
    {
        var h = H.Create();
        var row = Assert.Single(h.Vm.Rows);   // 7-Zip 26.06 is on the machine
        Assert.False(row.NeedsInstall);
        Assert.True(row.ActionDash);
        Assert.Null(typeof(PackageRowViewModel).GetProperty("UninstallCommand"));
    }
}
