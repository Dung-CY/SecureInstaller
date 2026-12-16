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

        public static H Create()
        {
            var h = new H();
            h.Vm = new PackageListViewModel(Catalog.Empty() with { Packages = new() { h.Seven } }, Report(),
                p => p.Name == "7-Zip" ? new List<InstalledApp> { Zip } : new List<InstalledApp>(),
                (_, _, _) => Task.FromResult(Ok), (_, _, _) => Task.FromResult(""), _ => true, _ => { }, h.Nav.Add,
                (p, m, pr, ct) => { h.Uninstalls.Add((p.Name, m.Count)); return Task.FromResult(Ok); },
                () => { h.ListCalls++; return new List<InstalledApp> { Zip, Go, Idm, Rar }; },
                (a, pr, ct) => { h.Removes.Add(a.DisplayName); return Task.FromResult(Ok); })
            { ShowDialog = d => { h.Dialogs.Add(d); return h.Dialog(d); } };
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
        h.Seven = h.Seven with { Description = "Nén tệp" };
        h.Vm.ShowRemoveTabCommand.Execute(null);
        Assert.Equal("Nhóm ABC", Row(t, Go).SubLine);
        Assert.Equal("Igor Pavlov · Nén tệp", new RemoveRow(Zip, h.Seven, new List<InstalledApp>(), t).SubLine);
        Assert.Equal("Nén tệp", new RemoveRow(Zip with { Publisher = null }, h.Seven, new List<InstalledApp>(), t).SubLine);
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
    public async Task Vault_row_uses_package_route_other_uses_bcu()
    {
        var h = H.Create();
        var t = h.Open();
        Row(t, Zip).IsSelected = true;
        Row(t, Rar).IsSelected = true;
        t.RemoveSelectedCommand.Execute(null);
        var q = Assert.IsType<QueueInstallViewModel>(Assert.Single(h.Nav));
        await q.Completion;
        Assert.Equal((PackageListViewModel.UninstallQueueTitle, true), (q.Title, q.IsUninstall));
        Assert.Equal(new[] { "7-Zip", "WinRAR 7.01 (64-bit)" }, q.Items.Select(i => i.Name));
        Assert.Equal("khac:64|WinRAR archiver", q.Items[1].Package.Id);
        Assert.Equal(new[] { ("7-Zip", 1) }, h.Uninstalls);
        Assert.Equal(new[] { "WinRAR 7.01 (64-bit)" }, h.Removes);
        Assert.False(t.RemoveSelectedCommand.CanExecute(null));   // locked while the queue is open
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
