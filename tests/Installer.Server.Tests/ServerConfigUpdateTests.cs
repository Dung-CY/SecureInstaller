using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Installer.Core.Crypto;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Server.Auth;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public class ServerConfigUpdateTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
    readonly (byte[] Priv, byte[] Pub) _key = CatalogSigner.NewKeyPair();
    readonly Guid _vault = Guid.NewGuid();
    readonly List<Exception> _log = new();
    readonly string _lock = @"Local\SI_test_" + Guid.NewGuid().ToString("N");

    public ServerConfigUpdateTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(ConfigFile, JsonSerializer.Serialize(Config("10.0.0.1"), Json.Options));   // a v1 file
    }

    public void Dispose() { try { File.SetAttributes(ConfigFile, FileAttributes.Normal); Directory.Delete(_dir, true); } catch { } }

    string ConfigFile => Path.Combine(_dir, ServerConfig.FileName);
    string StateDir => Path.Combine(_dir, "state");
    ClientState State(byte[]? pub = null) => ClientState.Load(pub ?? _key.Pub, StateDir);
    string Address => ServerConfig.TryLoad(_dir)!.Addresses.Single();

    ServerConfig Config(string address, Guid? vault = null, byte[]? pub = null) =>
        new([address], 8443, Convert.ToBase64String(new byte[32]), vault ?? _vault, Convert.ToBase64String(pub ?? _key.Pub));

    bool Offer(int version, string address, byte[]? priv = null, Guid? vault = null, byte[]? pub = null)
    {
        var (json, sig) = ServerList.Sign(new(Config(address, vault, pub), version), priv ?? _key.Priv);
        return ServerConfig.TryReplace(_dir, json, sig, _key.Pub, State(), _log.Add, _lock);
    }

    [Fact]
    public void Newer_signed_server_config_replaces_the_file_and_older_is_ignored()
    {
        Assert.True(Offer(1, "10.0.0.2"));                 // a v1 file counts as version 0
        Assert.True(ServerConfig.TryLoad(_dir)!.IsUsable);
        Assert.Equal("10.0.0.2", Address);
        Assert.True(Offer(3, "10.0.0.4"));
        Assert.Equal(3, State().ConfigVersion);
        Assert.Empty(_log);

        Assert.False(Offer(3, "10.0.0.5"));                // the same version is the everyday case: not even a log line
        Assert.Empty(_log);
        Assert.False(Offer(2, "10.0.0.3"));
        Assert.Single(_log);
        Assert.Equal("10.0.0.4", Address);
        Assert.Empty(Directory.GetFiles(_dir, "*.new"));
    }

    [Fact]
    public void The_installed_version_raises_a_floor_that_was_not_saved()
    {
        Offer(3, "10.0.0.4");
        Directory.Delete(StateDir, true);                  // the save after the replacement failed
        Assert.False(Offer(3, "10.0.0.4"));
        Assert.Equal(3, State().ConfigVersion);
        Assert.Empty(_log);
    }

    [Fact]
    public void A_copy_with_an_old_file_still_takes_the_version_already_seen_but_nothing_older()
    {
        var s = State(); s.ConfigVersion = 3; s.Save();    // another folder on this machine already has version 3
        Assert.False(Offer(2, "10.0.0.3"));
        Assert.Equal("10.0.0.1", Address);
        Assert.True(Offer(3, "10.0.0.4"));
        Assert.Equal("10.0.0.4", Address);
    }

    [Fact]
    public void A_list_with_another_certificate_pin_is_ignored_and_leaves_the_floor()
    {
        // after a certificate change the hand-copied file has the new pin; the list stored before still has the old one
        var s = State(); s.ConfigVersion = 3; s.Save();
        var (json, sig) = ServerList.Sign(new(Config("10.0.0.9") with { PinSha256B64 = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray()) }, 3), _key.Priv);
        Assert.False(ServerConfig.TryReplace(_dir, json, sig, _key.Pub, State(), _log.Add, _lock));
        Assert.Single(_log);
        Assert.Equal("10.0.0.1", Address);
        Assert.Equal(3, State().ConfigVersion);
        Assert.True(Offer(4, "10.0.0.4"));                 // the admin saves the list again with the new pin
        Assert.Equal("10.0.0.4", Address);
    }

    [Fact]
    public void Server_config_signed_by_another_key_is_ignored()
    {
        var other = CatalogSigner.NewKeyPair();
        Assert.False(Offer(5, "6.6.6.6", priv: other.PrivatePkcs8));
        Assert.False(Offer(5, "6.6.6.6", priv: other.PrivatePkcs8, pub: other.PublicSpki));
        Assert.False(Offer(5, "6.6.6.6", pub: other.PublicSpki));          // signed by the pinned key but moving the pin to another key
        Assert.False(Offer(5, "6.6.6.6", vault: Guid.NewGuid()));
        Assert.False(Offer(5, "http://x"));                                // fails Problem()
        Assert.False(ServerConfig.TryReplace(_dir, null!, null!, _key.Pub, State(), null, _lock));
        Assert.Equal("10.0.0.1", Address);
        Assert.Equal(0, State().ConfigVersion);
    }

    [Fact]
    public void A_v2_file_whose_signature_does_not_verify_is_unusable()
    {
        Offer(2, "10.0.0.2");
        var good = File.ReadAllText(ConfigFile);
        void Broken(Action<JsonNode> edit)
        {
            var n = JsonNode.Parse(good)!;
            edit(n);
            File.WriteAllText(ConfigFile, n.ToJsonString());
            Assert.Null(ServerConfig.TryLoad(_dir));
        }
        Broken(n => n["json"] = ((string)n["json"]!).Replace("10.0.0.2", "10.0.0.9"));
        Broken(n => n["sig_b64"] = Convert.ToBase64String(new byte[64]));
        Broken(n => n["sig_b64"] = "!!");
        Broken(n => n["sig_b64"] = null);
        Broken(n => n["json"] = null);
        Broken(n => n["json"] = "{}");
        Broken(n => ((JsonObject)n).Remove("sig_b64"));
        foreach (var text in new[] { "", "null", "[]", "5", "{ hỏng" })
        {
            File.WriteAllText(ConfigFile, text);
            Assert.Null(ServerConfig.TryLoad(_dir));
            Assert.False(Offer(9, "10.0.0.3"));                            // no valid pinned file to replace
        }
        File.WriteAllText(ConfigFile, good);
        Assert.Equal("10.0.0.2", Address);
    }

    [Fact]
    public void A_write_failure_is_logged_and_leaves_the_file_and_the_floor()
    {
        using (new FileStream(ConfigFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.False(Offer(2, "10.0.0.2"));
        Assert.Single(_log);
        Assert.Equal("10.0.0.1", Address);
        Assert.Equal(0, State().ConfigVersion);
        Assert.Empty(Directory.GetFiles(_dir, "*.new"));
    }

    [Fact]
    public async Task Client_reads_the_list_from_the_server_and_client_config_keeps_a_v2_file()
    {
        var srv = Path.Combine(_dir, "srv");
        using var f = TestServer.Create(srv);
        f.Services.GetRequiredService<Accounts>().Create("admin", AccountRole.Admin, null, "adm", false);
        using var c = new ServerClient(f.CreateDefaultClient());
        Assert.Null(await c.GetServerListAsync());                          // none published yet
        await c.LoginAsync("admin", "adm", "PC", "M");
        var full = Catalog.Empty() with { Version = 1 };
        var (hj, hs) = CatalogHeader.Sign(CatalogHeader.Build(full, _vault), _key.Priv);
        await c.PushCatalogAsync(new CatalogPush(hj, hs, Convert.ToBase64String(_key.Pub), full));
        var (json, sig) = ServerList.Sign(new(Config("10.0.0.7"), 4), _key.Priv);
        Assert.Equal(HttpStatusCode.NoContent, (await c.Http.PutAsJsonAsync("/api/admin/server-config", new SignedJson(json, sig))).StatusCode);

        var got = await c.GetServerListAsync();
        Assert.True(ServerConfig.TryReplace(_dir, got!.Json, got.SigB64, _key.Pub, State(), _log.Add, _lock));
        Assert.Equal("10.0.0.7", Address);

        var before = File.ReadAllText(ConfigFile);
        Assert.Equal(0, ClientConfigCommand.Run(["client-config", "--out", ConfigFile, "--data", srv]));
        Assert.Equal(before, File.ReadAllText(ConfigFile));                 // already this vault's signed list
    }

    [Fact]
    public void Client_config_turns_another_vaults_v2_file_into_a_v1_file_of_this_vault()
    {
        var srv = Path.Combine(_dir, "srv");
        var mine = CatalogSigner.NewKeyPair();
        var id = Guid.NewGuid();
        var full = Catalog.Empty() with { Version = 1 };
        var (hj, hs) = CatalogHeader.Sign(CatalogHeader.Build(full, id), mine.PrivatePkcs8);
        Directory.CreateDirectory(srv);
        new Installer.Server.Vault.ServerVault(srv).Push(new CatalogPush(hj, hs, Convert.ToBase64String(mine.PublicSpki), full));
        Offer(2, "10.0.0.2");
        Assert.Equal(0, ClientConfigCommand.Run(["client-config", "--out", ConfigFile, "--data", srv]));
        var cfg = ServerConfig.TryLoad(_dir)!;
        Assert.True(cfg.IsUsable);
        Assert.Equal(("10.0.0.2", id, Convert.ToBase64String(mine.PublicSpki)), (cfg.Addresses.Single(), cfg.VaultId, cfg.SigningPublicKeyB64));
    }
}
