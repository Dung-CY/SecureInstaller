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
        await VaultPush.RunAsync(session, admin, "tmp-pass", null, default);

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
