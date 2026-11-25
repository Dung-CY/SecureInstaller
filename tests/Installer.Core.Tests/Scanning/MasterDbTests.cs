using System.Security.Cryptography;
using Installer.Core.Crypto;
using Installer.Core.Scanning;
using Installer.Core.Vault;

namespace Installer.Core.Tests.Scanning;

public class MasterDbTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "SI_masterdb_" + Guid.NewGuid().ToString("N"), "Dự án 1");
    readonly byte[] _vk = RandomNumberGenerator.GetBytes(32);
    readonly (byte[] Priv, byte[] Pub) _keys = CatalogSigner.NewKeyPair();
    public MasterDbTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_dir)!, true); } catch { } }

    MasterDb Admin => new(_dir, _vk, _keys.Pub, _keys.Priv);
    MasterDb User => new(_dir, _vk, _keys.Pub, null);
    static readonly SystemMachine Kt = new("KeToan", "PTH-KT-01", "ADF4122 | FC-9D-05-25-A9-CB | DISK1", "Dell");
    static readonly SystemMachine Vt = new("VanThu", null, "| 50-EB-71-22-0C-9A |");

    [Fact]
    public void Admin_saves_every_account_reads_and_the_file_is_not_plain_text()
    {
        Assert.Empty(User.Read());                                       // nothing yet
        Admin.Save(new[] { Kt, Vt });
        Assert.Equal(new[] { Kt, Vt }, User.Read());
        var raw = File.ReadAllBytes(Path.Combine(_dir, MasterDb.FileName));
        Assert.DoesNotContain("ADF4122", System.Text.Encoding.UTF8.GetString(raw));
        Assert.Throws<NotAdminException>(() => User.Save(new[] { Kt }));   // no signing key, no write
    }

    [Fact]
    public void A_file_changed_outside_the_program_is_refused_and_the_backup_restores()
    {
        Admin.Save(new[] { Kt });
        Admin.Save(new[] { Kt, Vt });                                    // the first version becomes the backup
        var enc = Path.Combine(_dir, MasterDb.FileName);
        var b = File.ReadAllBytes(enc); b[^1] ^= 1; File.WriteAllBytes(enc, b);

        Assert.Throws<MasterTamperedException>(() => User.Read());
        var info = User.BackupInfo();
        Assert.Equal(1, info!.Value.Count);
        Assert.Throws<NotAdminException>(() => User.RestoreBackup());
        Admin.RestoreBackup();
        Assert.Equal(new[] { Kt }, User.Read());
    }

    [Fact]
    public void A_file_from_another_vault_is_refused()
    {
        Admin.Save(new[] { Kt });
        var other = CatalogSigner.NewKeyPair();
        Assert.Throws<MasterTamperedException>(() => new MasterDb(_dir, _vk, other.PublicSpki, null).Read());
    }

    [Fact]
    public void The_old_csv_moves_in_once_and_is_renamed()
    {
        var csv = Path.Combine(Path.GetDirectoryName(_dir)!, MasterStore.FileName);
        MasterStore.SaveMaster(csv, new[] { Kt, Vt });
        Assert.False(User.MigrateFromCsv(csv));                          // only an admin can sign it
        Assert.True(Admin.MigrateFromCsv(csv));
        Assert.Equal(new[] { Kt, Vt }, User.Read());
        Assert.False(File.Exists(csv));
        Assert.True(File.Exists(csv + ".da-chuyen"));
        Assert.False(Admin.MigrateFromCsv(csv));                         // done once
    }
}
