using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Core.Vault;
using Installer.Server.Auth;
using Installer.Server.Vault;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Installer.Server.Tests;

public class ClientConfigTests : IDisposable
{
    readonly string _base = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_base, true); } catch { } }

    [Fact]
    public async Task Client_config_carries_the_vault_identity_after_a_push()
    {
        var old = Path.Combine(_base, "old"); var srv = Path.Combine(_base, "srv");
        VaultStore.Create(old, "boss", "pw-boss");
        var session = VaultStore.Open(old).Unlock("boss", "pw-boss", DateTimeOffset.UtcNow);
        using var f = TestServer.Create(srv);
        f.Services.GetRequiredService<Accounts>().Create("sadmin", AccountRole.Admin, null, "sad", false);
        using var admin = new ServerClient(f.CreateDefaultClient());
        await admin.LoginAsync("sadmin", "sad", "PC", "M-a");
        await VaultPush.RunAsync(session, admin, null, default, null, "sad");

        var path = Path.Combine(_base, "out", "server.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(new ServerConfig(["srv.local"], 8443, "PIN", Guid.Empty, ""), Json.Options));

        Assert.Equal(0, ClientConfigCommand.Run(["client-config", "--data", srv, "--out", path]));
        var cfg = ServerConfig.TryLoad(Path.GetDirectoryName(path)!)!;
        Assert.Equal(session.Store.Meta.VaultId, cfg.VaultId);
        Assert.Equal(session.Store.Meta.SigningPublicKeyB64, cfg.SigningPublicKeyB64);
        Assert.Equal(["srv.local"], cfg.Addresses);
        Assert.Equal(8443, cfg.Port);
        Assert.Equal("PIN", cfg.PinSha256B64);
    }

    [Fact]
    public void Client_config_refuses_when_nothing_was_pushed()
    {
        var path = Path.Combine(_base, "server.json");
        Directory.CreateDirectory(_base);
        Assert.Equal(1, ClientConfigCommand.Run(["client-config", "--data", Path.Combine(_base, "empty"), "--out", path]));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Pin_prints_the_certificate_pin()
    {
        using var rsa = RSA.Create(2048);
        using var cert = new CertificateRequest("CN=t", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));
        var sw = new StringWriter(); var o = Console.Out; Console.SetOut(sw);
        try { Assert.Equal(0, ClientConfigCommand.Pin(["pin", "--thumbprint", "x"], _ => cert)); } finally { Console.SetOut(o); }
        Assert.Equal(CertificatePin.Of(cert), sw.ToString().Trim());
    }
}

public class SetupCommandTests
{
    [Fact]
    public void Setup_reads_a_Vietnamese_password_from_utf8_stdin_and_that_exact_password_logs_in()
    {
        var dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));
        try
        {
            const string pw = "Mật-khẩu1";
            var bytes = new System.Text.UTF8Encoding(false).GetBytes(pw + "\r\n" + pw + "\r\n");
            using var input = new StreamReader(new MemoryStream(bytes), new System.Text.UTF8Encoding(false));
            Assert.Equal(0, SetupCommand.Run(["setup", "--data", dir, "--admin", "admin"], input));
            var row = new Accounts(new Installer.Server.Data.ServerDb(dir)).Verify("admin", pw, "M", DateTimeOffset.UtcNow);
            Assert.Equal(AccountRole.Admin, row.Role);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}

public class ServerJsonNamesTests
{
    [Fact]
    public void Server_json_uses_the_names_install_server_ps1_writes() =>
        Assert.Equal("""{"addresses":["a"],"port":1,"pin_sha256_b64":"p","vault_id":"00000000-0000-0000-0000-000000000000","signing_public_key_b64":"k"}""",
            System.Text.RegularExpressions.Regex.Replace(System.Text.Json.JsonSerializer.Serialize(new Installer.Core.Server.ServerConfig(["a"], 1, "p", Guid.Empty, "k"), Installer.Core.Model.Json.Options), @"\s+", ""));
}
