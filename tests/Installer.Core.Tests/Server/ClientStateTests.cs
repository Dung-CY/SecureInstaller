using Installer.Core.Crypto;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Core.Vault;

namespace Installer.Core.Tests.Server;

public class ClientStateTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "SI_state_" + Guid.NewGuid().ToString("N"), "Dự án 1");
    readonly (byte[] Priv, byte[] Pub) _key = CatalogSigner.NewKeyPair();
    readonly List<Exception> _log = new();

    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_dir)!, true); } catch { } }

    ClientState Load(byte[]? pub = null) => ClientState.Load(pub ?? _key.Pub, _dir);
    string StateFile => Path.Combine(_dir, ClientState.FileName);

    static CatalogView View(int version, byte[] priv)
    {
        var (json, sig) = CatalogHeader.Sign(CatalogHeader.Build(Catalog.Empty() with { Version = version }, Guid.NewGuid()), priv);
        return new CatalogView(json, sig, new());
    }

    static LogUpload Log(string id) => new(id, new LogEntry(DateTimeOffset.UnixEpoch, "nv1", "PC1", null, "scan", null, null, "ok", null, null));
    static string Ids(ClientState s) => string.Join(",", s.UnsentLogs.Select(l => l.Id));

    [Fact]
    public void Older_catalog_than_seen_is_refused_as_tampered()
    {
        Assert.Equal(5, Load().OpenCatalog(View(5, _key.Priv)).Version);
        Assert.Equal(5, Load().OpenCatalog(View(5, _key.Priv)).Version);      // equal is fine
        var ex = Assert.Throws<VaultTamperedException>(() => Load().OpenCatalog(View(4, _key.Priv)));
        Assert.Equal(string.Format(Strings.CatalogRolledBack, 4, 5), ex.Message);
        Assert.Equal(ex.Message, Installer.Core.Errors.ErrorText.ForUser(ex));   // a restored backup does not read like an attack
        Assert.Equal(7, Load().OpenCatalog(View(7, _key.Priv)).Version);
        Assert.Throws<VaultTamperedException>(() => Load().OpenCatalog(View(6, _key.Priv)));
        Assert.Equal(7, Load().CatalogVersion);
    }

    [Fact]
    public void A_catalog_that_does_not_verify_never_raises_the_floor()
    {
        Load().OpenCatalog(View(5, _key.Priv));
        Assert.Equal(Strings.VaultTampered, Assert.Throws<VaultTamperedException>(() => Load().OpenCatalog(View(900, CatalogSigner.NewKeyPair().PrivatePkcs8))).Message);
        Assert.Equal(5, Load().CatalogVersion);
    }

    [Fact]
    public void A_state_in_a_folder_that_is_not_trusted_is_not_read()
    {
        var planted = Load(); planted.CatalogVersion = int.MaxValue; planted.UnsentLogs.Add(Log("forged")); planted.Save();
        string? asked = null;
        var s = ClientState.Load(_key.Pub, _dir, p => { asked = p; return false; });
        Assert.Equal((0, 0), (s.CatalogVersion, s.UnsentLogs.Count));
        Assert.Equal(_dir, asked);
        Assert.Equal(5, s.OpenCatalog(View(5, _key.Priv)).Version);
        Assert.Equal(int.MaxValue, ClientState.Load(_key.Pub, _dir, _ => true).CatalogVersion);   // the same file, in a trusted folder
    }

    [Fact]
    public void Logs_in_memory_survive_a_state_file_that_vanished()
    {
        var s = Load(); s.UnsentLogs.Add(Log("a")); s.Save();
        File.Delete(StateFile);
        s.UnsentLogs.Add(Log("b"));
        Assert.True(s.Save());
        Assert.Equal("a,b", Ids(Load()));
    }

    [Fact]
    public void Damaged_state_file_starts_empty()
    {
        Assert.Equal(0, Load().CatalogVersion);                                // no file, no folder
        Assert.False(Directory.Exists(_dir));
        var s = Load(); s.CatalogVersion = 5; s.AppVersion = "3.3.0"; Assert.True(s.Save(_log.Add));

        File.WriteAllText(StateFile, "hỏng");
        s = Load();
        Assert.Equal((0, 0, null, 0), (s.CatalogVersion, s.ConfigVersion, s.AppVersion, s.UnsentLogs.Count));
        s.CatalogVersion = 2;                                                  // the next values become the floor
        Assert.True(s.Save(_log.Add));
        Assert.Equal(2, Load().CatalogVersion);
        Assert.Empty(_log);
    }

    [Fact]
    public void Another_signing_key_starts_from_empty_floors_and_never_gets_the_other_servers_logs()
    {
        var s = Load(); s.CatalogVersion = 9; s.ConfigVersion = 4; s.AppVersion = "3.5.0"; s.UnsentLogs.Add(Log("a")); s.Save();

        var other = CatalogSigner.NewKeyPair().PublicSpki;
        var o = Load(other);
        Assert.Equal((0, 0, null, 0), (o.CatalogVersion, o.ConfigVersion, o.AppVersion, o.UnsentLogs.Count));
        o.CatalogVersion = 1; o.Save();

        Assert.Equal(1, Load(other).CatalogVersion);
        Assert.Equal((9, 4, "3.5.0", "a"), (Load().CatalogVersion, Load().ConfigVersion, Load().AppVersion, Ids(Load())));
    }

    [Fact]
    public void A_save_never_lowers_a_floor()
    {
        var old = Load();
        var s = Load(); s.CatalogVersion = 9; s.ConfigVersion = 4; s.AppVersion = "3.10.0"; s.Save();
        old.CatalogVersion = 8; old.ConfigVersion = 5; old.AppVersion = "3.9.0";   // 10 > 9, not text order
        old.Save();
        Assert.Equal((9, 5, "3.10.0"), (old.CatalogVersion, old.ConfigVersion, old.AppVersion));
        var now = Load();
        Assert.Equal((9, 5, "3.10.0"), (now.CatalogVersion, now.ConfigVersion, now.AppVersion));
    }

    [Fact]
    public void Saves_merge_unsent_logs_and_do_not_bring_sent_ones_back()
    {
        var s = Load(); s.UnsentLogs.Add(Log("a")); s.UnsentLogs.Add(Log("b")); s.Save();
        var one = Load(); var two = Load();
        one.UnsentLogs.RemoveAll(l => l.Id == "a"); one.UnsentLogs.Add(Log("c")); one.Save();
        two.UnsentLogs.Add(Log("d")); two.Save();
        Assert.Equal("b,c,d", Ids(two));
        Assert.Equal("b,c,d", Ids(Load()));
        two.UnsentLogs.Clear(); two.Save();
        Assert.Equal("", Ids(Load()));
    }

    [Fact]
    public async Task Savers_at_the_same_time_keep_every_floor()
    {
        Load().Save();
        await Task.WhenAll(Enumerable.Range(1, 20).Select(i => Task.Run(() =>
        {
            var s = Load();
            if (i % 2 == 0) s.CatalogVersion = i; else s.ConfigVersion = i;
            s.UnsentLogs.Add(Log("l" + i));
            Assert.True(s.Save());
        })));
        Assert.Equal((20, 19, 20), (Load().CatalogVersion, Load().ConfigVersion, Load().UnsentLogs.Count));
        Assert.Empty(Directory.GetFiles(_dir, "*.new"));
    }

    [Fact]
    public void A_failed_save_is_logged_and_the_catalog_still_opens()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dir)!);
        File.WriteAllText(_dir, "a file where the folder should be");
        Assert.Equal(5, Load().OpenCatalog(View(5, _key.Priv), _log.Add).Version);
        Assert.Single(_log);
    }

    [Fact]
    public void A_state_file_that_is_only_locked_is_not_overwritten()
    {
        var s = Load(); s.CatalogVersion = 9; s.Save();
        using (new FileStream(StateFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var t = Load();
            t.CatalogVersion = 2;
            Assert.False(t.Save(_log.Add));
        }
        Assert.Single(_log);
        Assert.Equal(9, Load().CatalogVersion);
    }
}
