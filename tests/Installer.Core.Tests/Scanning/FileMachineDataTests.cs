using Installer.Core.Model;
using Installer.Core.Scanning;
using Installer.Core.Vault;

namespace Installer.Core.Tests.Scanning;

public class FileMachineDataTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_fmd_" + Guid.NewGuid().ToString("N"));
    readonly string _root;
    static readonly DateTimeOffset T0 = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);
    static readonly SystemMachine A = new("KeToan", "PC-1", "ADF4122 | FC-9D-05-25-A9-CB | DISK1", "Dell");
    static readonly SystemMachine B = new("VanThu", null, "| 50-EB-71-22-0C-9A |");

    public FileMachineDataTests() { _root = Path.Combine(_tmp, "Dự án 1"); VaultStore.Create(_root, "admin", "pw-1234"); }
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    FileMachineData Data(VaultSession s) => new(s, _root, Path.Combine(_root, "logs"), Path.Combine(_tmp, "fallback"));
    VaultSession Admin => VaultStore.Open(_root).Unlock("admin", "pw-1234", T0);

    [Fact]
    public void Pending_add_replaces_a_compatible_entry_and_remove_drops_compatible_ones()
    {
        var d = Data(Admin);
        d.AddPending(new[] { new PendingEntry(T0, "Nhập file", A, true), new PendingEntry(T0, "Nhập file", B) });
        d.AddPending(new[] { new PendingEntry(T0, "Quét", A with { Hostname = "PC-2" }) });
        var all = d.ReadPending();
        Assert.Equal(2, all.Count);
        Assert.Equal("PC-2", all.Single(x => x.Source == "Quét").Machine.Hostname);
        d.RemovePending(new[] { "ADF4122 | | " });
        Assert.Equal(new[] { B }, d.ReadPending().Select(x => x.Machine));
    }

    [Fact]
    public void Edited_flag_round_trips()
    {
        var d = Data(Admin);
        d.AddPending(new[] { new PendingEntry(T0, "Nhập file", A, true) });
        Assert.True(d.ReadPending().Single().Edited);
    }

    [Fact]
    public void Repairs_upsert_by_id_and_delete()
    {
        var d = Data(Admin);
        var r = new RepairRecord("r1", "KeToan", "PC-1", A.Ids, new DateTime(2026, 11, 1), "admin", "Hỏng", null, null, null, null);
        d.UpsertRepair(r);
        d.UpsertRepair(r with { Reason = "Đã sửa lý do" });
        Assert.Equal("Đã sửa lý do", d.ReadRepairs().Single().Reason);
        d.DeleteRepair("r1");
        Assert.Empty(d.ReadRepairs());
    }

    [Fact]
    public void Scan_book_append_then_read_returns_the_entry()
    {
        var d = Data(Admin);
        var e = new ScanBookEntry(T0, "admin", "KeToan", "PC-1", "Dell", "X1", "ADF4122", new() { "FC-9D-05-25-A9-CB" }, new() { "DISK1" });
        d.AppendScanBook(e);
        var got = d.ReadScanBook().Single();
        Assert.Equal("PC-1", got.Host);
        Assert.Equal("ADF4122", got.Serial);
    }

    [Fact]
    public void Scan_book_is_filled_once_from_the_scans_of_the_old_full_logs()
    {
        var s = Admin;
        var hw = new HardwareInfo("PC-OLD", "Dell", null, "OLDSER", new() { new DiskInfo("SSD", "OLDDISK", "SCSI") },
            new() { new NicInfo("E", "FC:9D:05:25:A9:CB", @"PCI\1") }, new(), new());
        var lic = new Installer.Core.Licensing.LicenseInfo("Windows", "Pro", Installer.Core.Licensing.LicenseChannel.Retail, true, null, null,
            Installer.Core.Licensing.LicenseVerdict.Genuine, new());
        var report = new ScanReport(T0, hw, new(new(), true), lic, lic, new(new(), false, false), Unit: "KeToan");
        new Installer.Core.Logging.EncryptedLog(_root, s.Store.Meta.VaultId, s.VaultKey, false, Path.Combine(_tmp, "fallback"))
            .Append(new Installer.Core.Logging.LogEntry(T0, "admin", "PC-OLD", "OLDSER", "scan", null, null, "ok", null, null,
                System.Text.Json.JsonSerializer.Serialize(report, Json.Options)));
        var d = Data(s);

        Assert.Equal("PC-OLD", Assert.Single(d.ReadScanBook()).Host);
        Assert.True(ScanBook.IsBuilt(Path.Combine(_root, "logs"), s.Store.Meta.VaultId));
        Assert.Equal(("PC-OLD", "KeToan"), Assert.Single(d.ReadScanBook()) is var e ? (e.Host, e.Unit) : default);   // copied once, not again
    }

    [Fact]
    public void Scan_book_goes_to_the_fallback_folder_when_the_logs_folder_cannot_be_written()
    {
        var s = Admin;
        var blocked = Path.Combine(_tmp, "logs-is-a-file");
        File.WriteAllText(blocked, "");                                  // a file where the logs folder should be
        var fallback = Path.Combine(_tmp, "fallback");
        var d = new FileMachineData(s, _root, blocked, fallback);
        d.AppendScanBook(new ScanBookEntry(T0, "admin", "KeToan", "PC-1", "Dell", "X1", "ADF4122", new(), new()));

        Assert.NotEmpty(ScanBook.ReadAll(fallback, s.Store.Meta.VaultId, s.VaultKey));
        Assert.Equal("PC-1", Assert.Single(d.ReadScanBook()).Host);
    }

    [Fact]
    public void Master_save_needs_the_admin_key_and_keeps_a_backup()
    {
        var admin = Data(Admin);
        Assert.True(admin.CanWriteMaster);
        admin.SaveMaster(new[] { A });
        admin.SaveMaster(new[] { A, B });
        Assert.Equal(1, admin.MasterBackupInfo()!.Value.Count);

        new VaultAdmin(Admin).AddUser("an", "pw-an-1", UserRole.User);
        var user = Data(VaultStore.Open(_root).Unlock("an", "pw-an-1", T0));
        Assert.False(user.CanWriteMaster);
        Assert.Equal(2, user.ReadMaster().Count);
        Assert.Throws<NotAdminException>(() => user.SaveMaster(new[] { A }));
    }

    [Fact]
    public void MergePending_and_RemoveCompatible_match_the_path_functions()
    {
        var path = Path.Combine(_tmp, "p.csv");
        var seed = new[] { new PendingEntry(T0, "Nhập file", A), new PendingEntry(T0, "Nhập file", B) };
        var add = new[] { new PendingEntry(T0, "Quét", A with { Hostname = "PC-2" }) };
        MasterStore.AddPending(path, seed); MasterStore.AddPending(path, add);
        Assert.Equal(MasterStore.ReadPending(path), MasterStore.MergePending(MasterStore.MergePending(new(), seed), add));

        MasterStore.RemovePending(path, new[] { B.Ids });
        var list = MasterStore.MergePending(MasterStore.MergePending(new(), seed), add);
        Assert.Equal(1, MasterStore.RemoveCompatible(list, new[] { B.Ids }));
        Assert.Equal(MasterStore.ReadPending(path), list);
    }
}
